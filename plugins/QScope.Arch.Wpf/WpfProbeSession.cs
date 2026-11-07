// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace QScope.Arch.Wpf;

/// <summary>
/// WPF 探针会话（M1）：解析工程 → 构建/定位 exe → 挂启动钩子启动 → 读取探针落盘的树 JSON。
///
/// 与 PyQt 的 stdin 长度帧不同，WPF 这里先用 %TEMP% 文件做命令/数据通道（探针在 UI 线程里
/// 轮询命令文件、落盘树快照）。协议字段与宿主 TreeSnapshot 对齐，后续可无痛换成命名管道。
/// </summary>
public sealed class WpfProbeSession : IProbeSession, IDisposable
{
    private Process? _proc;
    private string _sid = "";
    private string _workdir = "";
    private string _treeFile = "";
    private string _cmdFile = "";
    private long _treeStamp;
    /// 最近一次树的 id 集合（宿主发 SET 时会去掉 id 首字符，这里负责还原）
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private long _cmdSeq;
    private int? _pid;
    private DateTime? _startTime;

    public bool IsRunning => _proc is { HasExited: false };
    public string Session => _sid;
    public int? LaunchedPid => _pid;
    public DateTime? LaunchedStartTime => _startTime;

#pragma warning disable CS0067
    public event Action<string>? OnLog;
    public event Action<TreeSnapshot>? OnTree;
    public event Action<UiNode>? OnClick;
    public event Action<SourcePatch>? OnPatch;
    public event Action<bool>? OnStateChanged;
    public event Action<string>? OnPreview;
    public event Action<int>? OnChangedCount;
    public event Action<string>? CommandSent;
#pragma warning restore CS0067

    public bool Start(string agentDir, string pythonExe, string workdir, string entry,
                      string? dataDir = null, int? lastPid = null, DateTime? lastStartTime = null)
        => Start(new ProbeLaunchContext
        {
            WorkDir = workdir,
            Entry = entry,
            AgentDir = agentDir,
            RuntimePath = pythonExe,
            DataDir = dataDir,
            LastPid = lastPid,
            LastStartTime = lastStartTime,
        });

    public bool Start(ProbeLaunchContext context)
    {
        try
        {
            _sid = "w" + Guid.NewGuid().ToString("N")[..10];
            _workdir = context.WorkDir;
            _treeFile = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_tree_" + _sid + ".json");
            _cmdFile = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_cmd_" + _sid + ".txt");

            string? project = ResolveProject(context.WorkDir, context.Entry);
            if (project == null) { Log("找不到 WPF 工程文件（.csproj）"); return false; }

            string? exe = FindExe(project) ?? BuildProject(project);
            if (exe == null) { Log("构建后仍找不到可执行文件，请手动构建一次"); return false; }

            string agent = Path.Combine(AppContext.BaseDirectory, "agent");
            string hook = Path.Combine(agent, "hooks", "QScope.Arch.Wpf.Hook.dll");
            string probe = Path.Combine(agent, "probe", "QScope.Arch.Wpf.Probe.dll");
            if (!File.Exists(hook) || !File.Exists(probe))
            {
                Log($"包内探针缺失：{hook} / {probe}");
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = context.WorkDir,
                UseShellExecute = false,
                CreateNoWindow = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.EnvironmentVariables["QSCOPE_AGENT"] = "1";
            psi.EnvironmentVariables["QSCOPE_SESSION"] = _sid;
            psi.EnvironmentVariables["QSCOPE_WORKDIR"] = context.WorkDir;
            psi.EnvironmentVariables["DOTNET_STARTUP_HOOKS"] = hook;
            psi.EnvironmentVariables["QSCOPE_WPF_PROBE"] = probe;
            if (!string.IsNullOrEmpty(context.DataDir))
                psi.EnvironmentVariables["QSCOPE_DATA_DIR"] = context.DataDir;

            TryKillLast(context.LastPid, context.LastStartTime);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) Log("[stdout] " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[stderr] " + e.Data); };
            proc.Exited += (_, _) => OnStateChanged?.Invoke(false);
            if (!proc.Start()) { Log("进程启动失败"); return false; }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            _proc = proc;
            _pid = proc.Id;
            _startTime = proc.StartTime;
            OnStateChanged?.Invoke(true);
            Log($"已启动 WPF 目标：{Path.GetFileName(exe)} (pid {proc.Id})");

            // 首次出树：探针在窗口出现后落盘；最多等 10 秒
            var firstTree = WaitForTree(TimeSpan.FromSeconds(10));
            if (firstTree != null)
            {
                OnTree?.Invoke(firstTree);
                return true;
            }

            Log("目标已启动，但 10 秒内没有收到树快照（窗口可能还没显示）");
            return true;
        }
        catch (Exception ex)
        {
            Log("启动失败：" + ex.Message);
            Stop();
            return false;
        }
    }

    public void SendCommand(string cmd)
    {
        try
        {
            CommandSent?.Invoke(cmd);
            string? wire = null;
            if (cmd.Trim().Equals("TREE", StringComparison.OrdinalIgnoreCase))
            {
                wire = "TREE";
            }
            else if (cmd.Trim().Equals("UNDO", StringComparison.OrdinalIgnoreCase))
            {
                wire = "UNDO";
            }
            else if (cmd.StartsWith("UNSET:", StringComparison.Ordinal))
            {
                var parts = cmd.Split(':', 3);
                if (parts.Length == 3)
                    wire = $"UNSET|{NormalizeId(parts[1])}|{parts[2]}";
            }
            else if (cmd.StartsWith("SET:", StringComparison.Ordinal))
            {
                // 宿主协议：SET:<nodeId 去掉首字符>:<prop>:<value>（value 可含冒号）
                string rest = cmd[4..];
                int p1 = rest.IndexOf(':');
                int p2 = p1 >= 0 ? rest.IndexOf(':', p1 + 1) : -1;
                if (p1 > 0 && p2 > p1)
                {
                    string rawId = rest[..p1];
                    string prop = rest[(p1 + 1)..p2];
                    string value = rest[(p2 + 1)..];
                    wire = $"SET|{NormalizeId(rawId)}|{prop}|{value}";
                }
            }
            if (wire == null) return;

            File.WriteAllText(_cmdFile, wire + "\n#" + (++_cmdSeq));
            _ = Task.Run(() =>
            {
                var snap = WaitForTree(TimeSpan.FromSeconds(3), forceNew: true);
                if (snap != null) OnTree?.Invoke(snap);
            });
        }
        catch (Exception ex) { Log("命令失败：" + ex.Message); }
    }

    /// <summary>把宿主去掉首字符的 id 还原成探针的完整 id。</summary>
    private string NormalizeId(string raw)
    {
        if (_ids.Contains(raw)) return raw;
        string withW = "w" + raw;
        if (_ids.Contains(withW)) return withW;
        foreach (string id in _ids)
            if (id.EndsWith("_" + raw, StringComparison.Ordinal)) return id;
        return raw;
    }

    public Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000)
        => Task.FromResult(false);   // M4：RenderTargetBitmap

    public Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
        => Task.FromResult<string?>(null);

    public void Stop()
    {
        try
        {
            if (_proc is { HasExited: false })
            {
                _proc.Kill(entireProcessTree: true);
                _proc.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            try { _proc?.Dispose(); } catch { }
            _proc = null;
            _pid = null;
            _startTime = null;
            try { if (File.Exists(_cmdFile)) File.Delete(_cmdFile); } catch { }
            OnStateChanged?.Invoke(false);
        }
    }

    public Task StopAsync() { Stop(); return Task.CompletedTask; }

    public void Dispose() => Stop();

    // ---------------- 工程 / 产物 / 树 ----------------

    private static string? ResolveProject(string workdir, string entry)
    {
        try
        {
            if (!string.IsNullOrEmpty(entry) && entry.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                string p = Path.Combine(workdir, entry);
                if (File.Exists(p)) return p;
            }
            foreach (string p in Directory.GetFiles(workdir, "*.csproj"))
                return p;
        }
        catch { }
        return null;
    }

    private static string? FindExe(string project)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(project)!, "bin");
            if (!Directory.Exists(dir)) return null;
            return Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories)
                .Where(p => p.Contains(Path.DirectorySeparatorChar + "net") || p.Contains("windows"))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private string? BuildProject(string project)
    {
        try
        {
            Log("未找到已构建的 exe，先执行 dotnet build…");
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(project)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add(project);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Debug");
            using var p = Process.Start(psi);
            if (p == null) return null;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(180_000);
            Log("dotnet build 退出码 " + p.ExitCode);
            if (p.ExitCode != 0) Log(output.Length > 1200 ? output[^1200..] : output);
            return FindExe(project);
        }
        catch (Exception ex)
        {
            Log("dotnet build 失败：" + ex.Message);
            return null;
        }
    }

    private TreeSnapshot? WaitForTree(TimeSpan timeout, bool forceNew = false)
    {
        var sw = Stopwatch.StartNew();
        long before = forceNew ? _treeStamp : 0;
        while (sw.Elapsed < timeout)
        {
            try
            {
                if (File.Exists(_treeFile))
                {
                    long stamp = File.GetLastWriteTimeUtc(_treeFile).Ticks;
                    if (stamp != before)
                    {
                        _treeStamp = stamp;
                        var snap = ParseTree(_treeFile);
                        if (snap != null) return snap;
                    }
                }
            }
            catch { }
            Thread.Sleep(120);
        }
        return null;
    }

    private TreeSnapshot? ParseTree(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var snap = new TreeSnapshot
            {
                Version = 1,
                Pid = root.TryGetProperty("pid", out var pidEl) ? pidEl.GetInt32() : 0,
                Workdir = _workdir,
                CapturedAt = DateTime.Now.ToString("O"),
                Windows = new List<UiNode>(),
            };

            if (root.TryGetProperty("roots", out var roots) && roots.ValueKind == JsonValueKind.Array)
            {
                int wi = 0;
                foreach (var w in roots.EnumerateArray())
                {
                    var node = MapNode(w);
                    if (node == null) continue;
                    node.IsWindow = true;
                    node.WindowKind = wi == 0 ? "main" : "dialog";
                    snap.Windows.Add(node);
                    wi++;
                }
            }
            snap.Count = snap.Windows.Sum(CountOf);
            _ids.Clear();
            void Collect(UiNode n)
            {
                _ids.Add(n.Id);
                foreach (var c in n.Children ?? new()) Collect(c);
            }
            foreach (var w in snap.Windows) Collect(w);
            return snap;
        }
        catch (Exception ex)
        {
            Log("树解析失败：" + ex.Message);
            return null;
        }
    }

    private static int CountOf(UiNode n) => 1 + (n.Children?.Sum(CountOf) ?? 0);

    private static UiNode? MapNode(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var node = new UiNode
        {
            Id = Str(e, "Id"),
            Cls = Str(e, "Cls"),
            ObjectName = Str(e, "ObjectName"),
            // UiNode.Name 是显示文本（PyQt 语义），不是控件名：优先 Text，退回自动化名
            Name = Str(e, "Text") is { Length: > 0 } text ? text : Str(e, "Name"),
            Role = Str(e, "Role"),
            Masked = Bool(e, "Masked") ? true : null,
            InLayout = Bool(e, "InLayout"),
            X = Int(e, "X"),
            Y = Int(e, "Y"),
            W = Int(e, "W"),
            H = Int(e, "H"),
            Visible = Bool(e, "Visible"),
            Enabled = Bool(e, "Enabled", true),
            WindowTitle = Str(e, "WindowTitle"),
            Children = new List<UiNode>(),
        };
        if (e.TryGetProperty("Font", out var font) && font.ValueKind == JsonValueKind.Object)
        {
            node.Font = new FontInfo
            {
                Family = Str(font, "Family"),
                Size = Int(font, "Size"),
                Bold = Bool(font, "Bold"),
                Italic = Bool(font, "Italic"),
                Underline = Bool(font, "Underline"),
            };
        }
        if (e.TryGetProperty("Children", out var kids) && kids.ValueKind == JsonValueKind.Array)
        {
            foreach (var k in kids.EnumerateArray())
            {
                var child = MapNode(k);
                if (child == null) continue;
                child.Parent = node;
                node.Children.Add(child);
            }
        }
        return node;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static int Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? i : 0;
    private static bool Bool(JsonElement e, string name, bool dft = false)
        => e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : dft;

    private void TryKillLast(int? pid, DateTime? start)
    {
        try
        {
            if (pid is not int id || id <= 0) return;
            var p = Process.GetProcessById(id);
            if (start is DateTime t && Math.Abs((p.StartTime - t).TotalSeconds) > 5) return;
            p.Kill(entireProcessTree: true);
            Log($"已清理上次残留进程 {id}");
        }
        catch { }
    }

    private void Log(string msg) => OnLog?.Invoke(msg);
}
