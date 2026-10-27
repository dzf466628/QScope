// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>
/// 落盘前后的三步走：**备份 → 写入 → 记历史**。
///
/// 为什么要有这个包装：PyQt 模式的这三步在探针（Python）里做，网页模式在宿主（C#）里做。
/// 两边规则必须一致，否则同一个功能在两种工程上表现不同（比如网页模式没有备份、
/// 历史里查不到、回退按钮点了没反应）。把顺序固定在一个函数里，避免调用方漏掉某一步。
///
/// 顺序很关键：
///   · 备份必须在写之前 —— 否则备份到的是改过的内容
///   · 历史必须在写成功之后 —— 失败还记一条，回退时就指向不存在的改动
/// </summary>
public static class ChangeHistory
{
    /// <summary>
    /// 备份 + 写入 + 记历史。
    /// </summary>
    /// <param name="projectPath">工程根目录（决定备份与历史落在哪个工程的数据目录）</param>
    /// <param name="source">来源标记（web-patch / single / patch-all）</param>
    /// <param name="files">本次要写的文件与它们的行级改动（写进历史，供「看差异」用）</param>
    /// <param name="write">真正的写盘动作</param>
    /// <param name="skipped">当时没能回写的项（一并记进历史，便于事后追溯）</param>
    public static (bool ok, string message) ApplyWithHistory(
        string projectPath,
        string source,
        IReadOnlyList<(string File, List<ChangeEdit> Edits)> files,
        Func<(bool ok, string message)> write,
        IReadOnlyList<string>? skipped = null)
    {
        // 1) 备份（任何写动作之前）
        var backups = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var backupRoot = ProjectStore.BackupDirFor(projectPath);
        foreach (var f in files) backups[f.File] = BackupOne(backupRoot, f.File);

        // 2) 写
        var (ok, msg) = write();
        if (!ok) return (ok, msg);   // 失败不记历史；备份留着无害（也可当"未遂"的留痕）

        // 3) 记历史
        try
        {
            var entry = new ChangeEntry
            {
                Time = DateTime.Now,
                Source = source,
                TotalEdits = files.Sum(f => f.Edits.Count),
                Skipped = skipped?.ToList() ?? new List<string>(),
                Files = files.Select(f => new ChangeFile
                {
                    Path = f.File,
                    Edits = f.Edits,
                    BackupDir = backups.TryGetValue(f.File, out var b) ? b : null,
                }).ToList(),
            };
            Record(projectPath, entry);
            int backedUp = backups.Values.Count(b => !string.IsNullOrEmpty(b));
            msg += backedUp == files.Count
                ? "；原文件已备份，并记入改动历史"
                : backedUp == 0
                    ? "；已记入改动历史，但没有可用的原文件备份，无法从此历史回退"
                    : $"；已备份 {backedUp}/{files.Count} 个原文件，并记入改动历史（其余文件无法从此历史回退）";
        }
        catch (Exception ex)
        {
            // 记历史失败不该让用户以为"保存失败"——源码已经写进去了
            msg += $"；注意：改动历史写入失败（{ex.Message}）";
        }
        return (ok, msg);
    }

    /// <summary>备份单个文件，返回备份目录名（相对工程的 backup 根）；失败返回 null。</summary>
    private static string? BackupOne(string backupRoot, string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var name = Path.GetFileName(file);
            // 同一毫秒、同名文件的并发保存也不能共用目录，否则会相互覆盖。
            var dir = Path.Combine(backupRoot, $"{stamp}-{Guid.NewGuid():N}-{name}");
            Directory.CreateDirectory(dir);
            File.Copy(file, Path.Combine(dir, name), overwrite: false);
            File.WriteAllText(Path.Combine(dir, "manifest.txt"),
                $"备份文件\t{name}\n原路径\t{file}\n", System.Text.Encoding.UTF8);
            return Path.GetFileName(dir);
        }
        catch { return null; }
    }

    /// <summary>供历史回退在覆盖前备份当前内容；失败时调用方必须拒绝覆盖。</summary>
    internal static string? BackupCurrentFile(string projectPath, string file)
        => BackupOne(ProjectStore.BackupDirFor(projectPath), file);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        // 与探针写的键名（小写）保持一致，读的时候才不用大小写各自的模型
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    /// <summary>
    /// 历史文件必须用「无 BOM」UTF-8 写入。
    /// 探针侧用 <c>open(..., encoding="utf-8")</c> 读取 history.jsonl，
    /// 而 Python 的 str.strip() 不会去掉 U+FEFF，带 BOM 时首行会解析失败被跳过，
    /// 于是那条历史引用的备份会被当成「没人引用」清掉，回退按钮失效。
    /// Encoding.UTF8 是会写 BOM 的（preamble 非空），这里必须显式关掉。
    /// </summary>
    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>写入额外的历史操作（例如回退）；调用方已完成实际文件操作。</summary>
    internal static void Record(string projectPath, ChangeEntry entry)
    {
        AppendAndTrim(projectPath, entry);
        PruneBackups(projectPath);
    }

    private static void AppendAndTrim(string projectPath, ChangeEntry entry)
    {
        var file = ProjectStore.HistoryFileFor(projectPath);
        File.AppendAllText(file, JsonSerializer.Serialize(entry, JsonOpts) + "\n", Utf8NoBom);

        // 只保留最近 N 条
        var lines = File.ReadAllLines(file).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count <= ProjectStore.HistoryKeep) return;
        // 裁剪必须原子替换：直接覆写时若进程中断，history.jsonl 会只剩半截，
        // 之后清理备份会把这些「消失的历史」引用的备份当无人引用删掉。
        var kept = lines.Skip(lines.Count - ProjectStore.HistoryKeep).ToList();
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllLines(temp, kept, Utf8NoBom);
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>
    /// 清理备份：**先读历史，再删**。历史条目引用着的备份一律保留，
    /// 否则「回退到这次之前」会指向一个已经被删掉的目录。
    /// </summary>
    private static void PruneBackups(string projectPath)
    {
        try
        {
            var root = ProjectStore.BackupDirFor(projectPath);
            if (!Directory.Exists(root)) return;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in ProjectStore.LoadHistory(projectPath, ProjectStore.HistoryKeep))
                foreach (var f in e.Files)
                    if (!string.IsNullOrEmpty(f.BackupDir))
                        referenced.Add(Path.GetFileName(f.BackupDir));

            var dirs = Directory.GetDirectories(root)
                                .Where(d => !referenced.Contains(Path.GetFileName(d)))
                                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                                .ToList();
            foreach (var d in dirs.Skip(ProjectStore.HistoryKeep))
            {
                try { Directory.Delete(d, true); } catch { /* 旧备份删不掉只是占点磁盘，不影响回退 */ }
            }
        }
        catch { /* 清理失败不影响使用 */ }
    }
}
