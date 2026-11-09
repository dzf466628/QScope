// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using QScope.Sdk;

namespace QScope.Arch.Uia;

/// <summary>
/// WinUI 3 / .NET MAUI 的进程外 UIA 探测会话。
///
/// 为什么是进程外：WinUI / MAUI 没有像 WPF 那样干净的进程内启动钩子，而
/// UI Automation 是系统级辅助功能接口，天然支持跨进程读树与改值，不需要往
/// 被测工程里塞任何东西——「零侵入」由 UIA 本身保证。
///
/// 所有 UIA 调用集中在一条专用 MTA 线程上串行执行：UIA 客户端本身没有
/// apartment 约束，但跨进程调用不便宜，集中到单线程避免与宿主 UI 线程争抢，
/// 也让元素缓存（_nodes）不用加锁。
///
/// 能力边界（第一版，诚实声明）：
///   · 读树 / 属性面板：完整支持（名称/类名/矩形/可见/可用/文本可改/勾选/滑块值）；
///   · 实时改：只支持 ValuePattern 文本、Toggle/Selection 勾选、RangeValue 数值；
///   · 源码回写：不支持——UIA 看不到源文件；PATCH_ALL 会明确说明，绝不假装成功。
/// </summary>
public sealed class UiaProbeSession : IProbeSession, IDisposable
{
    private const int MaxNodes = 2000;
    private const int MaxDepth = 30;

    private Process? _proc;
    private DateTime? _startTime;
    private int _pid;
    private string _session = "";
    private string _workdir = "";
    private volatile bool _running;
    private long _treeVersion;
    private long _lastSignature = -1;

    private readonly Dictionary<string, AutomationElement> _nodes = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private BlockingCollection<Action>? _queue;
    private Thread? _worker;
    private Thread? _poller;
    private CancellationTokenSource? _pollCts;

    public bool IsRunning => _running;
    public string Session => _session;
    public int? LaunchedPid => _pid == 0 ? null : _pid;
    public DateTime? LaunchedStartTime => _startTime;

    public event Action<string>? OnLog;
    public event Action<TreeSnapshot>? OnTree;

#pragma warning disable CS0067 // 第一版不用的契约事件：接口要求必须声明（与 WinForms 会话同口径）
    public event Action<UiNode>? OnClick;
    public event Action<SourcePatch>? OnPatch;
    public event Action<string>? OnPreview;
    public event Action<string>? CommandSent;
#pragma warning restore CS0067

    public event Action<bool>? OnStateChanged;
    public event Action<int>? OnChangedCount;

    public bool Start(string agentDir, string pythonExe, string workdir, string entry,
                      string? dataDir = null, int? lastPid = null, DateTime? lastStartTime = null)
        => Start(new ProbeLaunchContext
        {
            WorkDir = workdir, Entry = entry, AgentDir = agentDir, RuntimePath = pythonExe,
            DataDir = dataDir, LastPid = lastPid, LastStartTime = lastStartTime,
        });

    public bool Start(ProbeLaunchContext context)
    {
        lock (_gate)
        {
            if (_running) { Log("已有会话在运行，拒绝重复启动"); return false; }
        }

        _session = "u" + Guid.NewGuid().ToString("N")[..10];
        _workdir = context.WorkDir;
        EnsureWorker();

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue!.Add(() =>
        {
            try { tcs.TrySetResult(StartCore(context)); }
            catch (Exception ex)
            {
                Log("启动失败：" + ex.Message);
                tcs.TrySetResult(false);
            }
        });
        // 启动只包含「拉进程 + 等首个窗口」，不包含构建（构建可能要几分钟，
        // 由 FindExe 命中缓存时才不会走到）。首棵树由轮询在 2s 内补上。
        var ok = tcs.Task.Wait(60_000) && tcs.Task.Result;
        if (!ok) Stop();
        return ok;
    }

    // ---------------- 启动 ----------------

    private bool StartCore(ProbeLaunchContext context)
    {
        string? csproj = null;
        string? exe = null;

        var entry = (context.Entry ?? "").Trim();
        if (entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            exe = Path.IsPathRooted(entry) ? entry : Path.GetFullPath(Path.Combine(_workdir, entry));
            if (!File.Exists(exe))
            {
                Log($"入口 exe 不存在：{exe}");
                return false;
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(entry) && File.Exists(Path.Combine(_workdir, entry)))
                csproj = Path.Combine(_workdir, entry);
            else
                csproj = FindProject(_workdir);
        }

        if (exe == null && csproj == null)
        {
            Log($"找不到 WinUI / MAUI 工程文件（.csproj）或入口 exe：{_workdir}");
            return false;
        }

        if (exe == null)
        {
            if (csproj == null) { Log("没有可用的工程文件"); return false; }
            var csText = File.ReadAllText(csproj);
            if (!Regex.IsMatch(csText, "UseWinUI|UseMaui|WindowsAppSDK|Microsoft\\.Maui", RegexOptions.IgnoreCase))
            {
                Log("该 csproj 不是 WinUI / MAUI 工程（缺 UseWinUI / UseMaui）");
                return false;
            }
            exe = FindExe(csproj);
            if (exe == null)
            {
                Log("未找到已构建的 exe，先执行 dotnet build…");
                if (BuildProject(csproj)) exe = FindExe(csproj);
            }
        }

        if (exe == null || !File.Exists(exe))
        {
            Log("构建后仍找不到可执行文件");
            return false;
        }

        Log("启动 " + exe);
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = false,
        };
        _proc = Process.Start(psi);
        if (_proc == null) { Log("进程启动失败"); return false; }
        _pid = _proc.Id;
        _startTime = _proc.StartTime;
        _running = true;
        OnStateChanged?.Invoke(true);

        // 首棵树不等在这里：轮询 2s 内发现窗口就会推。WinUI 冷启动慢时用户
        // 能从日志看到「窗口就绪」，比卡住启动按钮更诚实。
        StartPoller();

        // 启动阶段主动等一次窗口（最多 20s）并立即推树：日志里能直接看到
        // 「窗口就绪/超时」，排障不用猜。
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            try
            {
                var wins = FindWindows(_pid);
                if (wins.Count > 0) { Log($"窗口就绪（{wins.Count} 个）"); DumpTree("start"); return true; }
            }
            catch (Exception ex) { Log("等待窗口：" + ex.Message); }
            Thread.Sleep(500);
        }
        Log("20s 内未出现 UIA 窗口；应用可能还在加载，树会随轮询自动补上");
        return true;
    }

    // ---------------- 停止 ----------------

    public void Stop()
    {
        _running = false;
        try { _pollCts?.Cancel(); } catch { }
        try { _queue?.CompleteAdding(); } catch { }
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
            _pid = 0;
            _startTime = null;
        }
        OnStateChanged?.Invoke(false);
    }

    public Task StopAsync() { Stop(); return Task.CompletedTask; }

    // ---------------- 命令 ----------------

    public void SendCommand(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return;
        if (!_running) { Log("会话未运行，忽略命令：" + cmd); return; }
        _queue?.Add(() =>
        {
            try { HandleCommand(cmd); }
            catch (Exception ex) { Log("命令失败 " + cmd + "：" + ex.Message); }
        });
    }

    private void HandleCommand(string cmd)
    {
        if (cmd.Equals("TREE", StringComparison.OrdinalIgnoreCase)) { DumpTree("tree"); return; }
        if (cmd.StartsWith("SET|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 4);
            if (parts.Length == 4) { ApplySet(parts[1], parts[2], parts[3]); return; }
            return;
        }
        if (cmd.Equals("PATCH_ALL", StringComparison.OrdinalIgnoreCase))
        {
            // 诚实边界：UIA 看不到源文件。WinUI/MAUI 的源码回写需要单独的 XAML 映射层，
            // 没实现之前绝不能假装「写回成功」。
            Log("PATCH_ALL：UIA 通道暂不支持源码回写（面板上的实时修改只作用于运行中的程序）");
            OnChangedCount?.Invoke(0);
            return;
        }
        if (cmd.Equals("APPLY", StringComparison.OrdinalIgnoreCase)
            || cmd.Equals("CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            return;   // 没有源码回写，这两条没有可清理的东西
        }
        // SELECT / PICK_* / THUMB / HOVERAT 等：第一版静默忽略（与 WinForms 探针同口径）
    }

    /// <summary>面板改动落到被测程序。只有真的改成功才重推树。</summary>
    private void ApplySet(string id, string prop, string value)
    {
        if (!_nodes.TryGetValue(id, out var el))
        {
            Log($"SET 控件不存在：{id}（界面可能刷新过，重新选中后重试）");
            return;
        }

        bool changed = false;
        prop = prop.ToLowerInvariant();
        try
        {
            switch (prop)
            {
                case "text" or "plaintext":
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj))
                    {
                        var vp = (ValuePattern)vpObj;
                        if (vp.Current.IsReadOnly) { Log($"{id}.text：控件只读，拒绝修改"); return; }
                        vp.SetValue(value);
                        changed = true;
                    }
                    else
                    {
                        Log($"{id}.text：该控件没有 ValuePattern（如 Button 的标题是只读的），不修改");
                        return;
                    }
                    break;

                case "checked":
                    if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tpObj))
                    {
                        bool on = value is "1" or "true" or "True" or "on";
                        var tp = (TogglePattern)tpObj;
                        if ((tp.Current.ToggleState == ToggleState.On) != on)
                        {
                            tp.Toggle();
                            if ((tp.Current.ToggleState == ToggleState.On) != on) tp.Toggle();
                        }
                        changed = true;
                    }
                    else if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var spObj))
                    {
                        if (value is "1" or "true" or "True" or "on") ((SelectionItemPattern)spObj).Select();
                        changed = true;
                    }
                    else { Log($"{id}.checked：该控件不支持 Toggle/Selection"); return; }
                    break;

                case "value":
                    if (el.TryGetCurrentPattern(RangeValuePattern.Pattern, out var rpObj))
                    {
                        var rp = (RangeValuePattern)rpObj;
                        double num = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                        rp.SetValue(Math.Clamp(num, rp.Current.Minimum, rp.Current.Maximum));
                        changed = true;
                    }
                    else
                    {
                        // 诊断：到底是元素错了还是模式真的不支持
                        var supported = el.GetSupportedPatterns()
                            .Select(p => p.ProgrammaticName.Replace("Identifiers.Pattern", ""));
                        Log($"{id}.value：无 RangeValue；cls={el.Current.ClassName} " +
                            $"patterns=[{string.Join(",", supported)}]");
                        return;
                    }
                    break;

                default:
                    Log($"{id}.{prop}：UIA 通道不支持该属性（外观/布局属性需要源码回写）");
                    return;
            }
        }
        catch (Exception ex)
        {
            Log($"SET {id}.{prop} 失败：{ex.Message}");
            return;
        }

        if (changed) DumpTree("set");
    }

    // ---------------- 树 ----------------

    // WinUI 3 的顶层窗口不会出现在 UIA RootElement 的子列表里（ControlView /
    // RawView 都没有），必须按 pid 枚举 Win32 顶层窗口再 FromHandle 进去。
    // 这是 WinUI 与 WPF 在 UIA 上最大的差异，第一次集成时在这里卡了很久。
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private List<AutomationElement> FindWindows(int pid)
    {
        var hwnds = new List<IntPtr>();
        EnumWindows((h, l) =>
        {
            GetWindowThreadProcessId(h, out uint owner);
            if (owner == (uint)pid && IsWindowVisible(h)) hwnds.Add(h);
            return true;
        }, IntPtr.Zero);

        var list = new List<AutomationElement>();
        foreach (var h in hwnds)
        {
            try { list.Add(AutomationElement.FromHandle(h)); }
            catch { /* 个别 hwnd 没有 UIA 提供方，跳过 */ }
        }
        return list;
    }

    private void DumpTree(string reason)
    {
        if (!_running || _pid == 0) return;
        try
        {
            var windows = FindWindows(_pid);
            var flat = new List<UiNode>();
            var roots = new List<UiNode>();
            _nodes.Clear();
            int wi = 0;
            foreach (var w in windows)
            {
                var node = Build(w, $"w{wi}", null, flat, depth: 0);
                if (node == null) continue;
                node.IsWindow = true;
                node.WindowTitle = node.Name;
                node.WindowKind = wi == 0 ? "main" : "dialog";
                roots.Add(node);
                wi++;
            }

            _treeVersion++;
            var snap = new TreeSnapshot
            {
                Version = (int)(_treeVersion % int.MaxValue),
                Reason = reason,
                CapturedAt = DateTime.Now.ToString("O"),
                Pid = _pid,
                Workdir = _workdir,
                Windows = roots,
                Count = flat.Count,
            };
            OnTree?.Invoke(snap);
        }
        catch (Exception ex)
        {
            Log("DumpTree 失败：" + ex);   // 带调用栈，方便定位是哪类元素炸的
        }
    }

    private UiNode? Build(AutomationElement e, string id, UiNode? parent, List<UiNode> flat, int depth)
    {
        if (depth > MaxDepth || flat.Count >= MaxNodes) return null;
        AutomationElement.AutomationElementInformation current;
        try { current = e.Current; }
        catch (ElementNotAvailableException) { return null; }
        catch (Exception) { return null; }   // 跨进程调用偶发失败：跳过该元素，别让整棵树挂掉

        _nodes[id] = e;

        // 节点 id 必须稳定：位置式 id（w0/1/11）在两次 dump 之间会漂移——
        // 内容一变，同一个 id 就指到别的控件上（实测把 SET 发到了 Button 上）。
        // UIA RuntimeId 在元素存活期内稳定，用它做 SET 寻址的主键；
        // 拿不到 RuntimeId 的元素退回路径 id。
        string stableId = id;
        try
        {
            var rid = e.GetRuntimeId();
            if (rid != null && rid.Length > 0) stableId = "u" + string.Join("-", rid);
        }
        catch { /* 有些元素不提供 RuntimeId */ }
        if (!_nodes.TryAdd(stableId, e)) stableId = id;
        _nodes[stableId] = e;

        var node = new UiNode
        {
            Id = stableId,
            Cls = current.ClassName ?? "",
            Role = current.ControlType?.ProgrammaticName?.Replace("ControlType.", "") ?? "control",
            ObjectName = current.AutomationId ?? "",
            Name = current.Name ?? "",
            Children = new List<UiNode>(),
        };
        var rect = current.BoundingRectangle;
        node.ScreenX = (int)rect.Left;
        node.ScreenY = (int)rect.Top;
        node.W = (int)rect.Width;
        node.H = (int)rect.Height;
        node.X = (int)rect.Left;
        node.Y = (int)rect.Top;
        node.Visible = !current.IsOffscreen && rect.Width > 0 && rect.Height > 0;
        node.Hidden = !node.Visible;
        node.Enabled = current.IsEnabled;

        // 可写性诚实上报：只有真的有 ValuePattern 且非只读，才允许面板改文字
        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp))
        {
            var valuePattern = (ValuePattern)vp;
            node.TextEditable = !valuePattern.Current.IsReadOnly;
            // 可编辑控件一律用真实文本回显：WinUI 的 TextBox 的 UIA Name 是
            // Header（"名称"），不反映当前文本；面板与冒烟都依赖 Name 读到实值。
            if (node.TextEditable)
                node.Name = valuePattern.Current.Value;
        }
        else
        {
            node.TextEditable = false;   // UiNode 默认 true，必须显式关掉
        }
        node.BgEditable = false;    // UIA 读不到颜色
        node.HoverEditable = false;
        node.RadiusEditable = false;
        node.StyleEditable = false;
        node.ValueEditable = e.TryGetCurrentPattern(RangeValuePattern.Pattern, out _);

        if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
        {
            var st = ((TogglePattern)toggle).Current.ToggleState;
            node.Checked = st == ToggleState.On ? true : st == ToggleState.Off ? false : null;
        }
        if (e.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
            node.Value = ((RangeValuePattern)range).Current.Value;
        if (node.TextEditable && string.IsNullOrEmpty(node.Name))
            node.Name = ((ValuePattern)vp).Current.Value;

        flat.Add(node);
        parent?.Children.Add(node);

        // 顶层窗口也在这里递归：之前在这里提前 return，窗口永远没有子节点，
        // 树看起来"只有窗口没有内容"（第一次集成踩过）。

        // 必须走 RawView：WinUI 的内容挂在 DesktopChildSiteBridge（非 Control 元素）下，
        // ControlView 从顶层 hwnd 走不到内容控件（第一次集成在这里踩过）。
        var walk = TreeWalker.RawViewWalker;
        var child = walk.GetFirstChild(e);
        while (child != null && flat.Count < MaxNodes)
        {
            Build(child, id + "/" + flat.Count, node, flat, depth + 1);
            child = walk.GetNextSibling(child);
        }
        return node;
    }

    // ---------------- 轮询（窗口对账） ----------------

    private void StartPoller()
    {
        _pollCts = new CancellationTokenSource();
        _poller = new Thread(() =>
        {
            while (!_pollCts.IsCancellationRequested)
            {
                try
                {
                    if (_proc is { HasExited: true })
                    {
                        Log("目标进程已退出");
                        _running = false;
                        OnStateChanged?.Invoke(false);
                        return;
                    }
                    long sig = WindowSignature();
                    if (sig != _lastSignature)
                    {
                        _lastSignature = sig;
                        _queue?.Add(() => { try { DumpTree("reconcile"); } catch { } });
                    }
                }
                catch { /* 下一轮再试 */ }
                _pollCts.Token.WaitHandle.WaitOne(2000);
            }
        })
        { IsBackground = true };
        _poller.SetApartmentState(ApartmentState.MTA);
        _poller.Start();
    }

    private long WindowSignature()
    {
        try
        {
            long hash = 17;
            foreach (var w in FindWindows(_pid))
            {
                hash = hash * 31 + (w.Current.Name ?? "").GetHashCode();
                hash = hash * 31 + (long)w.Current.BoundingRectangle.Width;
                hash = hash * 31 + (long)w.Current.BoundingRectangle.Height;
            }
            return hash;
        }
        catch { return 0; }   // 读失败时给一个会触发重抓的值，下轮 DumpTree 里再报真错
    }

    // ---------------- 工程定位 / 构建 ----------------

    private static string? FindProject(string workdir)
    {
        try
        {
            return Directory.EnumerateFiles(workdir, "*.csproj", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                         && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .OrderBy(f => f.Length)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private string? FindExe(string csproj)
    {
        try
        {
            var m = Regex.Match(File.ReadAllText(csproj), "<AssemblyName>\\s*([^<\\s]+)\\s*</AssemblyName>",
                RegexOptions.IgnoreCase);
            string name = m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(csproj);
            string projDir = Path.GetDirectoryName(csproj)!;
            return Directory.GetFiles(Path.Combine(projDir, "bin"), name + ".exe", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private bool BuildProject(string csproj)
    {
        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(csproj)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add(csproj);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("Debug");
            using var p = Process.Start(psi);
            if (p == null) return false;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(300_000);
            Log("dotnet build 退出码 " + p.ExitCode);
            if (p.ExitCode != 0) Log(output.Length > 800 ? output[^800..] : output);
            return p.ExitCode == 0;
        }
        catch (Exception ex) { Log("dotnet build 失败：" + ex.Message); return false; }
    }

    // ---------------- 基础设施 ----------------

    private void EnsureWorker()
    {
        // Stop() 会 CompleteAdding 并结束 worker；同一实例再次 Start（宿主
        // 复用会话对象的场景）必须能重建队列，否则 Add 直接抛异常。
        if (_worker != null && _queue != null && !_queue.IsAddingCompleted) return;
        _queue = new BlockingCollection<Action>();
        _worker = new Thread(() =>
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                try { action(); }
                catch (Exception ex) { Log("worker：" + ex.Message); }
            }
        })
        { IsBackground = true };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    private void Log(string msg) => OnLog?.Invoke($"[{_session}] {msg}");

    public Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000)
        => Task.FromResult(false);   // 缩略图：第一版不做（需要屏幕抓图，后续接）

    public Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
        => Task.FromResult<string?>(null);

    public void Dispose()
    {
        Stop();
        try { _queue?.Dispose(); } catch { }
    }
}
