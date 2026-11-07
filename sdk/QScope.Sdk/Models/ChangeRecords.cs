// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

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
