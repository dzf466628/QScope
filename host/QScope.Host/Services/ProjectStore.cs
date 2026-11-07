// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QScope.Host.Services;

// 工程记录与它自己的界面状态（ProjectRecord / ProjectUiState / ProjectStats）
// 已随 OPT-060 P2 迁到 QScope.Sdk：功能包打开工程时要读同一份数据，
// 但落盘仍由宿主负责（ProjectStore）。这里保留数据层，不再重复定义模型。

// 历史记录的数据模型（ChangeEdit / ChangeFile / ChangeEntry）已迁到 QScope.Sdk：
// 网页功能包写回时也要用同一套结构，落盘仍由宿主负责。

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
    /// 单一来源：宿主 ChangeHistory、网页写回与探针 runtime 都按它来，
    /// 两边保留策略不一致会导致「历史里有条目、备份已被清」。
    /// </summary>
    public const int HistoryKeep = HistoryPolicy.Keep;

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
    /// <summary>保留旧签名；实现统一在 SDK 的 <see cref="ProjectPath.Normalize"/>。</summary>
    public static string Normalize(string path) => ProjectPath.Normalize(path);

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
        => LoadAllFrom(ProjectsDir);

    /// <summary>
    /// 从目录加载并列出全部工程记录。
    ///
    /// 同一路径可能存在多份记录（旧版哈希算法没做大小写归一，同一个工程留下了两个
    /// 不同文件名的 json——用户看到的就是"两张一样的卡、删了一张还有一张"）。
    /// 加载时按 <see cref="Normalize"/> 去重：只保留 LastOpened 最新的一份，
    /// 其余重复的 json/缩略图直接删掉，列表从此只有一张卡。
    /// </summary>
    internal static List<ProjectRecord> LoadAllFrom(string dir)
    {
        var records = new List<(string File, ProjectRecord R)>();
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(f));
                    if (r != null && !string.IsNullOrWhiteSpace(r.Path)) records.Add((f, r));
                }
                catch { /* 单条损坏不影响其它工程 */ }
            }
        }
        catch { /* 目录不可读：当作空库 */ }

        var keep = new Dictionary<string, ProjectRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, r) in records.OrderByDescending(x => x.R.LastOpened))
        {
            var key = Normalize(r.Path);
            if (keep.ContainsKey(key))
            {
                // 重复记录：删掉旧 json 和同名的旧缩略图
                TryDelete(file);
                TryDelete(System.IO.Path.ChangeExtension(file, ".png"));
                continue;
            }
            keep[key] = r;
        }

        return keep.Values
            .OrderByDescending(r => r.Pinned)
            .ThenByDescending(r => r.LastOpened)
            .ToList();
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { }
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
        => DeleteFrom(ProjectsDir, projectPath);

    /// <summary>删除某个工程的记录（同一路径因旧版哈希残留的多份 json 一并删）；目录可注入，测试用。</summary>
    internal static void DeleteFrom(string dir, string projectPath)
    {
        // 同一路径可能因旧版哈希算法残留多份 json（重复卡片），按规范化路径全删
        var key = Normalize(projectPath);
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(f));
                    if (r == null || Normalize(r.Path) != key) continue;
                    File.Delete(f);
                    var png = System.IO.Path.ChangeExtension(f, ".png");
                    if (File.Exists(png)) File.Delete(png);
                }
                catch { /* 单条失败不影响其它 */ }
            }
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
                // 走功能包注册表分型：新增架构包时这里自动认识，不需要改迁移逻辑
                var det = ArchitectureRegistry.Detect(dir!);
                Save(new ProjectRecord
                {
                    Path = dir!,
                    Name = System.IO.Path.GetFileName(dir!.TrimEnd('\\', '/')),
                    Kind = det?.Kind ?? kind,
                    Entry = det?.Entry ?? (kind == "pyqt" ? EntryProbe.PyQtEntry : null),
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
