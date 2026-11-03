// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;

namespace QScope.Host.Services;

/// <summary>一次 Android 属性改动。</summary>
public sealed class AndroidChange
{
    public string File { get; init; } = "";
    public string ElementId { get; init; } = "";
    public string Attr { get; init; } = "";
    /// <summary>改之前的值；null = 原本没有这个属性。</summary>
    public string? Old { get; init; }
    /// <summary>改之后的值；null = 删除。</summary>
    public string? New { get; init; }
    public DateTime At { get; init; } = DateTime.Now;

    public string Describe()
        => $"{Path.GetFileName(File)} · {Attr}: {Old ?? "（无）"} → {New ?? "（删除）"}";
}

/// <summary>
/// Android 改动的会话历史与撤销。
///
/// 与 PyQt 那边的 ChangeHistory 分开实现，原因有两个：
///   · PyQt 的历史挂在"工程库"上（ProjectStore），而 Android 工程不在工程库里；
///   · Android 改的是磁盘上的 XML，撤销的正确做法是**把那条属性改回去**，
///     而不是整文件回滚——同一个文件可能先后改过好几个属性，
///     整文件回滚会把后面那些一起抹掉。
///
/// 只保留本次运行的会话历史（内存）：落盘要引入新的存储格式、版本迁移和清理策略，
/// 而这些改动已经在 %TEMP% 有逐次备份兜底了，不值得再搭一套。
/// </summary>
public static class AndroidHistory
{
    private static readonly List<AndroidChange> Session = new();

    public static IReadOnlyList<AndroidChange> Changes => Session;
    public static bool CanUndo => Session.Count > 0;

    public static void Record(AndroidChange change) => Session.Add(change);

    /// <summary>撤销最近一条：把该属性改回旧值（不是整文件回滚）。</summary>
    public static (bool Ok, string Message) UndoLast()
    {
        if (Session.Count == 0) return (false, "没有可撤销的改动。");

        var last = Session[^1];
        if (!File.Exists(last.File)) return (false, "文件已不存在：" + last.File);

        var read = AndroidXmlEditor.ReadFile(last.File);
        if (!read.Ok) return (false, read.Message);

        var (ok, newText, message) = AndroidXmlEditor.Apply(read.Text, last.ElementId, last.Attr, last.Old);
        if (!ok) return (false, "撤销失败：" + message);

        if (newText == read.Text)
        {
            // 文件里已经是旧值（用户手动改回去了），从列表里移除即可
            Session.RemoveAt(Session.Count - 1);
            return (true, $"{last.Attr} 已经是 {last.Old ?? "（无）"}，已从改动列表移除。");
        }

        // 和保存时同一道闸门：只在"我们把原本合法的文件弄坏了"时拒绝
        if (!AndroidXmlEditor.SafeToWrite(read.Text, newText))
            return (false, "撤销后的 XML 不合法，已放弃写入（原文件也不合法时不会因此拒绝）");

        var write = AndroidXmlEditor.WriteFile(last.File, newText, read.HasBom);
        if (!write.Ok) return (false, write.Message);

        Session.RemoveAt(Session.Count - 1);
        return (true, $"已撤销：{last.Attr} 恢复为 {last.Old ?? "（删除该属性）"}");
    }

    /// <summary>给界面显示用：最近 N 条改动，新的在上。</summary>
    public static List<string> RecentDescriptions(int max = 5)
        => Session.AsEnumerable().Reverse().Take(max).Select(c => c.Describe()).ToList();

    /// <summary>测试用：清空会话（生产代码不该调用）。</summary>
    internal static void ResetForTests() => Session.Clear();
}
