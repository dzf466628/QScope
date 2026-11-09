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
    private TreeSnapshot? _lastTree;
    private long _cmdSeq;
    private readonly object _cmdLock = new();
    private string _diffFile = "";
    private string? _dataDir;
    private readonly List<XamlPatcher.Op> _ops = new();
    private readonly List<(string Prefix, TaskCompletionSource<string?> Tcs)> _logWaiters = new();
    private string _pickFile = "";
    private CancellationTokenSource? _pickPoll;
    private string _previewPath = "";
    private string _noticeFile = "";
    private int _noticeSeen;
    private string _selectedId = "";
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
            _diffFile = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_diff_" + _sid + ".json");
            _pickFile = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_pick_" + _sid + ".json");
            _previewPath = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_preview_" + _sid + ".png");
            _noticeFile = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_notice_" + _sid + ".txt");
            _noticeSeen = 0;
            _dataDir = context.DataDir;

            string? project = ResolveProject(context.WorkDir, context.Entry);
            if (project == null) { Log("找不到 WPF 工程文件（.csproj）"); return false; }

            string? exe = FindExe(project) ?? BuildProject(project);
            if (exe == null) { Log("构建后仍找不到可执行文件，请手动构建一次"); return false; }

            // agent 随“包”发布，不在宿主 bin 下：必须从本程序集所在目录找。
            // （之前用 AppContext.BaseDirectory，宿主里指向 bin\Debug\net8.0-windows\agent，必然缺失）
            string? agent = FindAgentDir();
            string hook = Path.Combine(agent ?? "", "hooks", "QScope.Arch.Wpf.Hook.dll");
            string probe = Path.Combine(agent ?? "", "probe", "QScope.Arch.Wpf.Probe.dll");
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
            // 追加而不是覆盖：DOTNET_STARTUP_HOOKS 是分号分隔的列表，被测工程自己
            // （或它用的诊断/插桩库）可能已经挂了一个钩子。覆盖会静默改掉它的行为，
            // 与「零侵入」直接冲突。QScope 的钩子排在前面，自己的初始化先完成。
            string existingHooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") ?? "";
            psi.EnvironmentVariables["DOTNET_STARTUP_HOOKS"] =
                string.IsNullOrWhiteSpace(existingHooks) ? hook : hook + ";" + existingHooks;
            psi.EnvironmentVariables["QSCOPE_WPF_PROBE"] = probe;
            if (!string.IsNullOrEmpty(context.DataDir))
                psi.EnvironmentVariables["QSCOPE_DATA_DIR"] = context.DataDir;

            TryKillLast(context.LastPid, context.LastStartTime);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("QSCOPE_NOTE:", StringComparison.Ordinal))
                    Log(e.Data["QSCOPE_NOTE:".Length..]);   // 探针提示直接进宿主日志，不加 [stdout] 噪音
                else
                    Log("[stdout] " + e.Data);
            };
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
            else if (cmd.StartsWith("HOVERAT:", StringComparison.Ordinal))
            {
                var hp = cmd.Split(':');
                if (hp.Length == 3) wire = $"HOVERAT|{hp[1]}|{hp[2]}";
            }
            else if (cmd.Trim().Equals("HOVER_OFF", StringComparison.OrdinalIgnoreCase))
            {
                wire = "HOVER_OFF";
            }
            else if (cmd.StartsWith("PICKAT:", StringComparison.Ordinal))
            {
                var parts = cmd.Split(':');
                if (parts.Length == 3)
                {
                    wire = $"PICKAT|{parts[1]}|{parts[2]}";
                    StartPickPoll();
                }
            }
            else if (cmd.Trim().Equals("PICK_ON", StringComparison.OrdinalIgnoreCase))
            {
                wire = "PICK_ON";
                StartPickPoll();
            }
            else if (cmd.Trim().Equals("PICK_OFF", StringComparison.OrdinalIgnoreCase))
            {
                StopPickPoll();
                wire = "PICK_OFF";
            }
            else if (cmd.Trim().Equals("CLEAR", StringComparison.OrdinalIgnoreCase))
            {
                StopPickPoll();
                wire = "CLEAR";
            }
            else if (cmd.Trim().Equals("PATCH_ALL", StringComparison.OrdinalIgnoreCase))
            {
                BuildPatches();
                return;
            }
            else if (cmd.Trim().Equals("APPLY", StringComparison.OrdinalIgnoreCase))
            {
                ApplyPatches();
                return;
            }
            else if (cmd.StartsWith("SELECT:", StringComparison.Ordinal))
            {
                // 宿主：SELECT:<id 去掉首字符>；渲染选中控件预览图并通知宿主
                _selectedId = NormalizeId(cmd[7..]);
                wire = $"SELECT|{_selectedId}|{_previewPath}";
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
            WriteCmd(wire);

            bool isSelect = cmd.StartsWith("SELECT:", StringComparison.Ordinal);
            if (!isSelect)
            {
                _ = Task.Run(() =>
                {
                    var snap = WaitForTree(TimeSpan.FromSeconds(3), forceNew: true);
                    if (snap != null) OnTree?.Invoke(snap);
                    // 改完属性后刷新预览图，否则图片还是改之前的样子
                    if (_selectedId.Length > 0) RefreshPreview();
                });
            }
            else
            {
                _ = Task.Run(RefreshPreview);
            }
        }
        catch (Exception ex) { Log("命令失败：" + ex.Message); }
    }

    /// <summary>追加一条命令（序号|命令）。覆盖写会在探针 150ms 轮询间隔内丢命令。</summary>
    private void WriteCmd(string wire)
    {
        lock (_cmdLock)
        {
            File.AppendAllText(_cmdFile, $"{++_cmdSeq}|{wire}\n", new System.Text.UTF8Encoding(false));
        }
    }

    /// <summary>等预览图更新并通知宿主（同一路径覆盖写，宿主按内容重新加载）。</summary>
    private void RefreshPreview()
    {
        try
        {
            if (_previewPath.Length == 0) return;
            long before = File.Exists(_previewPath) ? File.GetLastWriteTimeUtc(_previewPath).Ticks : 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2000)
            {
                if (File.Exists(_previewPath))
                {
                    long now = File.GetLastWriteTimeUtc(_previewPath).Ticks;
                    if (now != before || before == 0)
                    {
                        OnPreview?.Invoke(_previewPath);
                        return;
                    }
                }
                Thread.Sleep(60);
            }
        }
        catch { }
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
    {
        if (!IsRunning) return Task.FromResult(false);
        try
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            WriteCmd($"THUMB|{outPath}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try
                {
                    if (File.Exists(outPath) && new FileInfo(outPath).Length > 0) return Task.FromResult(true);
                }
                catch { }
                Thread.Sleep(100);
            }
        }
        catch (Exception ex) { Log("缩略图失败：" + ex.Message); }
        return Task.FromResult(false);
    }

    private void StartPickPoll()
    {
        StopPickPoll();
        var cts = new CancellationTokenSource();
        _pickPoll = cts;
        _ = Task.Run(async () =>
        {
            // 按“内容”而不是时间戳判断新旧：文件系统时间戳可能重合，会漏掉一次拾取
            string last = File.Exists(_pickFile) ? File.ReadAllText(_pickFile) : "";
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (File.Exists(_pickFile))
                    {
                        string raw = File.ReadAllText(_pickFile);
                        if (raw.Length > 0 && raw != last)
                        {
                            last = raw;
                            using var doc = JsonDocument.Parse(raw);
                            string id = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                            var node = FindNode(id);
                            if (node != null) OnClick?.Invoke(node);
                        }
                    }
                }
                catch { }
                await Task.Delay(120, cts.Token).ContinueWith(_ => { });
            }
        });
    }

    private void StopPickPoll()
    {
        try { _pickPoll?.Cancel(); } catch { }
        _pickPoll = null;
    }

    private UiNode? FindNode(string id)
    {
        UiNode? found = null;
        void Walk(UiNode n)
        {
            if (found != null) return;
            if (n.Id == id) { found = n; return; }
            foreach (var c in n.Children ?? new()) Walk(c);
        }
        foreach (var w in _lastTree?.Windows ?? new()) Walk(w);
        return found;
    }

    public Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
    {
        // 超时必须返回 null：宿主用 == null 判超时，返回空串会被当成“成功但没有内容”
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_logWaiters) _logWaiters.Add((prefix, tcs));
        _ = Task.Delay(timeoutMs).ContinueWith(_ =>
        {
            lock (_logWaiters) _logWaiters.RemoveAll(w => ReferenceEquals(w.Tcs, tcs));
            tcs.TrySetResult(null);
        });
        return tcs.Task;
    }

    /// <summary>把探针记录的未写回改动映射成 XAML 文本补丁，交给宿主预览。</summary>
    private void BuildPatches()
    {
        _ops.Clear();
        var skipped = new List<string>();
        try
        {
            if (!File.Exists(_diffFile)) { Log("PATCH_ALL: 0 处改动"); return; }

            using var doc = JsonDocument.Parse(File.ReadAllText(_diffFile));
            var nodes = new Dictionary<string, UiNode>(StringComparer.Ordinal);
            void Collect(UiNode n)
            {
                nodes[n.Id] = n;
                foreach (var c in n.Children ?? new()) Collect(c);
            }
            foreach (var w in _lastTree?.Windows ?? new()) Collect(w);

            var byFile = new Dictionary<string, List<XamlPatcher.Op>>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<(string Id, string Prop, string Val, UiNode Node, string File)>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                string id = e.TryGetProperty("Id", out var idEl) ? idEl.GetString() ?? "" : "";
                string prop = e.TryGetProperty("Prop", out var pEl) ? pEl.GetString() ?? "" : "";
                string val = e.TryGetProperty("New", out var nEl) ? nEl.GetString() ?? "" : "";
                if (!nodes.TryGetValue(id, out var node)) { skipped.Add($"{id}.{prop}：节点已消失"); continue; }
                if (string.IsNullOrEmpty(node.ObjectName)) { skipped.Add($"{node.Cls}.{prop}：未命名控件不支持回写"); continue; }

                UiNode root = node;
                while (root.Parent != null) root = root.Parent;
                string? file = FindXamlFile(_workdir, root.Cls);
                if (file == null) { skipped.Add($"{node.ObjectName}：找不到对应的 XAML 文件"); continue; }
                entries.Add((id, prop, val, node, file));
            }

            // 每个控件只生成“一个最终标签”补丁：多属性同时插入时按偏移打补丁会互相覆盖。
            foreach (var group in entries.GroupBy(x => x.Id, StringComparer.Ordinal))
            {
                var list0 = group.ToList();
                var first = list0[0];
                var changes = list0.GroupBy(x => x.Prop)
                    .ToDictionary(g => g.Key, g => g.Last().Val);
                var op = XamlPatcher.BuildMerged(first.File, first.Node.ObjectName, first.Node.Cls,
                    changes, out string why, out var ignored);
                skipped.AddRange(ignored);
                if (op == null) { skipped.Add(why); continue; }
                if (!byFile.TryGetValue(first.File, out var lb))
                    byFile[first.File] = lb = new List<XamlPatcher.Op>();
                lb.Add(op);
                _ops.Add(op);
            }

            var multi = byFile.Select(kv => new MultiFilePatch
            {
                File = kv.Key,
                Edits = kv.Value.Select(o => new PatchEdit
                {
                    Line = o.Line,
                    Old = o.OldSnippet,
                    New = o.NewSnippet,
                }).ToList(),
            }).ToList();

            if (multi.Count > 0)
            {
                OnPatch?.Invoke(new SourcePatch
                {
                    Id = "wpf",
                    File = multi[0].File,
                    Widget = "WPF",
                    MultiFiles = multi,
                    Skipped = skipped,
                });
            }
            Log($"PATCH_ALL: {_ops.Count} 处改动，{multi.Count} 个文件，跳过 {skipped.Count}");
        }
        catch (Exception ex)
        {
            Log("PATCH_ALL 失败：" + ex.Message);
        }
    }

    private void ApplyPatches()
    {
        int files = 0;
        var historyFiles = new List<ChangeFile>();
        var errors = new List<string>();
        try
        {
            foreach (var group in _ops.GroupBy(o => o.File, StringComparer.OrdinalIgnoreCase))
            {
                string path = group.Key;
                SourceTextFile.Content content;
                try { content = SourceTextFile.Read(path); }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(path)}：{ex.Message}"); continue; }

                string original = content.Text;
                string? backup = ChangeHistoryWriter.Backup(_dataDir, path);
                string text = original;
                var changeEdits = new List<ChangeEdit>();
                foreach (var op in group.OrderByDescending(o => o.Offset))
                {
                    if (op.Offset < 0 || op.Length < 0 || op.Offset + op.Length > original.Length)
                    {
                        errors.Add($"{Path.GetFileName(path)}：{op.Element}.{op.Attribute} 偏移越界，已跳过");
                        continue;
                    }
                    if (op.Replacement != null)
                        text = text.Remove(op.Offset, op.Length).Insert(op.Offset, op.Replacement);
                    else if (op.Length > 0)
                        text = text.Remove(op.Offset, op.Length).Insert(op.Offset, op.NewValue);
                    else
                        text = text.Insert(op.Offset, $" {op.Attribute}=\"{op.NewValue}\"");

                    changeEdits.Add(new ChangeEdit
                    {
                        Line = op.Line,
                        Old = op.OldSnippet,
                        New = op.NewSnippet,
                        Note = "XAML 回写（" + op.Attribute + "）",
                    });
                }

                SourceTextFile.Write(path, text, content.EncodingName, content.HasBom);
                files++;
                historyFiles.Add(new ChangeFile { Path = path, BackupDir = backup, Edits = changeEdits });
            }

            ChangeHistoryWriter.Record(_dataDir, "wpf-patch", historyFiles, errors);
            Log($"APPLY_OK：写入 {files} 个文件，{historyFiles.Sum(f => f.Edits.Count)} 处改动"
                + (errors.Count > 0 ? $"；{errors.Count} 项跳过" : ""));
            _ops.Clear();
            WriteCmd("CLEAR");
            OnChangedCount?.Invoke(0);
        }
        catch (Exception ex)
        {
            Log("APPLY 失败：" + ex.Message);
        }
    }

    private static string? FindXamlFile(string root, string windowClass)
    {
        try
        {
            var files = Directory.GetFiles(root, "*.xaml", SearchOption.AllDirectories)
                .Where(p => !p.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                         && !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .ToList();
            string exact = Path.Combine(root, windowClass + ".xaml");
            if (File.Exists(exact)) return exact;
            return files.FirstOrDefault(p => File.ReadAllText(p).Contains("x:Class=\"" + windowClass, StringComparison.Ordinal))
                ?? files.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p)
                    .Equals(windowClass, StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    public void Stop()
    {
        StopPickPoll();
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
            foreach (string f in new[] { _cmdFile, _diffFile, _pickFile, _previewPath, _treeFile, _noticeFile })
            {
                try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
            OnChangedCount?.Invoke(0);
            OnStateChanged?.Invoke(false);
        }
    }

    public Task StopAsync() { Stop(); return Task.CompletedTask; }

    public void Dispose() => Stop();

    // ---------------- 工程 / 产物 / 树 ----------------

    /// <summary>
    /// 找包内 agent 目录：优先本程序集旁（宿主 plugins\qscope.arch.wpf\agent、冒烟输出\agent），
    /// 再退回宿主/测试输出根（老布局）。两者都没有才返回 null。
    /// </summary>
    private static string? FindAgentDir()
    {
        var candidates = new List<string>();
        string? asmDir = Path.GetDirectoryName(typeof(WpfProbeSession).Assembly.Location);
        if (!string.IsNullOrEmpty(asmDir)) candidates.Add(Path.Combine(asmDir, "agent"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "agent"));

        foreach (string dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "hooks", "QScope.Arch.Wpf.Hook.dll"))
                && File.Exists(Path.Combine(dir, "probe", "QScope.Arch.Wpf.Probe.dll")))
                return dir;
        }
        return null;
    }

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

            string name = ReadAssemblyName(project) ?? Path.GetFileNameWithoutExtension(project);
            var candidates = Directory.GetFiles(dir, name + ".exe", SearchOption.AllDirectories);
            if (candidates.Length == 0) return null;   // 宁可返回 null 去构建，也不猜别的 exe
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
            _lastTree = snap;
            snap.Count = snap.Windows.Sum(CountOf);
            UpdateChangedCount();
            DrainNotices();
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
            Fg = Str(e, "Fg"),
            HoverEditable = true,                        // 探针用 MouseEnter/Leave 模拟悬浮态
            RadiusEditable = Str(e, "Cls") is "Border" or "Button",  // Border 原生；Button 走受控模板
            Bg = Str(e, "Bg"),
            BgEditable = !e.TryGetProperty("BgEditable", out var bge) || bge.ValueKind != JsonValueKind.False,
            Checked = e.TryGetProperty("Checked", out var ck) && ck.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? ck.GetBoolean() : null,
            Value = e.TryGetProperty("Value", out var val) && val.ValueKind == JsonValueKind.Number
                ? val.GetDouble() : null,
            Radius = Str(e, "Radius"),
            StyleEditable = Bool(e, "StyleEditable"),
            Padding = Str(e, "Padding") is { Length: > 0 } pad ? pad : null,
            BorderBrush = Str(e, "BorderBrush") is { Length: > 0 } bbr ? bbr : null,
            BorderThickness = Str(e, "BorderThickness") is { Length: > 0 } bth ? bth : null,
            HasShadow = Bool(e, "HasShadow"),
            ShadowColor = Str(e, "ShadowColor"),
            ShadowBlur = Str(e, "ShadowBlur"),
            ShadowDepth = Str(e, "ShadowDepth"),
            SrcFile = Str(e, "SrcFile"),
            SrcPath = Str(e, "SrcPath"),
            SrcLine = Int(e, "SrcLine"),
            Masked = Bool(e, "Masked") ? true : null,
            InLayout = Bool(e, "InLayout"),
            X = Int(e, "X"),
            Y = Int(e, "Y"),
            W = Int(e, "W"),
            H = Int(e, "H"),
            ScreenX = Int(e, "ScreenX"),
            ScreenY = Int(e, "ScreenY"),
            Visible = Bool(e, "Visible"),
            Enabled = Bool(e, "Enabled", true),
            WindowTitle = Str(e, "WindowTitle"),
            WindowOpacity = e.TryGetProperty("WindowOpacity", out var wop) && wop.ValueKind == JsonValueKind.Number
                ? wop.GetDouble() : (double?)null,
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
                Strikeout = Bool(font, "Strikeout"),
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

    /// <summary>把探针的提示（绑定覆盖等）转成宿主日志，每行只报一次。</summary>
    private void DrainNotices()
    {
        try
        {
            if (!File.Exists(_noticeFile)) return;
            string[] lines = File.ReadAllLines(_noticeFile);
            for (int i = _noticeSeen; i < lines.Length; i++)
            {
                string msg = lines[i].Trim();
                if (msg.Length > 0) Log(msg);
            }
            _noticeSeen = lines.Length;
        }
        catch { }
    }

    /// <summary>未写回的改动数：宿主用它显示“N 处未保存”并决定离开前是否拦截。</summary>
    private void UpdateChangedCount()
    {
        try
        {
            int n = 0;
            if (File.Exists(_diffFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_diffFile));
                if (doc.RootElement.ValueKind == JsonValueKind.Array) n = doc.RootElement.GetArrayLength();
            }
            OnChangedCount?.Invoke(n);
        }
        catch { }
    }

    private void Log(string msg)
    {
        OnLog?.Invoke(msg);
        List<(string Prefix, TaskCompletionSource<string?> Tcs)>? done = null;
        lock (_logWaiters)
        {
            foreach (var w in _logWaiters.Where(w => msg.Contains(w.Prefix, StringComparison.Ordinal)).ToList())
            {
                (done ??= new()).Add(w);
                _logWaiters.Remove(w);
            }
        }
        if (done == null) return;
        foreach (var w in done) w.Tcs.TrySetResult(msg);
    }
}
