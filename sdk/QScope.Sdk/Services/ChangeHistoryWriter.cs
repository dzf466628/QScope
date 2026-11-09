// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.Json;

namespace QScope.Sdk;

/// <summary>
/// 功能包侧写「改动历史」的唯一入口（WPF / WinForms 用）。
///
/// 为什么放在 SDK：宿主的 <c>ChangeHistory.ApplyWithHistory</c> 是网页模式用的，
/// 它依赖宿主类型；进程内探针的功能包不能引用宿主。这里按**同一份文件格式和目录布局**
/// 实现一遍（history.jsonl + backup\&lt;时间戳&gt;-&lt;guid&gt;-&lt;文件名&gt;\），
/// 宿主的历史面板与「一键回退」无需改动就能读到这些条目。
///
/// 顺序不可调换：先 <see cref="Backup"/>，写成功后再 <see cref="Record"/>。
/// 失败还记一条历史，回退时会指向不存在的改动。
/// </summary>
public static class ChangeHistoryWriter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        // 与宿主 / 探针一致：小写开头的 camelCase 键
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    /// <summary>历史文件必须无 BOM：探针侧用 utf-8 读，BOM 会让首行解析失败。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>备份单个文件，返回备份目录名（相对 dataDir\backup）；失败返回 null。</summary>
    public static string? Backup(string? dataDir, string file)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) return null;
        try
        {
            if (!File.Exists(file)) return null;
            string root = Path.Combine(dataDir, "backup");
            Directory.CreateDirectory(root);

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            string name = Path.GetFileName(file);
            // 同一毫秒、同名文件的两次保存也不能共用目录
            string dirName = $"{stamp}-{Guid.NewGuid():N}-{name}";
            string dir = Path.Combine(root, dirName);
            Directory.CreateDirectory(dir);
            File.Copy(file, Path.Combine(dir, name), overwrite: false);
            File.WriteAllText(Path.Combine(dir, "manifest.txt"),
                $"备份文件\t{name}\n原路径\t{file}\n", Utf8NoBom);
            return dirName;
        }
        catch { return null; }
    }

    /// <summary>追加一条历史（写成功之后调用）。任何异常都吞掉：源码已经落盘，不能报「保存失败」。</summary>
    public static void Record(string? dataDir, string source,
        IReadOnlyList<ChangeFile> files, IReadOnlyList<string>? skipped = null)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || files.Count == 0) return;
        try
        {
            var entry = new ChangeEntry
            {
                Time = DateTime.Now,
                Source = source,
                TotalEdits = files.Sum(f => f.Edits.Count),
                Files = files.ToList(),
                Skipped = skipped?.ToList() ?? new List<string>(),
            };

            string history = Path.Combine(dataDir, "history.jsonl");
            File.AppendAllText(history, JsonSerializer.Serialize(entry, JsonOpts) + "\n", Utf8NoBom);
            Trim(history);
            PruneBackups(dataDir, history);
        }
        catch { /* 记历史失败不影响保存结果 */ }
    }

    private static void Trim(string history)
    {
        var lines = File.ReadAllLines(history).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count <= HistoryPolicy.Keep) return;

        var kept = lines.Skip(lines.Count - HistoryPolicy.Keep).ToList();
        string temp = history + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllLines(temp, kept, Utf8NoBom);
        File.Move(temp, history, overwrite: true);
    }

    /// <summary>删除没有任何历史引用的旧备份；被引用的必须留着给回退用。</summary>
    private static void PruneBackups(string dataDir, string history)
    {
        try
        {
            string root = Path.Combine(dataDir, "backup");
            if (!Directory.Exists(root)) return;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadLines(history))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var e = JsonSerializer.Deserialize<ChangeEntry>(line,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    foreach (var f in e?.Files ?? new List<ChangeFile>())
                        if (!string.IsNullOrEmpty(f.BackupDir))
                            referenced.Add(Path.GetFileName(f.BackupDir));
                }
                catch { /* 单行坏了不影响其它行 */ }
            }

            var stale = Directory.GetDirectories(root)
                .Where(d => !referenced.Contains(Path.GetFileName(d)))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Skip(HistoryPolicy.Keep)
                .ToList();
            foreach (string d in stale)
            {
                try { Directory.Delete(d, true); } catch { /* 旧备份删不掉只是占磁盘 */ }
            }
        }
        catch { /* 清理失败不影响使用 */ }
    }
}
