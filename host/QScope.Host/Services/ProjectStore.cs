// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>每个工程自己的界面状态（跟着工程走，不再是全局一套）。</summary>
public sealed class ProjectUiState
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool ShowInternal { get; set; }
    /// <summary>「显示隐藏元素」开关。与 ShowInternal 对称：网页模式有大量
    /// display:none / 0×0 的 Modal/Overlay，默认收起；这个偏好同样按工程记忆，
    /// 否则切工程会互相干扰（以前只有 ShowInternal 记忆，隐藏开关是全局串味的）。</summary>
    public bool ShowHidden { get; set; }
    public string? FilterKeyword { get; set; }
    /// <summary>展开的树节点 id（切换工程后恢复现场用）。</summary>
    public List<string>? TreeExpanded { get; set; }
    /// <summary>
    /// 展开节点的**稳定身份**（objectName + 类名 + 父链）。
    /// 控件重建后 id 会变，只靠 TreeExpanded 里的 id 恢复不了现场 ——
    /// 这也是"展开一下子又关上"的另一半原因。
    /// </summary>
    public List<string>? TreeExpandedKeys { get; set; }
}

/// <summary>上次收树的规模，首页卡片上显示，用户一眼看出这工程多大。</summary>
public sealed class ProjectStats
{
    public int Windows { get; set; }
    public int Widgets { get; set; }
    /// <summary>网页工程用：DOM 节点数。</summary>
    public int Nodes { get; set; }
}

/// <summary>
/// 一条工程记录。工程 = 一个已存在的文件夹，QScope 只记住它，不创建也不改动它。
/// 全部字段都写在 %APPDATA%\QScope\projects\&lt;路径哈希&gt;.json，不写进用户工程。
/// </summary>
public sealed class ProjectRecord
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>pyqt | web | android（android 没有入口文件，Entry 为空）</summary>
    public string Kind { get; set; } = "pyqt";
    public string? Entry { get; set; }
    /// <summary>本工程自己的解释器（手动指定过也记在这里，换回来不会丢）。</summary>
    public string? PythonExe { get; set; }
    public DateTime LastOpened { get; set; }
    public int OpenCount { get; set; }
    public bool Pinned { get; set; }
    public ProjectUiState Ui { get; set; } = new();
    public ProjectStats Stats { get; set; } = new();
    /// <summary>
    /// 上次启动的探针进程 PID 与启动时刻：下次启动时用它精确清理"没退干净的残留"
    /// （按命令行匹配会在路径大小写不一致、或目标进程权限更高读不到命令行时漏掉）。
    /// 正常退出/离开工程时会清空，避免长期留着一个可能被系统复用的 PID。
    /// </summary>
    public int? LastProbePid { get; set; }
    public DateTime? LastProbeStart { get; set; }

    /// <summary>首页卡片与标题栏显示的名字；没设过就用文件夹名。派生字段，不落盘。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name : System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));

    public bool SameAs(string other)
        => ProjectStore.Normalize(Path) == ProjectStore.Normalize(other);
}

/// <summary>历史里的一条行级改动（探针落盘时写入）。</summary>
public sealed class ChangeEdit
{
    public int Line { get; set; }
    public int EndLine { get; set; }
    public string Note { get; set; } = "";
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
    public bool InsertBefore { get; set; }
    public bool InsertAfter { get; set; }

    /// <summary>「第 12 行 · 文本」这种定位描述。</summary>
    public string WhereText
    {
        get
        {
            var kind = InsertAfter ? "新增" : InsertBefore ? "新增" : "改动";
            return EndLine > Line ? $"第 {Line}-{EndLine} 行 · {kind}" : $"第 {Line} 行 · {kind}";
        }
    }

    public string NoteText => string.IsNullOrEmpty(Note) ? "未标注" : Note;
}

/// <summary>历史里被改动的单个文件。</summary>
public sealed class ChangeFile
{
    public string Path { get; set; } = "";
    public List<ChangeEdit> Edits { get; set; } = new();
    /// <summary>这次改动之前的原件备份目录名（相对该工程的 backup 目录）。</summary>
    public string? BackupDir { get; set; }

    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// 一条改动历史 —— 对应「点了一次保存修改到源码」。像 git 的 commit：
/// 有时间、改了哪些文件的哪些行、以及这次改动前的备份在哪（用于回退）。
/// </summary>
public sealed class ChangeEntry
{
    public DateTime Time { get; set; }
    public string Source { get; set; } = "";
    public List<ChangeFile> Files { get; set; } = new();
    public int TotalEdits { get; set; }
    public List<string> Skipped { get; set; } = new();

    // ---- 下面几项是读取时补上的展示信息，不落盘 ----
    [System.Text.Json.Serialization.JsonIgnore] public string ProjectPath { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore] public string ProjectName { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText => Time.ToString("MM-dd HH:mm");

    [System.Text.Json.Serialization.JsonIgnore]
    public string SummaryText => $"{Files.Count} 个文件 · {TotalEdits} 处改动";

    [System.Text.Json.Serialization.JsonIgnore]
    public string FileText
    {
        get
        {
            var names = Files.Select(f => f.FileName).ToList();
            return names.Count <= 4 ? string.Join("  ", names)
                                    : string.Join("  ", names.Take(4)) + $" 等 {names.Count} 个";
        }
    }

    /// <summary>改动类型汇总（"文本 / 颜色字号"），让用户一眼看出这次动了什么。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string NoteText
    {
        get
        {
            var notes = Files.SelectMany(f => f.Edits)
                             .Select(e => e.Note)
                             .Where(n => !string.IsNullOrEmpty(n))
                             .Select(n => n.Split('（')[0])
                             .Distinct()
                             .ToList();
            return notes.Count == 0 ? "改动" : string.Join(" / ", notes);
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanRevert => Files.Any(f => !string.IsNullOrEmpty(f.BackupDir));

    [System.Text.Json.Serialization.JsonIgnore]
    public string RevertHint => CanRevert ? "回退到这次之前" : "这次改动没有备份，无法回退";
}

/// <summary>一次历史回退的结果，包含可向用户展示的备份与历史记录状态。</summary>
public sealed class RevertResult
{
    public int Reverted { get; internal set; }
    public int BackedUp { get; internal set; }
    public bool HistoryRecorded { get; internal set; }
    public List<string> Errors { get; } = new();
}

/// <summary>
/// 工程库的持久化。
///
/// 目录布局：
///   %APPDATA%\QScope\projects\&lt;哈希&gt;.json     工程记录
///   %APPDATA%\QScope\projects\&lt;哈希&gt;.png      首页缩略图
///   %APPDATA%\QScope\projects\&lt;哈希&gt;\         该工程的私有数据（下称「数据目录」）
///       ├─ history.jsonl                        改动历史，一行一条
///       └─ backup\&lt;时间戳&gt;-&lt;文件名&gt;\          每次落盘前的原件备份
///
/// 用「规范化路径的哈希」当文件名，而不是直接拿路径当文件名：避免非法字符、
/// 超长路径，也避免在文件名里泄露用户目录结构。原始路径存在记录里，可反查。
/// </summary>
public static class ProjectStore
{
    /// <summary>
    /// 改动历史保留条数（同时决定备份最多留多少份）。
    /// 单一来源：宿主这边的 ChangeHistory 与探针那边的 runtime 都按它来，
    /// 两边保留策略不一致会导致「历史里有条目、备份已被清」。
    /// </summary>
    public const int HistoryKeep = 50;

    public static string RootDir
    {
        get
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QScope");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ProjectsDir
    {
        get
        {
            var dir = System.IO.Path.Combine(RootDir, "projects");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>规范化路径：全路径 + 去掉尾部分隔符 + 大小写归一，作为工程身份。</summary>
    public static string Normalize(string path)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            return full.TrimEnd('\\', '/').ToLowerInvariant();
        }
        catch
        {
            return (path ?? "").TrimEnd('\\', '/').ToLowerInvariant();
        }
    }

    public static string HashOf(string path)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(Normalize(path)));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static string RecordPath(string projectPath)
        => System.IO.Path.Combine(ProjectsDir, HashOf(projectPath) + ".json");

    public static string ThumbnailPath(string projectPath)
        => System.IO.Path.Combine(ProjectsDir, HashOf(projectPath) + ".png");

    public static ProjectRecord? Load(string projectPath)
    {
        try
        {
            var p = RecordPath(projectPath);
            if (!File.Exists(p)) return null;
            return JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(p));
        }
        catch { return null; }
    }

    /// <summary>列出全部工程记录：置顶的在前，其余按最后打开时间倒序。</summary>
    public static List<ProjectRecord> LoadAll()
    {
        var list = new List<ProjectRecord>();
        try
        {
            foreach (var f in Directory.GetFiles(ProjectsDir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(f));
                    if (r != null && !string.IsNullOrWhiteSpace(r.Path)) list.Add(r);
                }
                catch { /* 单条损坏不影响其它工程 */ }
            }
        }
        catch { /* 目录不可读：当作空库 */ }

        return list
            .OrderByDescending(r => r.Pinned)
            .ThenByDescending(r => r.LastOpened)
            .ToList();
    }

    /// <summary>写入记录（原子替换：先写临时文件再 Move，避免半截 JSON）。</summary>
    public static void Save(ProjectRecord record)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(record.Path)) return;
            var p = RecordPath(record.Path);
            var tmp = p + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, JsonOpts));
            File.Move(tmp, p, overwrite: true);
        }
        catch (Exception ex)
        {
            // 这次不崩，但工程记录没进库 = 用户下次在首页找不到它。必须留痕。
            AppLog.WarnOnce("project-save", "工程记录没写进工程库（下次可能找不到这个工程）：" + ex.Message);
        }
    }

    public static void Delete(string projectPath)
    {
        try
        {
            var p = RecordPath(projectPath);
            if (File.Exists(p)) File.Delete(p);
            var t = ThumbnailPath(projectPath);
            if (File.Exists(t)) File.Delete(t);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>把一批工程按最后打开时间倒序排列（首页用）。</summary>
    public static List<ProjectRecord> Sort(IEnumerable<ProjectRecord> src)
        => src.OrderByDescending(r => r.Pinned)
              .ThenByDescending(r => r.LastOpened)
              .ToList();

    // ---------------- 工程数据目录 / 改动历史 ----------------

    /// <summary>
    /// 某个工程的私有数据目录（备份 + 改动历史）。探针通过 QSCOPE_DATA_DIR 拿到它，
    /// 所有落盘产物都写在这儿，一个字节都不进用户的工程目录。
    /// </summary>
    public static string DataDirFor(string projectPath)
    {
        var dir = System.IO.Path.Combine(ProjectsDir, HashOf(projectPath));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string HistoryFileFor(string projectPath)
        => System.IO.Path.Combine(DataDirFor(projectPath), "history.jsonl");

    public static string BackupDirFor(string projectPath)
        => System.IO.Path.Combine(DataDirFor(projectPath), "backup");

    private static readonly JsonSerializerOptions HistoryOpts = new()
    {
        PropertyNameCaseInsensitive = true,   // 探针写的是小写键（time/files/…）
    };

    /// <summary>读某个工程的改动历史，按时间倒序（最新在前）。</summary>
    public static List<ChangeEntry> LoadHistory(string projectPath, int max = 200)
    {
        var list = new List<ChangeEntry>();
        try
        {
            var file = HistoryFileFor(projectPath);
            if (!File.Exists(file)) return list;
            var name = System.IO.Path.GetFileName(projectPath.TrimEnd('\\', '/'));
            foreach (var line in File.ReadLines(file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var e = JsonSerializer.Deserialize<ChangeEntry>(line, HistoryOpts);
                    if (e == null || e.Files.Count == 0) continue;
                    e.ProjectPath = projectPath;
                    e.ProjectName = name;
                    list.Add(e);
                }
                catch { /* 单行损坏不影响其余条目 */ }
            }
        }
        catch { /* 读不到就当作没有历史 */ }
        return list.OrderByDescending(e => e.Time).Take(max).ToList();
    }

    /// <summary>读全部工程的改动历史，按时间倒序（首页「最近改动」用）。</summary>
    public static List<ChangeEntry> LoadAllHistory(int max = 100)
    {
        var all = new List<ChangeEntry>();
        foreach (var r in LoadAll())
        {
            try { all.AddRange(LoadHistory(r.Path, max)); }
            catch { /* 单个工程出错不影响其它 */ }
        }
        return all.OrderByDescending(e => e.Time).Take(max).ToList();
    }

    /// <summary>
    /// 兼容旧调用方的回退入口；新界面应使用 <see cref="RevertToDetailed"/> 展示备份/留痕状态。
    /// </summary>
    public static (int ok, List<string> errors) RevertTo(ChangeEntry entry)
    {
        var result = RevertToDetailed(entry);
        return (result.Reverted, result.Errors);
    }

    /// <summary>
    /// 回退到某次改动之前。所有路径先做工程根/备份根校验；每个实际覆盖前都备份当前内容，
    /// 并把回退操作本身记为历史，避免覆盖后再无恢复途径。
    /// </summary>
    public static RevertResult RevertToDetailed(ChangeEntry entry)
    {
        var result = new RevertResult();
        if (string.IsNullOrWhiteSpace(entry.ProjectPath) || !Directory.Exists(entry.ProjectPath))
        {
            result.Errors.Add("工程目录不存在，已拒绝回退");
            return result;
        }

        string projectRoot;
        string backupRoot;
        try
        {
            projectRoot = Path.GetFullPath(entry.ProjectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            backupRoot = Path.GetFullPath(BackupDirFor(entry.ProjectPath)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex)
        {
            result.Errors.Add("无法解析工程或备份目录：" + ex.Message);
            return result;
        }

        var revertFiles = new List<ChangeFile>();
        foreach (var f in entry.Files)
        {
            var name = f.FileName;
            if (!TryPathInside(projectRoot, f.Path, out var target))
            {
                result.Errors.Add($"{name}：目标路径不在工程根目录内，已拒绝回退");
                continue;
            }
            if (!IsSafeBackupDirName(f.BackupDir))
            {
                result.Errors.Add($"{name}：历史备份目录不合法，已拒绝回退");
                continue;
            }

            var backupDir = f.BackupDir!;
            var sourceCandidate = Path.Combine(backupRoot, backupDir, Path.GetFileName(target));
            if (!TryPathInside(backupRoot, sourceCandidate, out var source))
            {
                result.Errors.Add($"{name}：备份路径不在备份目录内，已拒绝回退");
                continue;
            }
            if (!File.Exists(source))
            {
                result.Errors.Add($"{name}：备份已被清理，无法回退");
                continue;
            }
            if (!File.Exists(target))
            {
                result.Errors.Add($"{name}：源码文件已不存在");
                continue;
            }

            // 覆盖前先为“当前版本”创建独立备份；备份失败宁可不回退，也绝不丢用户内容。
            var currentBackup = ChangeHistory.BackupCurrentFile(entry.ProjectPath, target);
            if (string.IsNullOrEmpty(currentBackup))
            {
                result.Errors.Add($"{name}：无法备份当前内容，已拒绝覆盖");
                continue;
            }

            try
            {
                File.Copy(source, target, overwrite: true);
                result.Reverted++;
                result.BackedUp++;
                revertFiles.Add(new ChangeFile
                {
                    Path = target,
                    BackupDir = currentBackup,
                    Edits = new List<ChangeEdit>
                    {
                        new() { Note = $"回退到 {entry.Time:yyyy-MM-dd HH:mm} 之前（回退前内容已备份）" },
                    },
                });
            }
            catch (Exception ex)
            {
                result.Errors.Add($"{name}：回退失败（当前内容备份保留在 {currentBackup}）：{ex.Message}");
            }
        }

        if (revertFiles.Count > 0)
        {
            try
            {
                ChangeHistory.Record(entry.ProjectPath, new ChangeEntry
                {
                    Time = DateTime.Now,
                    Source = "revert",
                    TotalEdits = revertFiles.Count,
                    Files = revertFiles,
                    Skipped = result.Errors.ToList(),
                });
                result.HistoryRecorded = true;
            }
            catch (Exception ex)
            {
                result.Errors.Add("回退已完成，但记录回退历史失败：" + ex.Message);
            }
        }
        return result;
    }

    private static bool IsSafeBackupDirName(string? backupDir)
        => !string.IsNullOrWhiteSpace(backupDir)
        && backupDir == Path.GetFileName(backupDir)
        && backupDir.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && backupDir is not "." and not "..";

    private static bool TryPathInside(string root, string candidate, out string fullPath)
    {
        fullPath = "";
        try
        {
            fullPath = Path.GetFullPath(candidate);
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// 从旧的全局 settings.json 迁移：老版本只存了 Workdir / WebWorkdir 两个目录，
    /// 把它们变成工程库里的两条记录，老用户升级后不用重新添加一遍。
    /// 只在工程库为空时执行一次。
    /// </summary>
    public static void MigrateFrom(AppSettings settings)
    {
        try
        {
            if (Directory.GetFiles(ProjectsDir, "*.json").Length > 0) return;

            void Seed(string? dir, string kind)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                // 用不依赖 WebView2 的 EntryProbe：迁数据不该被迫拖上内嵌浏览器
                var det = EntryProbe.Detect(dir!, out var detected);
                Save(new ProjectRecord
                {
                    Path = dir!,
                    Name = System.IO.Path.GetFileName(dir!.TrimEnd('\\', '/')),
                    Kind = det ?? kind,
                    Entry = detected ?? (kind == "pyqt" ? EntryProbe.PyQtEntry : null),
                    PythonExe = kind == "pyqt" ? settings.PythonExe : null,
                    LastOpened = DateTime.Now,
                    OpenCount = 1,
                    Ui = new ProjectUiState
                    {
                        ShowInternal = settings.ShowInternal,
                        WindowLeft = settings.WindowLeft,
                        WindowTop = settings.WindowTop,
                        WindowWidth = settings.WindowWidth,
                        WindowHeight = settings.WindowHeight,
                    },
                });
            }

            Seed(settings.Workdir, "pyqt");
            Seed(settings.WebWorkdir, "web");
        }
        catch { /* 迁移失败就当作空库，用户手动添加即可 */ }
    }
}
