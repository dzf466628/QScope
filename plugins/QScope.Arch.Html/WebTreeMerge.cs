// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;

namespace QScope.Arch.Html;

/// <summary>
/// DOM 树增量合并渲染器：按稳定键（CSS 路径）匹配，数据未变的节点保留
/// TreeViewItem 容器，避免每次刷新全量重建导致闪烁与滚动跳动。
/// 思路移植自 PyQt 模式的 MergeNodes，为网页节点独立实现。
/// </summary>
public static class WebTreeMerge
{
    /// <summary>
    /// 把新快照的顶层节点（body 的直接子元素）合并进现有集合。
    /// parent 由递归传入：新增的**嵌套**节点必须挂到真实父节点上，否则 Parent 恒为 null，
    /// 之后「展开祖先 → 定位/滚动到该节点」的链路会断掉。
    /// </summary>
    public static void Merge(ObservableCollection<WebNode> existing, List<WebNode> incoming,
        WebNode? parent = null)
    {
        var oldMap = new Dictionary<string, WebNode>();
        foreach (var n in existing) oldMap[n.Path] = n;

        var kept = new HashSet<string>();
        int target = 0;

        foreach (var newNode in incoming)
        {
            if (oldMap.TryGetValue(newNode.Path, out var oldNode) && !kept.Contains(newNode.Path))
            {
                kept.Add(newNode.Path);
                if (NodeChanged(newNode, oldNode))
                {
                    CopyData(newNode, oldNode);
                    oldNode.PropsDirty = true;
                    oldNode.RaiseChanged();
                }
                // 递归合并子级
                Merge(oldNode.Kids, SafeChildren(newNode), oldNode);
                // 位置调整（Move 不重建容器）
                int cur = existing.IndexOf(oldNode);
                if (cur >= 0 && cur != target) existing.Move(cur, target);
            }
            else
            {
                // 全新节点：Link 后插入（必须同样登记进 kept，
                // 否则会被下方的孤儿清理循环误删——曾导致树面板全空）
                Link(newNode, parent);
                // 新加入的顶层节点默认展开，用户才不用每次手动点开；
                // 已存在的节点一律不碰 IsExpanded——手动折叠过的一被刷新就又弹开，
                // 是「折叠了个寂寞」的直接原因。
                if (parent == null) newNode.IsExpanded = true;
                existing.Insert(target, newNode);
                oldMap[newNode.Path] = newNode;
                kept.Add(newNode.Path);
            }
            target++;
        }

        // 删除新树中已不存在的旧节点
        for (int i = existing.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(existing[i].Path))
                existing.RemoveAt(i);
        }
    }

    /// <summary>反序列化出 "k": null 时 Children 可能为 null，避免遍历时空引用。</summary>
    private static List<WebNode> SafeChildren(WebNode node)
        => node.Children ?? new List<WebNode>();

    private static void Link(WebNode node, WebNode? parent)
    {
        node.Parent = parent;
        node.Kids = new ObservableCollection<WebNode>();
        foreach (var c in SafeChildren(node))
        {
            Link(c, node);
            node.Kids.Add(c);
        }
    }

    private static bool NodeChanged(WebNode a, WebNode b)
    {
        return a.Tag != b.Tag || a.IdAttr != b.IdAttr || a.ClassAttr != b.ClassAttr
            || !a.IdentityPath.SequenceEqual(b.IdentityPath)
            || a.Text != b.Text || a.Visible != b.Visible
            || a.DescendantText != b.DescendantText
            || !StateEquals(a.State, b.State)
            || !a.Rect.SequenceEqual(b.Rect)
            || !StyleEquals(a.Style, b.Style)
            || a.Children.Count != b.Children.Count;
    }

    /// <summary>
    /// 表单/媒体状态是否变化。这一条不能省：用户点了复选框、禁用了按钮、
    /// 换掉了图片，重抓时全靠它触发节点刷新——漏了的话树上的「选中 / 禁用 / 破图」
    /// 标记会一直僵在旧值上，比不显示更容易误导。
    /// </summary>
    private static bool StateEquals(WebStateInfo x, WebStateInfo y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        return x.Disabled == y.Disabled && x.ReadOnly == y.ReadOnly
            && x.Checked == y.Checked && x.Value == y.Value && x.Selected == y.Selected
            && x.Src == y.Src && x.Broken == y.Broken && x.Open == y.Open;
    }

    private static bool StyleEquals(WebStyleInfo x, WebStyleInfo y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        return x.Color == y.Color && x.Background == y.Background
            && Math.Abs(x.FontSize - y.FontSize) < 0.01
            && x.FontFamily == y.FontFamily && x.Bold == y.Bold && x.Italic == y.Italic
            && x.TextAlign == y.TextAlign
            && Math.Abs(x.MarginTop - y.MarginTop) < 0.01
            && Math.Abs(x.MarginRight - y.MarginRight) < 0.01
            && Math.Abs(x.MarginBottom - y.MarginBottom) < 0.01
            && Math.Abs(x.MarginLeft - y.MarginLeft) < 0.01
            && Math.Abs(x.PaddingTop - y.PaddingTop) < 0.01
            && Math.Abs(x.PaddingRight - y.PaddingRight) < 0.01
            && Math.Abs(x.PaddingBottom - y.PaddingBottom) < 0.01
            && Math.Abs(x.PaddingLeft - y.PaddingLeft) < 0.01;
    }

    /// <summary>把新快照数据复制到现有节点（不动 Kids/Parent/IsExpanded/PropsDirty）。</summary>
    private static void CopyData(WebNode src, WebNode dst)
    {
        dst.Tag = src.Tag;
        dst.IdAttr = src.IdAttr;
        dst.ClassAttr = src.ClassAttr;
        dst.IdentityPath = src.IdentityPath;
        dst.Text = src.Text;
        dst.DescendantText = src.DescendantText;
        dst.State = src.State;
        dst.Rect = src.Rect;
        dst.Visible = src.Visible;
        dst.Style = src.Style;
        dst.Children = src.Children;
    }

    /// <summary>按 CSS 路径查找节点。</summary>
    public static WebNode? FindById(IEnumerable<WebNode> roots, string path)
    {
        foreach (var r in roots)
        {
            if (r.Path == path) return r;
            var hit = FindById(r.Kids, path);
            if (hit != null) return hit;
        }
        return null;
    }
}
