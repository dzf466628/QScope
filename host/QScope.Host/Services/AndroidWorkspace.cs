// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using QScope.Host.Models;

namespace QScope.Host.Services;

/// <summary>
/// 安卓工作区：把真机界面树接进主窗口。
///
/// 这里刻意**不**自己显示树、也不自己显示属性表——树和属性面板用主窗口那一套
/// （和 PyQt / 网页完全同一个控件）。本类只负责：
///   · 抓一次 uiautomator dump 并把结果转成 <see cref="UiNode"/>（安卓节点用
///     IsAndroidNode 标记，属性面板据此走只读展示 + XML 回写入口）
///   · 截图（给主窗口的预览区）
///   · 命中测试（点截图反查控件）
///   · 点击 / 长按（走真实触摸分发）
///
/// 为什么复用 UiNode 而不是另建模型：另建一套就得再写一个树模板、一个属性面板、
/// 一套选中联动，三份东西迟早会漂。字段对应关系写在 Convert 里。
/// </summary>
public sealed class AndroidWorkspace
{
    /// <summary>当前连着的 adb 路径。</summary>
    public string? Adb { get; private set; }
    /// <summary>当前设备（USB 序列号或 `IP:端口`）。</summary>
    public string? Serial { get; private set; }
    /// <summary>工程根目录（把 resource-id 映射回 res/layout 用）。</summary>
    public string? ProjectRoot { get; private set; }
    public AndroidLayoutIndex? LayoutIndex { get; private set; }

    public ObservableCollection<UiNode> RootList { get; } = new();
    public int NodeCount { get; private set; }

    /// <summary>设备在线且已抓过至少一次树。</summary>
    public bool IsConnected => !string.IsNullOrEmpty(Adb) && !string.IsNullOrEmpty(Serial);

    public void Attach(string adb, string serial)
    {
        Adb = adb;
        Serial = serial;
    }

    public void Detach()
    {
        Adb = null;
        Serial = null;
        RootList.Clear();
        NodeCount = 0;
    }

    public void SetProject(string? root)
    {
        ProjectRoot = root;
        LayoutIndex = null;
    }

    /// <summary>建布局索引（把 resource-id 映射回 XML）。失败时给出可执行的原因。</summary>
    public bool BuildIndex(out string message)
    {
        if (string.IsNullOrWhiteSpace(ProjectRoot))
        {
            message = "先选工程的 res 目录所在根（含 settings.gradle 的那一层）。";
            return false;
        }
        LayoutIndex = AndroidLayoutIndex.Build(ProjectRoot, out message);
        return LayoutIndex != null;
    }

    /// <summary>
    /// 抓一次界面树并整体替换 RootList。
    /// 返回转换后的节点数；失败时 message 是可以直接显示给用户的一句话。
    /// </summary>
    public (bool Ok, string Message) Load()
    {
        if (!IsConnected) return (false, "还没有连接设备。");

        var (xml, dumpMessage) = AndroidUiDump.Dump(Adb!, Serial);
        if (xml == null) return (false, dumpMessage);

        var roots = AndroidUiDump.Parse(xml);
        int count = AndroidUiDump.CountNodes(roots);
        if (count == 0)
            return (false, "抓到了 XML 但解析出 0 个节点：屏幕可能是空的，或这台设备的 ROM 限制了 uiautomator。");

        RootList.Clear();
        for (int i = 0; i < roots.Count; i++)
            RootList.Add(Convert(roots[i], i.ToString()));
        NodeCount = count;
        return (true, $"抓取成功：{roots.Count} 个顶层 / {count} 个节点。");
    }

    /// <summary>
    /// 安卓节点 → 通用节点的字段对应。
    /// Id 用「0/1/2」这种路径序号：刷新后同一控件通常还在原位，靠它恢复选中。
    /// （不拿 TextView 的哈希之类做身份——uiautomator 不提供稳定 id。）
    /// </summary>
    private static UiNode Convert(AndroidUiNode src, string id)
    {
        var node = new UiNode
        {
            Id = id,
            IsAndroidNode = true,
            AndroidSource = src,
            Cls = src.ShortClass,
            ObjectName = src.ShortId,
            Name = src.Text,
            X = src.Left,
            Y = src.Top,
            W = src.Width,
            H = src.Height,
            ScreenX = src.Left,
            ScreenY = src.Top,
            Visible = true,
            Enabled = src.Enabled,
            Checked = src.Checked ? true : null,
            ChildCount = src.Children.Count,
            TextEditable = true,
        };
        for (int i = 0; i < src.Children.Count; i++)
            node.Kids.Add(Convert(src.Children[i], id + "/" + i));
        return node;
    }

    public byte[]? Screenshot() => IsConnected ? AndroidUiDump.Screenshot(Adb!, Serial) : null;

    /// <summary>按 id 路径找回节点（刷新后恢复选中用）。</summary>
    public UiNode? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var stack = new Stack<UiNode>(RootList);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur.Id == id) return cur;
            foreach (var k in cur.Kids) stack.Push(k);
        }
        return null;
    }

    /// <summary>
    /// 点截图反查控件：坐标是**设备像素**（截图原始尺寸），与 bounds 同一坐标系。
    /// 顺序与真实绘制一致：顶层窗口逆序（后画的盖前面的），同层深度优先（子控件盖父控件）。
    /// </summary>
    public UiNode? HitTest(int x, int y)
    {
        for (int i = RootList.Count - 1; i >= 0; i--)
        {
            var hit = HitIn(RootList[i], x, y);
            if (hit != null) return hit;
        }
        return null;
    }

    private static UiNode? HitIn(UiNode node, int x, int y)
    {
        if (x < node.X || x >= node.X + node.W || y < node.Y || y >= node.Y + node.H) return null;
        for (int i = node.Kids.Count - 1; i >= 0; i--)
        {
            var hit = HitIn(node.Kids[i], x, y);
            if (hit != null) return hit;
        }
        return node;
    }

    public (bool Ok, string Message) Tap(UiNode node)
    {
        if (!IsConnected) return (false, "还没有连接设备。");
        int cx = node.X + node.W / 2;
        int cy = node.Y + node.H / 2;
        return AndroidUiDump.Tap(Adb!, Serial, cx, cy);
    }

    public (bool Ok, string Message) LongPress(UiNode node)
    {
        if (!IsConnected) return (false, "还没有连接设备。");
        int cx = node.X + node.W / 2;
        int cy = node.Y + node.H / 2;
        return AndroidUiDump.LongPress(Adb!, Serial, cx, cy);
    }
}
