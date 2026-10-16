using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using QScope.Host.Models;

namespace QScope.Host.Services;

/// <summary>
/// 探针会话：以独立方式启动目标程序——不改目标一行源码，
/// 仅通过 PYTHONPATH + sitecustomize 自动注入 agent 探针。
/// </summary>
public class ProbeSession
{
    private Process? _proc;
    private string _session = "";
    private string _workdir = "";
    private readonly List<(string Prefix, TaskCompletionSource<string> Tcs)> _logWaiters = new();
    private readonly object _stdinLock = new();
    private readonly object _treeLock = new();   // 保护 _pendingTree / _treePending
    private TreeSnapshot? _pendingTree;
    private bool _treePending;

    /// <summary>
    /// 当前存活的进程；未启动、已退出、或 Start 失败留下的无效对象时返回 null。
    /// 直接访问未成功启动的 Process.HasExited 会抛 InvalidOperationException，
    /// 因此所有状态判断都必须经由本属性。
    /// </summary>
    private Process? LiveProc
    {
        get
        {
            var p = _proc;
            if (p == null) return null;
            try
            {
                return p.HasExited ? null : p;
            }
            catch (InvalidOperationException)
            {
                return null; // Start 失败或尚未启动的 Process 对象
            }
        }
    }

    public bool IsRunning => LiveProc != null;
    public int? TargetPid => LiveProc?.Id;
    public string Session => _session;

    public event Action<string>? OnLog;
    public event Action<TreeSnapshot>? OnTree;
    public event Action<UiNode>? OnClick;
    public event Action<SourcePatch>? OnPatch;
    public event Action<bool>? OnStateChanged;
    public event Action<string>? OnPreview;

    /// <summary>
    /// 「还没回写到源码的控件数」每次收树时更新。
    /// 用途：切工程 / 回首页前判断要不要拦一下 —— 这些改动只活在目标进程内存里，
    /// 一旦停掉进程就没了。
    /// </summary>
    public event Action<int>? OnChangedCount;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>从 exe 所在目录向上查找 agent\sitecustomize.py。</summary>
    public static string? LocateAgentDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "agent", "sitecustomize.py");
            if (File.Exists(candidate))
                return Path.Combine(dir.FullName, "agent");
        }
        return null;
    }

    /// <summary>结束可能残留的、同一工程的目标进程（按命令行匹配，避免误杀其他 python）。</summary>
    public void KillExisting(string workdir, string entry)
    {
        try
        {
            // PowerShell 单引号转义；用 .Contains 做字面子串匹配，
            // 避免 -like 把工程路径中的 [ ] 等字符当作通配符。
            // Name LIKE 'python%'：除 python.exe/pythonw.exe 外，也覆盖
            // python3.13.exe 等带版本号命名的解释器（误伤面极小）。
            string wd = workdir.Replace("'", "''");
            string entryName = Path.GetFileName(entry).Replace("'", "''");
            string ps =
                $"$procs = Get-CimInstance Win32_Process -Filter \"Name LIKE 'python%'\" | " +
                $"Where-Object {{ $_.CommandLine -and $_.CommandLine.Contains('{wd}') -and $_.CommandLine.Contains('{entryName}') }}; " +
                $"if ($procs) {{ $procs | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue; Write-Output $_.ProcessId }} }}";
            var kill = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{ps}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (kill == null) return;
            string output = kill.StandardOutput.ReadToEnd(); // 先读完再等退出，避免 stdout 缓冲阻塞
            kill.WaitForExit(5000);
            var pids = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();
            Log(pids.Count > 0
                ? $"已清理同工程残留进程（PID: {string.Join(", ", pids)}）"
                : "无同工程残留进程");
        }
        catch (Exception e)
        {
            Log($"清理残留进程失败（可忽略）：{e.Message}");
        }
    }

    public bool Start(string agentDir, string pythonExe, string workdir, string entry,
                      string? dataDir = null)
    {
        if (IsRunning)
        {
            Log("目标程序已在运行，请先停止");
            return false;
        }

        KillExisting(workdir, entry);
        DisposeProc();   // 释放上一次会话残留的进程对象

        _workdir = workdir;
        _session = "s" + Guid.NewGuid().ToString("N").Substring(0, 10);

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            WorkingDirectory = workdir,
            UseShellExecute = false,
            CreateNoWindow = false, // 目标程序显示自己的原生窗口（不嵌入目标窗口）
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Never emit a UTF-8 preamble into the binary length-framed stdin stream.
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(entry);

        // ---- 注入核心：只动环境变量，不碰目标磁盘 ----
        string existingPythonPath = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
        psi.EnvironmentVariables["PYTHONPATH"] =
            string.IsNullOrEmpty(existingPythonPath)
                ? agentDir
                : agentDir + Path.PathSeparator + existingPythonPath;
        psi.EnvironmentVariables["QSCOPE_AGENT"] = "1";
        psi.EnvironmentVariables["QSCOPE_WORKDIR"] = workdir;
        psi.EnvironmentVariables["QSCOPE_SESSION"] = _session;
        // 按工程隔离的数据目录：探针把「改动前的备份」和「改动历史」都写在这里，
        // 一个字节都不进用户的工程目录。缺省时探针退回旧的全局位置。
        if (!string.IsNullOrEmpty(dataDir))
            psi.EnvironmentVariables["QSCOPE_DATA_DIR"] = dataDir;
        psi.EnvironmentVariables["QSCOPE_HISTORY_KEEP"] = ProjectStore.HistoryKeep.ToString();
        psi.EnvironmentVariables["PYTHONUTF8"] = "1";
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

        try
        {
            _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _proc.OutputDataReceived += (_, e) => { if (e.Data != null) HandleStdoutLine(e.Data); };
            _proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[stderr] " + e.Data); };
            _proc.Exited += (_, _) =>
            {
                // 防御性包裹：Stop() 会 Dispose 进程对象，若回调此刻在途，
                // 直接访问 ExitCode 可能抛 ObjectDisposedException。
                try
                {
                    var exited = _proc;
                    int? code = null;
                    try { code = exited?.ExitCode; } catch { /* 已释放，取不到码 */ }
                    OnStateChanged?.Invoke(false);
                    Log($"目标进程已退出（ExitCode={code?.ToString() ?? "?"}）");
                }
                catch { /* ignore */ }
            };
            if (!_proc.Start())
            {
                Log("进程启动失败");
                _proc = null; // 未成功启动的 Process 对象会让后续 HasExited 访问抛异常
                return false;
            }
            _proc.BeginOutputReadLine();
            _proc.BeginErrorReadLine();
        }
        catch (Exception e)
        {
            _proc = null;
            Log($"启动失败：{e.Message}");
            return false;
        }

        Log($"已注入启动：{Path.GetFileName(pythonExe)} {Path.GetFileName(entry)}");
        Log($"工程：{workdir}");
        Log($"会话：{_session}");
        OnStateChanged?.Invoke(true);
        return true;
    }

    /// <summary>优雅退出的等待上限；超时就强杀。</summary>
    private const int GracefulExitMs = 1200;
    private const int KillWaitMs = 1500;

    /// <summary>
    /// 同步停止。**只给测试与非 UI 线程用** —— 它最坏会阻塞
    /// 1200（等优雅退出）+ 1500（等强杀）+ 150（等退出日志落地）≈ 2.9 秒。
    /// UI 上的退出/切工程请走 StopAsync()，否则用户看到的就是"点了没反应"。
    /// </summary>
    public void Stop()
    {
        var proc = LiveProc;
        if (proc != null)
        {
            try { SendCommand("QUIT"); } catch { /* ignore */ }
            if (!proc.WaitForExit(GracefulExitMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                proc.WaitForExit(KillWaitMs);
            }
            // Exited 回调在线程池上异步触发（负责写退出日志与状态通知），
            // 给它一个很短的窗口落地，再释放句柄，避免日志丢失。
            Thread.Sleep(150);
        }
        DisposeProc();
    }

    /// <summary>
    /// 异步停止：等待与强杀全部在后台线程上做，UI 线程不阻塞。
    ///
    /// 这是「退出程序 / 回工程库卡住」的根因所在：目标程序收到 QUIT 后要跑完
    /// 自己的收尾（Qt 退出、清理），这段时间以前是拿 UI 线程在干等，
    /// 主窗口不重绘也不响应，看起来就是卡死。
    /// </summary>
    public async Task StopAsync()
    {
        var proc = LiveProc;
        if (proc == null)
        {
            DisposeProc();
            return;
        }
        await Task.Run(() =>
        {
            try { SendCommand("QUIT"); } catch { /* ignore */ }
            if (!proc.WaitForExit(GracefulExitMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                proc.WaitForExit(KillWaitMs);
            }
            Thread.Sleep(150);
        }).ConfigureAwait(true);
        DisposeProc();
    }

    /// <summary>
    /// 释放进程对象（含重定向管道与退出事件的 OS 句柄）。
    /// 反复「启动 → 停止」不释放会持续泄漏句柄；Exited 处理器已做防御性包裹，
    /// 因此这里释放不会因为回调在途而抛异常。
    /// </summary>
    private void DisposeProc()
    {
        var p = _proc;
        _proc = null;
        if (p == null) return;
        try { p.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>
    /// 一条命令已成功写出（主窗口据此维护撤销栈：SET 进栈、UNSET 出栈）。
    /// 放在会话层是为了让所有编辑器天然被覆盖，不必逐个改造发送点。
    /// </summary>
    public event Action<string>? CommandSent;

    public void SendCommand(string cmd)
    {
        var proc = LiveProc;
        if (proc != null)
        {
            // 长度帧协议：@<字节长度>\n<命令内容>\n
            // 命令内容可含换行（QSS / 富文本 HTML），按长度精确读取不会断行。
            bool written = false;
            lock (_stdinLock)
            {
                try
                {
                    var data = Encoding.UTF8.GetBytes(cmd);
                    var header = Encoding.UTF8.GetBytes($"@{data.Length}\n");
                    var stream = proc.StandardInput.BaseStream;
                    stream.Write(header, 0, header.Length);
                    stream.Write(data, 0, data.Length);
                    stream.WriteByte((byte)'\n');
                    stream.Flush();
                    written = true;
                }
                catch (Exception e)
                {
                    OnLog?.Invoke($"发送命令失败：{e.Message}");
                }
            }
            // 只在真正写出后通知（在锁外触发，避免订阅方回调里再发命令造成死锁）
            if (written) CommandSent?.Invoke(cmd);
        }
    }

    /// <summary>
    /// 请求目标程序抓一张主窗口截图写到指定路径，成功返回 true。
    ///
    /// 实现是「发命令 + 轮询文件出现」而不是等日志：日志文案将来可能改，
    /// 而文件是否落地是确定的事实。
    /// </summary>
    public async Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000)
    {
        if (!IsRunning) return false;
        try
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { /* 删不掉就让探针覆盖 */ }
            SendCommand("THUMB:" + outPath);
        }
        catch { return false; }

        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(outPath))
            {
                // 探针先写 .tmp 再 os.replace，所以文件出现即已完整
                return true;
            }
            await Task.Delay(120);
        }
        return false;
    }

    private void HandleStdoutLine(string line)
    {
        if (line.StartsWith("QSCOPE="))
        {
            string body = line["QSCOPE=".Length..];
            string sessionToken = $"session={_session}";
            int token = body.IndexOf(sessionToken, StringComparison.Ordinal);
            if (token < 0)
            {
                // 目标程序自己的输出可能恰好以 QSCOPE= 开头，缺少当前会话令牌时按普通输出处理。
                Log("[app] " + line);
                return;
            }
            // Remove only the session token, then normalize surrounding whitespace.
            // Removing both adjacent spaces can concatenate protocol fields (for example
            // `tree session=... ver=1` becoming `treever=1`).
            body = body.Remove(token, sessionToken.Length).Trim();
            string head = body.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            switch (head)
            {
                case "ready":
                    Log("探针已就绪（runtime attached）");
                    break;
                case "tree":
                    LoadTree(body);
                    break;
                case "click":
                    LoadClick();
                    break;
                case "patch":
                    LoadPatch();
                    break;
                case "preview":
                    // body 是预览图路径，直接转发给 UI
                    OnPreview?.Invoke(body[head.Length..].Trim());
                    break;
                case "log":
                    Log("[probe] " + body[3..].TrimStart());
                    break;
                default:
                    Log(line);
                    break;
            }
        }
        else if (line.StartsWith("[QScope]"))
        {
            Log(line);
        }
        else
        {
            // 目标程序自己的输出，折叠显示
            Log("[app] " + line);
        }
    }

    private string TreeFile => Path.Combine(Path.GetTempPath(), $"QSCOPE_tree_{_session}.json");
    private string ClickFile => Path.Combine(Path.GetTempPath(), $"QSCOPE_click_{_session}.json");
    private string PatchFile => Path.Combine(Path.GetTempPath(), $"QSCOPE_patch_{_session}.json");

    private void LoadTree(string signal)
    {
        // signal 形如 "ver=3 windows=6 count=204 changed=4"，顺带取一下改动的控件数
        try
        {
            foreach (var part in signal.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (part.StartsWith("changed=", StringComparison.Ordinal)
                    && int.TryParse(part["changed=".Length..], out int n))
                    OnChangedCount?.Invoke(n);
        }
        catch { /* 解析失败不影响收树 */ }
        try
        {
            TreeSnapshot? snap = null;
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    string json = File.ReadAllText(TreeFile, Encoding.UTF8);
                    snap = JsonSerializer.Deserialize<TreeSnapshot>(json, JsonOpts);
                    if (snap != null) break;
                }
                catch (IOException)
                {
                    Thread.Sleep(30); // 探针正在原子写，等一下
                }
            }
            if (snap == null) return;
            // 节流：200ms 窗口内的多次树更新合并为最后一次，避免 UI 频繁重建闪烁。
            // 「写待发快照」与「取待发快照并复位标志」都必须在同一把锁内完成：
            // 否则在「读快照」与「复位标志」之间到达的新快照会被吞掉
            //（它看到 _treePending 仍为 true 就不再另起任务，随后标志被复位）。
            bool needTask;
            lock (_treeLock)
            {
                _pendingTree = snap;
                needTask = !_treePending;
                if (needTask) _treePending = true;
            }
            if (!needTask) return;
            Task.Run(async () =>
            {
                await Task.Delay(200);
                TreeSnapshot? tree;
                lock (_treeLock)
                {
                    tree = _pendingTree;
                    _pendingTree = null;
                    _treePending = false;
                }
                if (tree != null) OnTree?.Invoke(tree);
            });
        }
        catch (Exception e)
        {
            Log($"读取控件树失败：{e.Message}");
        }
    }

    private void LoadClick()
    {
        try
        {
            string json = File.ReadAllText(ClickFile, Encoding.UTF8);
            var node = JsonSerializer.Deserialize<UiNode>(json, JsonOpts);
            if (node != null) OnClick?.Invoke(node);
        }
        catch (Exception e)
        {
            Log($"读取选中控件失败：{e.Message}");
        }
    }

    private void LoadPatch()
    {
        try
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    string json = File.ReadAllText(PatchFile, Encoding.UTF8);
                    var patch = JsonSerializer.Deserialize<SourcePatch>(json, JsonOpts);
                    if (patch != null)
                    {
                        OnPatch?.Invoke(patch);
                        return;
                    }
                }
                catch (IOException) { Thread.Sleep(30); }
            }
        }
        catch (Exception e)
        {
            Log($"读取源码补丁失败：{e.Message}");
        }
    }

    private void Log(string msg)
    {
        OnLog?.Invoke(msg);
        lock (_logWaiters)
        {
            for (int i = _logWaiters.Count - 1; i >= 0; i--)
            {
                var (prefix, tcs) = _logWaiters[i];
                if (msg.Contains(prefix, StringComparison.Ordinal))
                {
                    _logWaiters.RemoveAt(i);
                    tcs.TrySetResult(msg);
                }
            }
        }
    }

    /// <summary>
    /// 异步等待一条包含指定前缀的探针日志，超时返回 null。
    /// </summary>
    public async Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
    {
        var tcs = new TaskCompletionSource<string>();
        lock (_logWaiters) _logWaiters.Add((prefix, tcs));
        var winner = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (winner != tcs.Task)
        {
            lock (_logWaiters) _logWaiters.Remove((prefix, tcs));
            return null;
        }
        return await tcs.Task;
    }
}
