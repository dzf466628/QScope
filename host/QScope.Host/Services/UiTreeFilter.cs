// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using System.Windows;

using QScope.Host.Models;

namespace QScope.Host.Services;

/// <summary>
/// PyQt 控件树过滤（关键字 + 「显示内部窗口」+「显示隐藏控件」+ 类别）的纯逻辑实现。
///
/// 为什么需要它：
/// · 这段判定原先嵌在 MainWindow.ApplyFilter() 的局部函数里，与 3774 行的主窗口绑在一起，
///   HostSmoke 根本调不到 —— 结果是"搜索/隐藏/内部窗口/类别"四个条件叠加的行为
///   **一条回归都没有**，改坏了只能靠人肉点。网页侧早有 WebTreeFilter 可测，两边不对称。
/// · 把"谁可见"的判定抽出来，主窗口只负责把结果接到绑定上（与 WebTreeFilter 同一套分工）。
///
/// 设计约束：
/// · 不碰 WPF 以外的状态，不做 IO —— 只写回节点的 UIVisible / IsExpanded。
/// · 类别判定**现算**（ElementProfile.Dominant），不落快照：改分类规则时过滤自动跟随。
/// · 语义与 WebTreeFilter 保持一致：自身命中才可见，祖先靠 kidVisible 保留作路径。
/// </summary>
public static class UiTreeFilter
{
    /// <summary>
    /// 对整棵树套用过滤，结果直接写回节点的 <see cref="UiNode.UIVisible"/> /
    /// <see cref="UiNode.IsExpanded"/>。
    /// </summary>
    /// <param name="roots">顶层节点（工程内所有窗口）。</param>
    /// <param name="kw">关键字（调用方已 Trim）；空串表示不按关键字过滤。</param>
    /// <param name="showInternal">是否显示 Qt 内部窗口。</param>
    /// <param name="showHidden">是否显示隐藏（Visible=false）的控件。</param>
    /// <param name="category">只显示该类别的元素；null 表示不按类别过滤。</param>
    /// <param name="changed">可见性真正变化的节点会追加进来（供调用方按需通知刷新），可为 null。</param>
    public static void Apply(IEnumerable<UiNode> roots, string kw, bool showInternal, bool showHidden,
        ElementCategory? category = null, List<UiNode>? changed = null)
    {
        foreach (var r in roots) Eval(r, kw, showInternal, showHidden, category, changed);
    }

    /// <returns>节点自身或任一子孙是否可见（父节点据此决定是否保留作路径）。</returns>
    private static bool Eval(UiNode n, string kw, bool showInternal, bool showHidden,
        ElementCategory? category, List<UiNode>? changed)
    {
        bool kidVisible = false;
        foreach (var k in n.Kids)
            if (Eval(k, kw, showInternal, showHidden, category, changed)) kidVisible = true;

        bool self = KeywordMatch(n, kw);
        // 类别过滤：只留命中类别的节点自身；它的祖先仍保留作路径（kidVisible）
        if (category != null && ElementProfile.Dominant(UiNodeFacts.Of(n)) != category)
            self = false;
        // 默认不显示隐藏控件，除非它有可见子节点需要展开
        if (!showHidden && !n.Visible) self = false;

        bool visible = self || kidVisible;
        // 内部件（Qt 自建的顶层窗口与子控件）默认整支收起，即使它自己有可见子孙。
        // 以前只判顶层窗口（`IsWindow && Internal`），于是表格/列表里的
        // qt_scrollarea_hcontainer、qt_scrollarea_viewport 一直挂在树上——
        // 一个普通表格能多出三个纯噪声节点，真表头反而被埋掉。
        if (n.Internal == true && !showInternal) visible = false;

        var newVis = visible ? Visibility.Visible : Visibility.Collapsed;
        if (n.UIVisible != newVis)
        {
            n.UIVisible = newVis;
            changed?.Add(n);
        }
        // 命中项藏在祖先里时必须展开路径，否则用户只看到一个折叠的根。
        // 关键字一直这么做；类别过滤筛掉的分支更多，不展开更不可用（与 WebTreeFilter 同一规则）。
        if (kidVisible && (kw.Length > 0 || category != null)) n.IsExpanded = true;
        return visible;
    }

    /// <summary>关键字命中：类名 / objectName / 文本名 / 窗口标题 / 源码路径，任一包含即命中。</summary>
    private static bool KeywordMatch(UiNode n, string kw)
    {
        if (kw.Length == 0) return true;
        return n.Cls.Contains(kw, System.StringComparison.OrdinalIgnoreCase)
            || n.ObjectName.Contains(kw, System.StringComparison.OrdinalIgnoreCase)
            || n.Name.Contains(kw, System.StringComparison.OrdinalIgnoreCase)
            || (n.WindowTitle?.Contains(kw, System.StringComparison.OrdinalIgnoreCase) ?? false)
            || (n.SrcFile?.Contains(kw, System.StringComparison.OrdinalIgnoreCase) ?? false);
    }
}
