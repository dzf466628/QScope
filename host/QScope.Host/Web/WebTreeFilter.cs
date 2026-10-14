using System.Collections.Generic;
using System.Windows;

namespace QScope.Host.Web;

/// <summary>
/// DOM 树过滤（关键字 + 隐藏元素开关）的纯逻辑实现。
///
/// 从 WebModeController.ApplyFilter 抽出，一是让 WebSmoke 能直接对真实源码
/// 做回归（网页模式的「隐藏」勾选框曾整段失效：主窗口只接了 PyQt 的过滤，
/// 在网页模式勾了没反应，隐藏的 Modal/Overlay 成片糊在树上）；
/// 二是把「谁可见」的判定和「通知 WPF 刷新」的副作用分开。
/// </summary>
internal static class WebTreeFilter
{
    /// <summary>
    /// 对整棵树套用过滤，结果直接写回节点的 <see cref="WebNode.UIVisible"/> /
    /// <see cref="WebNode.IsExpanded"/>；可见性发生变化的节点追加进
    /// <paramref name="changed"/>（由调用方统一 RaiseChanged 通知绑定刷新）。
    /// </summary>
    /// <param name="kw">关键字（调用方已 Trim）；空串表示不过滤关键字。</param>
    /// <param name="showHidden">是否显示隐藏元素（Visible=false：display:none / 0×0 等）。</param>
    public static void Apply(IEnumerable<WebNode> roots, string kw, bool showHidden,
        List<WebNode> changed)
    {
        foreach (var r in roots) Eval(r, kw, showHidden, changed);
    }

    /// <returns>节点自身或任一子孙是否可见（供父节点决定是否保留作路径）。</returns>
    private static bool Eval(WebNode n, string kw, bool showHidden, List<WebNode> changed)
    {
        bool kidVisible = false;
        foreach (var k in n.Kids)
            if (Eval(k, kw, showHidden, changed)) kidVisible = true;

        bool keywordHit = kw.Length == 0
            || n.Tag.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || n.IdAttr.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || n.ClassAttr.Contains(kw, StringComparison.OrdinalIgnoreCase)
            || n.Text.Contains(kw, StringComparison.OrdinalIgnoreCase);

        // 隐藏元素默认不显示；但它的子孙若可见，父节点仍要留着当路径。
        bool self = keywordHit && (showHidden || n.Visible);
        bool visible = self || kidVisible;

        var newVis = visible ? Visibility.Visible : Visibility.Collapsed;
        if (n.UIVisible != newVis)
        {
            n.UIVisible = newVis;
            changed.Add(n);
        }
        if (kidVisible && kw.Length > 0) n.IsExpanded = true;
        return visible;
    }
}
