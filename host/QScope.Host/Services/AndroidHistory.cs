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
    /// <summary>
    /// 撤销最近一条：把该属性改回旧值（不是整文件回滚）。
    ///
    /// 如果文件在保存之后又被外部改过（当前值不再是上次保存的值），
    /// 直接恢复会**悄悄覆盖别人的修改**——第一次调用只提示并要求再点一次确认
    /// （NeedsConfirm=true），confirm=true 才真正执行。
    /// </summary>
    public static (bool Ok, string Message, bool NeedsConfirm) UndoLast(bool confirm = false)
    {
        if (Session.Count == 0) return (false, "没有可撤销的改动。", false);

        var last = Session[^1];
        if (!File.Exists(last.File)) return (false, "文件已不存在：" + last.File, false);

        var read = AndroidXmlEditor.ReadFile(last.File);
        if (!read.Ok) return (false, read.Message, false);

        string? current = AndroidXmlEditor.ReadAttribute(read.Text, last.ElementId, last.Attr);
        // current == last.Old 说明文件已经回到旧值（用户手动改回去了）：
        // 这时不该再问"要不要覆盖"——那是个空操作，白让用户多点一次。
        // 交给下面"已经是旧值"的分支把列表项清掉即可。
        if (!confirm && current != last.New && current != last.Old)
        {
            return (false,
                $"注意：{Path.GetFileName(last.File)} 里的 {last.Attr} 现在是「{current ?? "（无）"}」，"
                + $"不是你上次保存的「{last.New ?? "（无）"}」——文件可能被外部改过，"
                + "直接撤销会覆盖那些修改。确认要覆盖的话，再点一次「撤销上一次」。",
                true);
        }

        var (ok, newText, message) = AndroidXmlEditor.Apply(read.Text, last.ElementId, last.Attr, last.Old);
        if (!ok) return (false, "撤销失败：" + message, false);

        if (newText == read.Text)
        {
            // 文件里已经是旧值（用户手动改回去了），从列表里移除即可
            Session.RemoveAt(Session.Count - 1);
            return (true, $"{last.Attr} 已经是 {last.Old ?? "（无）"}，已从改动列表移除。", false);
        }

        // 和保存时同一道闸门：只在"我们把原本合法的文件弄坏了"时拒绝
        if (!AndroidXmlEditor.SafeToWrite(read.Text, newText))
            return (false, "撤销后的 XML 不合法，已放弃写入（原文件也不合法时不会因此拒绝）", false);

        var write = AndroidXmlEditor.WriteFile(last.File, newText, read.HasBom);
        if (!write.Ok) return (false, write.Message, false);

        Session.RemoveAt(Session.Count - 1);
        // 消息里带上文件名：历史可能记录了别的文件，光说属性名用户对不上是哪一次
        return (true, $"已撤销（{Path.GetFileName(last.File)}）：{last.Attr} 恢复为 {last.Old ?? "（删除该属性）"}",
                false);
    }

    /// <summary>给界面显示用：最近 N 条改动，新的在上。</summary>
    public static List<string> RecentDescriptions(int max = 5)
        => Session.AsEnumerable().Reverse().Take(max).Select(c => c.Describe()).ToList();

    /// <summary>测试用：清空会话（生产代码不该调用）。</summary>
    internal static void ResetForTests() => Session.Clear();
}
