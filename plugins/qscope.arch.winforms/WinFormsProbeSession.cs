// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using QScope.Sdk;

namespace QScope.Arch.Winforms;

/// <summary>
/// WinForms 探针会话（精简版）：定位/构建 exe → 挂启动钩子启动 → 读取探针落盘的树 JSON。
/// 与 WPF 会话同一文件协议（前缀 winforms）。Designer.cs 回写走
/// <see cref="DesignerPatcher"/>：只替换唯一的赋值行，运行时创建的控件诚实跳过。
/// 备份、改动历史与回退统一由 <see cref="ChangeHistoryWriter"/> 落到工程数据目录。
/// </summary>
public sealed class WinFormsProbeSession : IProbeSession, IDisposable
{
    private Process? _proc;
    private string _sid = "";
    private string _workdir = "";
    private string? _dataDir;
    private string _treeFile = "";
    private string _cmdFile = "";
    private long _cmdSeq;
    private long _treeStamp;
    private int? _pid;
    private DateTime? _startTime;
    private CancellationTokenSource? _treePoll;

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
            WorkDir = workdir, Entry = entry, AgentDir = agentDir,
            RuntimePath = pythonExe, DataDir = dataDir,
            LastPid = lastPid, LastStartTime = lastStartTime,
        });

    public bool Start(ProbeLaunchContext context)
    {
        try
        {
            _sid = "f" + Guid.NewGuid().ToString("N")[..10];
            _workdir = context.WorkDir;
            _dataDir = context.DataDir;
            _treeFile = Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_tree_" + _sid + ".json");
            _cmdFile = Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_cmd_" + _sid + ".txt");

            string? project = ResolveProject(context.WorkDir);
            if (project == null) { Log("找不到 WinForms 工程文件（.csproj，UseWindowsForms）"); return false; }

            string? exe = FindExe(project) ?? BuildProject(project);
            if (exe == null) { Log("构建后仍找不到可执行文件，请手动构建一次"); return false; }

            string? agent = FindAgentDir(context.AgentDir);
            string hook = Path.Combine(agent ?? "", "hooks", "QScope.Arch.Winforms.Hook.dll");
            string probe = Path.Combine(agent ?? "", "probe", "QScope.Arch.Winforms.Probe.dll");
            if (agent == null || !File.Exists(hook) || !File.Exists(probe))
            {
                Log($"包内探针缺失：{hook} / {probe}（查找目录：包目录\\agent、宿主目录\\agent）");
                return false;
            }

            _cmdSeq = 0;
            File.WriteAllText(_cmdFile, "", new System.Text.UTF8Encoding(false));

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
            // 与 WPF 同口径：追加而非覆盖，别把被测工程自己的启动钩子关掉
            string existingHooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") ?? "";
            psi.EnvironmentVariables["DOTNET_STARTUP_HOOKS"] =
                string.IsNullOrWhiteSpace(existingHooks) ? hook : hook + ";" + existingHooks;
            psi.EnvironmentVariables["QSCOPE_WINFORMS_PROBE"] = probe;
            if (!string.IsNullOrEmpty(context.DataDir))
                psi.EnvironmentVariables["QSCOPE_DATA_DIR"] = context.DataDir;

            TryKillLast(context.LastPid, context.LastStartTime);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) Log("[stdout] " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[stderr] " + e.Data); };
            proc.Exited += (_, _) => { OnStateChanged?.Invoke(false); };
            _proc = proc;
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _pid = proc.Id;
            _startTime = DateTime.Now;
            OnStateChanged?.Invoke(true);
            Log("started pid=" + _pid + " exe=" + exe);

            // 树文件轮询：探针 UI 线程落盘，宿主读到新快照就发 OnTree
            _treePoll = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                while (!_treePoll!.IsCancellationRequested)
                {
                    try
                    {
                        if (File.Exists(_treeFile))
                        {
                            var stamp = File.GetLastWriteTimeUtc(_treeFile).Ticks;
                            if (stamp != _treeStamp)
                            {
                                _treeStamp = stamp;
                                var snap = ParseTree(_treeFile);
                                if (snap != null) { _lastTree = snap; OnTree?.Invoke(snap); }
                            }
                        }
                        if (_proc is { HasExited: true }) { OnStateChanged?.Invoke(false); return; }
                    }
                    catch { /* 文件占用下一轮再读 */ }
                    await Task.Delay(200);
                }
            });
            return true;
        }
        catch (Exception ex)
        {
            Log("start failed: " + ex);
            return false;
        }
    }

    private void RememberIds(List<UiNode>? nodes)
    {
        if (nodes == null) return;
        foreach (var n in nodes)
        {
            // 宿主发 SET 时会剥掉首字符前缀，这里保留原始 id 即可（探针侧 id 无前缀）
            RememberIds(n.Children);
        }
    }

    public void Stop()
    {
        try { _treePoll?.Cancel(); } catch { /* 已释放就不用了 */ }
        try
        {
            if (_proc is { HasExited: false }) _proc.Kill(true);
        }
        catch { }
        _proc = null;
        OnStateChanged?.Invoke(false);
    }

    public async Task StopAsync() { Stop(); await Task.CompletedTask; }

    public void SendCommand(string cmd)
    {
        try
        {
            if (cmd.Trim().Equals("PATCH_ALL", StringComparison.OrdinalIgnoreCase)) { BuildPatches(); return; }
            if (cmd.Trim().Equals("APPLY", StringComparison.OrdinalIgnoreCase)) { ApplyPatches(); return; }
            lock (_cmdFile)
            {
                _cmdSeq++;
                File.AppendAllText(_cmdFile, _cmdSeq + "|" + cmd + Environment.NewLine, new System.Text.UTF8Encoding(false));
            }
            CommandSent?.Invoke(cmd);
        }
        catch (Exception ex) { Log("send failed: " + ex.Message); }
    }

    public Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000)
        => Task.FromResult(false);   // 第一版不做缩略图

    public Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
        => Task.FromResult<string?>(null);   // 第一版不做日志等待

    public void Dispose() { Stop(); GC.SuppressFinalize(this); }

    // ---------------- 工程定位 / exe 定位与构建 ----------------

    private static string? ResolveProject(string workdir)
    {
        try
        {
            return Directory.EnumerateFiles(workdir, "*.csproj", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                            && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                .OrderBy(f => f.Length)
                .FirstOrDefault(f =>
                {
                    try { return File.ReadAllText(f).Contains("UseWindowsForms", StringComparison.OrdinalIgnoreCase); }
                    catch { return false; }
                });
        }
        catch { return null; }
    }

    private static string? FindExe(string project)
    {
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(project)!, "bin");
            if (!Directory.Exists(dir)) return null;
            string name = ReadAssemblyName(project) ?? Path.GetFileNameWithoutExtension(project);
            var candidates = Directory.GetFiles(dir, name + ".exe", SearchOption.AllDirectories);
            if (candidates.Length == 0) return null;
            return candidates
                .OrderByDescending(p => p.Contains(Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar))
                .ThenByDescending(File.GetLastWriteTimeUtc)
                .First();
        }
        catch { return null; }
    }

    private static string? ReadAssemblyName(string project)
    {
        try
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                File.ReadAllText(project), "<AssemblyName>\\s*([^<\\s]+)\\s*</AssemblyName>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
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

    private static string? FindAgentDir(string? hint = null)
    {
        // 与 WPF 会话同款：程序集旁（宿主 plugins\qscope.arch.winforms\agent）、输出根 agent、
        // 再加显式 hint（宿主/测试按工程传）。校验标准是钩子+探针 dll 都在。
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(hint)) candidates.Add(hint);
        string? asmDir = Path.GetDirectoryName(typeof(WinFormsProbeSession).Assembly.Location);
        if (!string.IsNullOrEmpty(asmDir)) candidates.Add(Path.Combine(asmDir, "agent"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "agent"));
        foreach (string dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "hooks", "QScope.Arch.Winforms.Hook.dll"))
                && File.Exists(Path.Combine(dir, "probe", "QScope.Arch.Winforms.Probe.dll")))
                return dir;
        }
        return null;
    }

    private static void TryKillLast(int? pid, DateTime? startTime)
    {
        try
        {
            if (pid is not { } p) return;
            var proc = Process.GetProcessById(p);
            if (startTime == null || proc.StartTime == startTime) proc.Kill(true);
        }
        catch { /* 进程不存在/权限不足：无所谓 */ }
    }

    private void Log(string msg)
    {
        OnLog?.Invoke("[WinForms] " + msg);
        try
        {
            if (_sid.Length == 0) return;
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_host_" + _sid + ".txt"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
        }
        catch { }
    }
    // ---------------- 树解析（与 WPF 会话同一协议：roots 数组 → UiNode 树） ----------------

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
            // UiNode.Name 是显示文本（PyQt 语义）：优先 Text，退回自动化名
            Name = Str(e, "Text") is { Length: > 0 } text ? text : Str(e, "Name"),
            Role = Str(e, "Role"),
            Fg = Str(e, "Fg"),
            Bg = Str(e, "Bg"),
            BgEditable = !e.TryGetProperty("BgEditable", out var bge) || bge.ValueKind != JsonValueKind.False,
            Checked = e.TryGetProperty("Checked", out var ck) && ck.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? ck.GetBoolean() : null,
            X = Int(e, "X"), Y = Int(e, "Y"), W = Int(e, "W"), H = Int(e, "H"),
            ScreenX = Int(e, "ScreenX"), ScreenY = Int(e, "ScreenY"),
            Visible = Bool(e, "Visible"),
            Enabled = Bool(e, "Enabled", true),
            WindowTitle = Str(e, "WindowTitle"),
            Children = new List<UiNode>(),
        };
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
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static bool Bool(JsonElement e, string name, bool def = false)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True ? true
         : v.ValueKind == JsonValueKind.False ? false : def;
    // ---------------- Designer.cs 回写管道（对应 WPF 的 XamlPatcher 管道） ----------------

    private TreeSnapshot? _lastTree;
    private readonly List<DesignerPatcher.Op> _ops = new();

    /// <summary>读探针 diff → 映射控件 → 生成 Designer.cs 文本补丁 → OnPatch 给宿主预览。</summary>
    private void BuildPatches()
    {
        _ops.Clear();
        var skipped = new List<string>();
        try
        {
            var diffPath = Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_diff_" + _sid + ".json");
            if (!File.Exists(diffPath)) { Log("PATCH_ALL: 0 处改动"); return; }

            var nodes = new Dictionary<string, UiNode>(StringComparer.Ordinal);
            void Collect(UiNode n) { nodes[n.Id] = n; foreach (var c in n.Children ?? new()) Collect(c); }
            foreach (var w in _lastTree?.Windows ?? new()) Collect(w);

            using var doc = JsonDocument.Parse(File.ReadAllText(diffPath));
            var entries = new List<(string Id, string ObjName, string Prop, string New, string RootCls)>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                string id = e.TryGetProperty("Id", out var idEl) ? idEl.GetString() ?? "" : "";
                string prop = e.TryGetProperty("Prop", out var pEl) ? pEl.GetString() ?? "" : "";
                string val = e.TryGetProperty("New", out var nEl) ? nEl.GetString() ?? "" : "";
                if (!nodes.TryGetValue(id, out var node)) { skipped.Add($"{id}.{prop}：节点已消失"); continue; }
                if (string.IsNullOrEmpty(node.ObjectName)) { skipped.Add($"{node.Cls}.{prop}：未命名控件不支持回写"); continue; }
                UiNode root = node;
                while (root.Parent != null) root = root.Parent;
                string? designer = FindDesignerFile(_workdir, root.Cls);
                if (designer == null) { skipped.Add($"{node.ObjectName}：找不到 {root.Cls}.Designer.cs"); continue; }
                entries.Add((id, node.ObjectName, prop, val, designer));
            }

            // 每个控件一个合并补丁
            foreach (var group in entries.GroupBy(x => (x.ObjName, x.RootCls)))
            {
                var first = group.First();
                var changes = group.GroupBy(x => x.Prop, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last().New, StringComparer.OrdinalIgnoreCase);
                var op = DesignerPatcher.BuildMerged(first.RootCls != null
                    ? FindDesignerFile(_workdir, first.RootCls) ?? ""
                    : "", first.ObjName, changes, out var why, out var ignored);
                skipped.AddRange(ignored);
                if (op == null) { if (why.Length > 0) skipped.Add(why); continue; }
                _ops.Add(op);
            }

            // 预览按文件合并：同一 Designer.cs 里改多个控件时不能给宿主重复的文件卡片，
            // 否则差异窗口会把同一个文件列两遍（与实际落盘行为也不一致）。
            var multi = _ops.GroupBy(o => o.File, StringComparer.OrdinalIgnoreCase)
                .Select(g => new MultiFilePatch
                {
                    File = g.Key,
                    Edits = g.Select(o => new PatchEdit
                    {
                        Line = o.Line, Old = o.OldSnippet, New = o.NewSnippet,
                    }).ToList(),
                }).ToList();

            if (multi.Count > 0)
            {
                OnPatch?.Invoke(new SourcePatch
                {
                    Id = "winforms",
                    File = multi[0].File,
                    Widget = "WinForms",
                    MultiFiles = multi,
                    Skipped = skipped,
                });
            }
            Log($"PATCH_ALL: {_ops.Count} 处改动，{multi.Count} 个文件，跳过 {skipped.Count}");
        }
        catch (Exception ex) { Log("PATCH_ALL 失败：" + ex.Message); }
    }

    /// <summary>备份并落盘补丁，然后 CLEAR 清探针 diff（未保存归零）。</summary>
    private void ApplyPatches()
    {
        int files = 0;
        var historyFiles = new List<ChangeFile>();
        var errors = new List<string>();
        try
        {
            // 必须按文件分组：同一 Designer.cs 里改两个控件时，两个 Op 的偏移都是相对
            // **原始文件**算的。逐个 Op 读盘再写，第二次的偏移已经被第一次的写入顶偏，
            // 会把赋值行拼成语法错误（实测 this.btnB."B" = "BB";）。
            // 同文件的全部编辑合并后按偏移倒序一次性应用，与 WPF 侧同口径。
            foreach (var group in _ops.GroupBy(o => o.File, StringComparer.OrdinalIgnoreCase))
            {
                string path = group.Key;
                SourceTextFile.Content content;
                try { content = SourceTextFile.Read(path); }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(path)}：{ex.Message}"); continue; }

                string original = content.Text;
                var edits = new List<(int Offset, int Length, string Replacement, string Old, string Note)>();
                foreach (var op in group)
                {
                    foreach (var (offset, length, replacement) in op.Edits)
                    {
                        if (offset < 0 || length < 0 || offset + length > original.Length)
                        {
                            errors.Add($"{Path.GetFileName(path)}：{op.Note} 偏移越界，已跳过该条");
                            continue;
                        }
                        edits.Add((offset, length, replacement,
                            original.Substring(offset, length),
                            string.IsNullOrEmpty(op.Note) ? "Designer 回写" : op.Note));
                    }
                }
                if (edits.Count == 0)
                {
                    errors.Add($"{Path.GetFileName(path)}：没有可应用的改动");
                    continue;
                }

                string? backup = ChangeHistoryWriter.Backup(_dataDir, path);
                var changeEdits = new List<ChangeEdit>();
                foreach (var e in edits.OrderByDescending(x => x.Offset))
                {
                    changeEdits.Add(new ChangeEdit
                    {
                        Line = 1 + original.AsSpan(0, Math.Min(e.Offset, original.Length)).Count('\n'),
                        Old = e.Old,
                        New = e.Replacement,
                        Note = e.Note,
                    });
                }
                string text = DesignerPatcher.ApplyEdits(original,
                    edits.Select(e => (e.Offset, e.Length, e.Replacement)));

                SourceTextFile.Write(path, text, content.EncodingName, content.HasBom);
                files++;
                historyFiles.Add(new ChangeFile { Path = path, BackupDir = backup, Edits = changeEdits });
                Log("written: " + path);
            }

            int total = historyFiles.Sum(f => f.Edits.Count);
            ChangeHistoryWriter.Record(_dataDir, "winforms-patch", historyFiles, errors);
            Log($"APPLY_OK：写入 {files} 个文件，{total} 处改动"
                + (errors.Count > 0 ? $"；{errors.Count} 项跳过" : ""));
            _ops.Clear();
            SendCommand("CLEAR");
            OnChangedCount?.Invoke(0);
        }
        catch (Exception ex) { Log("APPLY 失败：" + ex.Message); }
    }

    private static string? FindDesignerFile(string workdir, string rootCls)
    {
        if (string.IsNullOrEmpty(rootCls)) return null;
        try
        {
            return Directory.EnumerateFiles(workdir, rootCls + ".Designer.cs", SearchOption.AllDirectories)
                .FirstOrDefault(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        }
        catch { return null; }
    }
}
