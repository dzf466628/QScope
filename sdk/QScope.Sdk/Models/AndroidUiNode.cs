// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// uiautomator 抓到的一个节点。
///
/// 放在 SDK 而不是安卓服务里：宿主共用的 <see cref="UiNode"/> 需要挂一份原始节点
/// （见 <c>UiNode.AndroidSource</c>），否则同一条树就得为安卓再建一套模型。
/// 解析（XML → 节点）仍留在宿主 / 安卓功能包里，这里只有数据。
/// </summary>
public sealed class AndroidUiNode
{
    public string Cls { get; init; } = "";
    public string Text { get; init; } = "";
    public string ResourceId { get; init; } = "";
    public string ContentDesc { get; init; } = "";
    public string Package { get; init; } = "";

    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }
    public string BoundsRaw { get; init; } = "";

    public bool Clickable { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Checked { get; init; }
    public bool Scrollable { get; init; }
    public bool Selected { get; init; }
    public bool Password { get; init; }

    public List<AndroidUiNode> Children { get; } = new();

    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);

    /// <summary>类名去掉 `android.widget.` 前缀，列表里只留最后一段。</summary>
    public string ShortClass
    {
        get
        {
            if (string.IsNullOrEmpty(Cls)) return "?";
            int dot = Cls.LastIndexOf('.');
            return dot >= 0 && dot < Cls.Length - 1 ? Cls[(dot + 1)..] : Cls;
        }
    }

    /// <summary>resource-id 去掉 `包名:id/` 前缀。</summary>
    public string ShortId
    {
        get
        {
            if (string.IsNullOrEmpty(ResourceId)) return "";
            int slash = ResourceId.IndexOf("/id/", StringComparison.Ordinal);
            if (slash >= 0) return ResourceId[(slash + 4)..];
            int colon = ResourceId.LastIndexOf('/');
            return colon >= 0 && colon < ResourceId.Length - 1 ? ResourceId[(colon + 1)..] : ResourceId;
        }
    }

    /// <summary>树里显示的一行：类名 + 关键标识，尽量一眼认出是谁。</summary>
    public string Label
    {
        get
        {
            var parts = new List<string> { ShortClass };
            if (ShortId.Length > 0) parts.Add("#" + ShortId);
            if (!string.IsNullOrEmpty(Text))
                parts.Add("“" + (Text.Length > 24 ? Text[..24] + "…" : Text) + "”");
            else if (!string.IsNullOrEmpty(ContentDesc))
                parts.Add("[" + ContentDesc + "]");
            parts.Add($"{Width}×{Height}");
            if (!Enabled) parts.Add("禁用");
            if (Clickable) parts.Add("可点");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>深度优先遍历（含自己）。</summary>
    public IEnumerable<AndroidUiNode> Walk()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var d in child.Walk())
                yield return d;
    }

    /// <summary>
    /// 浅拷贝：复制自身属性但**不带子节点**。
    /// 搜索过滤要重建一棵剪枝后的树，直接改原树会把缓存的那份也剪掉——
    /// 用户清空关键字后就再也回不来了。
    /// </summary>
    public AndroidUiNode CloneShallow() => new()
    {
        Cls = Cls,
        Text = Text,
        ResourceId = ResourceId,
        ContentDesc = ContentDesc,
        Package = Package,
        Left = Left,
        Top = Top,
        Right = Right,
        Bottom = Bottom,
        BoundsRaw = BoundsRaw,
        Clickable = Clickable,
        Enabled = Enabled,
        Checked = Checked,
        Scrollable = Scrollable,
        Selected = Selected,
        Password = Password,
    };
}
