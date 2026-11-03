// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Host.Services;

/// <summary>
/// 界面树的纯逻辑：搜索过滤与属性表文本。不碰 WPF，可单测。
///
/// 过滤语义选择"保留命中节点的整条祖先链"而不是"只留命中节点"：
/// 只留命中节点会让树失去层级，用户看到一个 Button 孤零零挂在根上，
/// 根本不知道它在哪个卡片里——而这正是他找它时要的信息。
/// </summary>
public static class AndroidUiTree
{
    /// <summary>关键字为空时原样返回（同一个列表引用，避免无谓复制）。</summary>
    public static List<AndroidUiNode> Filter(List<AndroidUiNode> roots, string? keyword)
    {
        if (roots == null || roots.Count == 0) return roots ?? new List<AndroidUiNode>();
        string kw = (keyword ?? "").Trim();
        if (kw.Length == 0) return roots;

        var result = new List<AndroidUiNode>();
        foreach (var root in roots)
        {
            var pruned = Prune(root, kw);
            if (pruned != null) result.Add(pruned);
        }
        return result;
    }

    private static AndroidUiNode? Prune(AndroidUiNode node, string keyword)
    {
        var keptChildren = new List<AndroidUiNode>();
        foreach (var child in node.Children)
        {
            var kept = Prune(child, keyword);
            if (kept != null) keptChildren.Add(kept);
        }

        bool selfMatch = Matches(node, keyword);
        if (!selfMatch && keptChildren.Count == 0) return null;

        var copy = node.CloneShallow();
        copy.Children.AddRange(keptChildren);
        return copy;
    }

    /// <summary>匹配文字、resource-id、类名、content-desc；大小写不敏感。</summary>
    public static bool Matches(AndroidUiNode node, string keyword)
    {
        if (string.IsNullOrEmpty(keyword)) return true;
        static bool Has(string source, string kw)
            => source.Length > 0 && source.Contains(kw, StringComparison.OrdinalIgnoreCase);
        return Has(node.Text, keyword)
            || Has(node.ResourceId, keyword)
            || Has(node.ShortId, keyword)
            || Has(node.Cls, keyword)
            || Has(node.ShortClass, keyword)
            || Has(node.ContentDesc, keyword);
    }

    /// <summary>
    /// 属性表的行（键值对）。顺序固定，方便用户眼熟；
    /// 空值也保留条目并显示「（空）」，否则属性会在选中不同节点时"跳来跳去"。
    /// </summary>
    public static List<(string Key, string Value)> Properties(AndroidUiNode? node)
    {
        var rows = new List<(string, string)>();
        if (node == null) return rows;

        static string Or(string v, string fallback = "（空）") => string.IsNullOrEmpty(v) ? fallback : v;

        rows.Add(("类名", Or(node.Cls)));
        rows.Add(("resource-id", Or(node.ResourceId)));
        rows.Add(("文字", Or(node.Text)));
        rows.Add(("content-desc", Or(node.ContentDesc)));
        rows.Add(("包名", Or(node.Package)));
        rows.Add(("位置", node.BoundsRaw.Length > 0 ? node.BoundsRaw : "（空）"));
        rows.Add(("尺寸", $"{node.Width} × {node.Height}"));
        rows.Add(("中心点", $"{node.Left + node.Width / 2}, {node.Top + node.Height / 2}"));

        var flags = new List<string>();
        if (node.Clickable) flags.Add("可点");
        if (!node.Enabled) flags.Add("禁用");
        if (node.Checked) flags.Add("已勾选");
        if (node.Selected) flags.Add("已选中");
        if (node.Scrollable) flags.Add("可滚动");
        if (node.Password) flags.Add("密码框");
        rows.Add(("状态", flags.Count > 0 ? string.Join(" · ", flags) : "普通"));
        return rows;
    }

    /// <summary>把一段可读文本写进剪贴板（这里只负责拼文本，便于测试）。</summary>
    public static string Describe(AndroidUiNode? node)
    {
        if (node == null) return "";
        var lines = Properties(node).Select(p => $"{p.Key}: {p.Value}");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// 反查：点截图上的 (x, y) 落在哪个控件上。
    ///
    /// 两条顺序规则，和真实绘制保持一致：
    ///   · 顶层窗口按**逆序**找——后加入的窗口盖在前面的上面（弹窗永远压着主界面）；
    ///   · 同一棵树里**深度优先**——子控件画在父控件上面。
    /// 不含右/下边界（`x < Right`），避免相邻两个控件的边界点被同时命中。
    /// </summary>
    public static AndroidUiNode? HitTest(List<AndroidUiNode> roots, int x, int y)
    {
        if (roots == null || roots.Count == 0) return null;
        for (int i = roots.Count - 1; i >= 0; i--)
        {
            var hit = HitIn(roots[i], x, y);
            if (hit != null) return hit;
        }
        return null;
    }

    private static AndroidUiNode? HitIn(AndroidUiNode node, int x, int y)
    {
        bool inside = x >= node.Left && x < node.Right && y >= node.Top && y < node.Bottom;
        if (!inside) return null;
        for (int i = node.Children.Count - 1; i >= 0; i--)
        {
            var hit = HitIn(node.Children[i], x, y);
            if (hit != null) return hit;
        }
        return node;   // 没有子节点接住，就是它自己
    }

    /// <summary>从根到该节点的路径（按 index 链），用于在树里重新定位同一个节点。</summary>
    public static string PathOf(List<AndroidUiNode> roots, AndroidUiNode target)
    {
        for (int i = 0; i < roots.Count; i++)
        {
            var path = PathIn(roots[i], target, i.ToString());
            if (path != null) return path;
        }
        return "";
    }

    private static string? PathIn(AndroidUiNode node, AndroidUiNode target, string prefix)
    {
        if (ReferenceEquals(node, target)) return prefix;
        for (int i = 0; i < node.Children.Count; i++)
        {
            var found = PathIn(node.Children[i], target, prefix + "/" + i);
            if (found != null) return found;
        }
        return null;
    }
}
