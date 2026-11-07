// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows;

namespace QScope.Sdk;

public class UiNode : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 增量 merge 更新完字段后调用：空字符串会让 WPF 刷新该节点的所有绑定，
    /// 无需为每个属性写 setter 通知。
    /// </summary>
    public void RaiseDisplayChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("cls")] public string Cls { get; set; } = "";
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("objectName")] public string ObjectName { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("richText")] public string? RichText { get; set; }
    [JsonPropertyName("richSegments")] public List<RichSegmentInfo>? RichSegments { get; set; }

    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("radius")] public string Radius { get; set; } = "";
    [JsonPropertyName("hoverFg")] public string HoverFg { get; set; } = "";
    [JsonPropertyName("hoverBg")] public string HoverBg { get; set; } = "";
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
    [JsonPropertyName("screenX")] public int ScreenX { get; set; }
    [JsonPropertyName("screenY")] public int ScreenY { get; set; }

    [JsonPropertyName("visible")] public bool Visible { get; set; }
    [JsonPropertyName("hidden")] public bool Hidden { get; set; }
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("checked")] public bool? Checked { get; set; }
    [JsonPropertyName("value")] public double? Value { get; set; }
    [JsonPropertyName("masked")] public bool? Masked { get; set; }
    [JsonPropertyName("toolTip")] public string? ToolTip { get; set; }
    [JsonPropertyName("placeholderText")] public string? PlaceholderText { get; set; }
    [JsonPropertyName("minimumSize")] public SizeInfo? MinimumSize { get; set; }
    [JsonPropertyName("maximumSize")] public SizeInfo? MaximumSize { get; set; }
    [JsonPropertyName("isWindow")] public bool IsWindow { get; set; }

    /// <summary>窗口透明度（0.0~1.0，Qt 语义）。仅顶层窗口有值，面板用它回显。</summary>
    [JsonPropertyName("windowOpacity")] public double? WindowOpacity { get; set; }
    [JsonPropertyName("inLayout")] public bool InLayout { get; set; }

    [JsonPropertyName("windowKind")] public string? WindowKind { get; set; }
    [JsonPropertyName("windowTitle")] public string? WindowTitle { get; set; }
    [JsonPropertyName("modal")] public bool? Modal { get; set; }
    [JsonPropertyName("hwnd")] public long? Hwnd { get; set; }
    [JsonPropertyName("ownerWindowId")] public string? OwnerWindowId { get; set; }
    [JsonPropertyName("ownerWindowTitle")] public string? OwnerWindowTitle { get; set; }
    [JsonPropertyName("internal")] public bool? Internal { get; set; }

    // ---- 菜单项（QAction）专用：探针 serializer.menu_actions() 上报 ----
    /// <summary>这一节点是菜单项而不是控件。QAction 不是 QWidget，改不了外观、也定位不到源码行，
    /// 宿主据此显示只读面板、并且不对它发 SELECT/SET。</summary>
    [JsonPropertyName("isAction")] public bool IsAction { get; set; }
    [JsonPropertyName("shortcut")] public string Shortcut { get; set; } = "";
    [JsonPropertyName("separator")] public bool Separator { get; set; }
    [JsonPropertyName("hasSubmenu")] public bool HasSubmenu { get; set; }
    [JsonPropertyName("checkable")] public bool Checkable { get; set; }

    // ---- 数据项（列表行 / 表格单元格 / 下拉选项 / 页签 / 表头段）----
    // 与菜单项同一个道理：这些对象也都不是 QWidget。它们的写入在业务代码里
    // （addItem / setItem / setTabText），现有回写链路对不上，所以面板只读。
    /// <summary>这一节点是"数据项"而不是控件。</summary>
    [JsonPropertyName("isItem")] public bool IsItem { get; set; }
    /// <summary>被截断时的说明（"共 120 行 × 8 列，仅显示前 20 行 × 8 列"）。</summary>
    [JsonPropertyName("itemNote")] public string? ItemNote { get; set; }
    [JsonPropertyName("selected")] public bool? Selected { get; set; }

    // ---- 可写性：有文字 ≠ 能改文字 ----
    /// <summary>该控件的文本能不能真的改（下拉框的值是 currentText、分组框走 setTitle、
    /// 页签走 setTabText，这些都没有 setText）。false 时面板给只读行，
    /// 不做"看着能改、一改就报错"的假入口。</summary>
    [JsonPropertyName("textEditable")] public bool TextEditable { get; set; } = true;
    /// <summary>是否支持悬浮态颜色（Qt QSS :hover）。WPF 没有等价通道，置 false 隐藏这两个编辑器。</summary>
    [JsonPropertyName("hoverEditable")] public bool HoverEditable { get; set; } = true;
    /// <summary>是否支持圆角（Qt QSS border-radius / WPF Border.CornerRadius）。</summary>
    [JsonPropertyName("radiusEditable")] public bool RadiusEditable { get; set; } = true;
    /// <summary>是否支持背景色。WPF 的 TextBlock 没有 Background，置 false 隐藏编辑器。</summary>
    [JsonPropertyName("bgEditable")] public bool BgEditable { get; set; } = true;
    /// <summary>是否展示 WPF 专用样式段（内边距 / 边框）。Qt 走 QSS，不需要。</summary>
    [JsonPropertyName("styleEditable")] public bool StyleEditable { get; set; }
    [JsonPropertyName("padding")] public string? Padding { get; set; }
    [JsonPropertyName("borderBrush")] public string? BorderBrush { get; set; }
    [JsonPropertyName("borderThickness")] public string? BorderThickness { get; set; }
    [JsonPropertyName("hasShadow")] public bool HasShadow { get; set; }
    [JsonPropertyName("shadowColor")] public string? ShadowColor { get; set; }
    [JsonPropertyName("shadowBlur")] public string? ShadowBlur { get; set; }
    [JsonPropertyName("shadowDepth")] public string? ShadowDepth { get; set; }
    /// <summary>数值能不能改（QLCDNumber 有 value() 却没有 setValue）。</summary>
    [JsonPropertyName("valueEditable")] public bool ValueEditable { get; set; } = true;

    // ---- 条数与当前页：数据类控件要能回答"一共几条、现在停在第几个" ----
    [JsonPropertyName("itemCount")] public int? ItemCount { get; set; }
    [JsonPropertyName("currentIndex")] public int? CurrentIndex { get; set; }
    [JsonPropertyName("rowCount")] public int? RowCount { get; set; }
    [JsonPropertyName("columnCount")] public int? ColumnCount { get; set; }

    // ---- 浮层快照：探针 runtime._merge_snapshots() 补回的"已关闭/已销毁"的菜单、提示 ----
    /// <summary>这一节点是快照：控件对象已经不存在，内容取自它关闭前的最后一次抓取。
    /// 宿主据此标注、不发 SELECT（id 已失效），也不显示预览。</summary>
    [JsonPropertyName("snapshot")] public bool Snapshot { get; set; }
    [JsonPropertyName("snapshotNote")] public string? SnapshotNote { get; set; }
    /// <summary>浮层类（菜单/提示）：收起状态没有意义，探针恒报可见。</summary>
    [JsonPropertyName("transient")] public bool Transient { get; set; }

    [JsonPropertyName("sizeHint")] public SizeInfo? SizeHint { get; set; }
    [JsonPropertyName("sizePolicy")] public SizePolicyInfo? SizePolicy { get; set; }
    [JsonPropertyName("font")] public FontInfo? Font { get; set; }
    [JsonPropertyName("fg")] public string? Fg { get; set; }
    [JsonPropertyName("bg")] public string? Bg { get; set; }
    [JsonPropertyName("styleSheet")] public string? StyleSheet { get; set; }
    [JsonPropertyName("alignment")] public int? Alignment { get; set; }
    [JsonPropertyName("hasPixmap")] public bool HasPixmap { get; set; }
    [JsonPropertyName("pixmapSize")] public SizeInfo? PixmapSize { get; set; }
    [JsonPropertyName("pixmapPath")] public string? PixmapPath { get; set; }
    [JsonPropertyName("pixmapPathSource")] public string? PixmapPathSource { get; set; }
    [JsonPropertyName("scaledContents")] public bool? ScaledContents { get; set; }
    [JsonPropertyName("hasIcon")] public bool HasIcon { get; set; }
    [JsonPropertyName("iconSize")] public SizeInfo? IconSize { get; set; }
    [JsonPropertyName("iconPath")] public string? IconPath { get; set; }
    [JsonPropertyName("iconPathSource")] public string? IconPathSource { get; set; }
    [JsonPropertyName("isCustomPaint")] public bool IsCustomPaint { get; set; }
    [JsonPropertyName("svgStroke")] public string? SvgStroke { get; set; }
    [JsonPropertyName("svgStrokeWidth")] public string? SvgStrokeWidth { get; set; }
    [JsonPropertyName("layout")] public LayoutInfo? Layout { get; set; }
    [JsonPropertyName("parentLayout")] public ParentLayoutInfo? ParentLayout { get; set; }

    [JsonPropertyName("srcFile")] public string? SrcFile { get; set; }
    [JsonPropertyName("srcPath")] public string? SrcPath { get; set; }
    [JsonPropertyName("srcLine")] public int? SrcLine { get; set; }

    [JsonPropertyName("childCount")] public int ChildCount { get; set; }
    [JsonPropertyName("children")] public List<UiNode>? Children { get; set; }

    // ---- UI 绑定用 ----
    public ObservableCollection<UiNode> Kids { get; set; } = new();
    public UiNode? Parent { get; set; }

    // ---- 安卓真机节点 ----
    // 安卓和 PyQt/网页共用同一棵控件树、同一个属性面板（用户明确要求"不要另走一条"），
    // 所以复用 UiNode 而不另建模型：类名 → Cls，resource-id → ObjectName，
    // 文字 → Name，bounds → X/Y/W/H，原始 uiautomator 节点挂在 AndroidSource 上。
    /// <summary>这一节点来自安卓真机（uiautomator 无障碍树），不是 Qt 控件。</summary>
    [JsonIgnore] public bool IsAndroidNode { get; set; }
    /// <summary>原始 uiautomator 节点：package / content-desc / clickable / scrollable 等
    /// 只在安卓有意义的字段放这里，不往 UiNode 上堆一批 Qt 用不到的属性。</summary>
    [JsonIgnore] public AndroidUiNode? AndroidSource { get; set; }

    [JsonIgnore] public Visibility UIVisible { get; set; } = Visibility.Visible;
    [JsonIgnore] public bool IsExpanded { get; set; }
    [JsonIgnore] public double Dimmed => Visible ? 1.0 : 0.45;

    /// <summary>
    /// 显示数据自上次构建属性面板后是否变化过。树刷新时仅在为 true 才重建
    /// 属性面板，避免每次 dump 都重建导致滚动位置归零、正在输入的编辑被清掉。
    /// 新节点默认 true（首次选中必然渲染）。
    /// </summary>
    /// <summary>元素类别中文名（树上的小徽标；由 ElementProfile 现算，不落快照）。</summary>
    [JsonIgnore]
    public string CategoryLabel =>
        ElementProfile.CategoryLabel(ElementProfile.Dominant(UiNodeFacts.Of(this)));

    [JsonIgnore] public bool PropsDirty { get; set; } = true;

    public string DisplayTitle
    {
        get
        {
            // 安卓节点：类名 + #resource-id + “文字”。和旧对话框里那行标签同一套信息，
            // 只是搬到了主树上——用户不必再学第二种看法。
            if (IsAndroidNode)
            {
                var parts = new List<string> { string.IsNullOrEmpty(Cls) ? "?" : Cls };
                if (!string.IsNullOrEmpty(ObjectName)) parts.Add("#" + ObjectName);
                if (!string.IsNullOrEmpty(Name))
                    parts.Add("“" + (Name.Length > 16 ? Name[..16] + "…”" : Name + "”"));
                else if (!string.IsNullOrEmpty(AndroidSource?.ContentDesc))
                    parts.Add("[" + AndroidSource!.ContentDesc + "]");
                if (W > 0 && H > 0) parts.Add($"{W}×{H}");
                string label = string.Join("  ", parts);
                if (label.Length > 64) label = label[..64] + "…";
                return label;
            }
            if (IsWindow)
            {
                string title = string.IsNullOrEmpty(WindowTitle) ? Cls : WindowTitle!;
                return Snapshot ? $"{title}（快照）" : title;
            }
            // 菜单项（QAction）：显示文案 + 快捷键，分隔线单独标出来，
            // 否则一堆空文本的 QAction 在树上完全分不清谁是谁。
            if (IsAction)
            {
                if (Separator) return "────── 分隔线 ──────";
                string label = string.IsNullOrEmpty(Name) ? "（无文本项）" : Name!;
                return string.IsNullOrEmpty(Shortcut) ? label : $"{label}   {Shortcut}";
            }
            // 数据项：Name 本身就是内容（"第 1 行：A1 | B1" / "上海（当前）"），
            // 再套一层类名前缀只会把真正要看的内容挤到看不见。
            if (IsItem)
            {
                if (string.IsNullOrEmpty(Name)) return "（空）";
                return Name!.Length > 70 ? Name[..70] + "…" : Name!;
            }
            string label2 = !string.IsNullOrEmpty(ObjectName) ? ObjectName!
                : !string.IsNullOrEmpty(Name) ? Name! : "";
            string display = string.IsNullOrEmpty(label2) ? Cls : $"{Cls}  {label2}";
            // 长文本（富文本/长标题）截断，避免把树节点撑爆
            if (display.Length > 60) display = display[..60] + "…";
            return display;
        }
    }

    public string KindGlyph => IsAction ? "▸" : IsItem ? "▪" : IsWindow ? WindowKind switch
    {
        "main" => "◉",
        "dialog" => "◆",
        "menu" => "≡",
        "tooltip" => "💬",
        _ => "▢",
    } : "·";

    public string StatusGlyph
    {
        get
        {
            if (IsWindow && Modal == true) return "模态";
            if (Snapshot) return "快照";
            if (!Visible) return "隐藏";
            if (Enabled == false) return "禁用";
            if (IsAction && Checked == true) return "✓";   // 菜单项勾选态（可勾选项才有）
            if (IsItem && Selected == true) return "选中";  // 数据项当前项（下拉/页签/列表选中）
            return "";
        }
    }
}

public class SizeInfo
{
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
}

public class SizePolicyInfo
{
    [JsonPropertyName("h")] public string H { get; set; } = "";
    [JsonPropertyName("v")] public string V { get; set; } = "";
}

public class FontInfo
{
    [JsonPropertyName("family")] public string Family { get; set; } = "";
    [JsonPropertyName("size")] public int Size { get; set; }
    [JsonPropertyName("bold")] public bool Bold { get; set; }
    [JsonPropertyName("italic")] public bool Italic { get; set; }
    [JsonPropertyName("underline")] public bool Underline { get; set; }
    [JsonPropertyName("strikeout")] public bool Strikeout { get; set; }
}

public class RichSegmentInfo
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "";
    [JsonPropertyName("fontSize")] public int FontSize { get; set; }
    [JsonPropertyName("fontFamily")] public string FontFamily { get; set; } = "";
    [JsonPropertyName("bold")] public bool Bold { get; set; }
    [JsonPropertyName("italic")] public bool Italic { get; set; }
    [JsonPropertyName("underline")] public bool Underline { get; set; }
    [JsonPropertyName("strikeout")] public bool Strikeout { get; set; }
}

public class LayoutInfo
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("margin")] public List<int>? Margin { get; set; }
    [JsonPropertyName("spacing")] public int Spacing { get; set; }
}

public class ParentLayoutInfo
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("margin")] public List<int>? Margin { get; set; }
    [JsonPropertyName("spacing")] public int Spacing { get; set; }
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("stretch")] public int Stretch { get; set; }
}

public class TreeSnapshot
{
    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("capturedAt")] public string? CapturedAt { get; set; }
    [JsonPropertyName("pid")] public int Pid { get; set; }
    [JsonPropertyName("workdir")] public string? Workdir { get; set; }
    [JsonPropertyName("windows")] public List<UiNode>? Windows { get; set; }
    [JsonPropertyName("count")] public int Count { get; set; }
}

public class PatchEdit
{
    [JsonPropertyName("line")] public int Line { get; set; }
    [JsonPropertyName("old")] public string Old { get; set; } = "";
    [JsonPropertyName("new")] public string New { get; set; } = "";
    [JsonPropertyName("note")] public string Note { get; set; } = "";
    [JsonPropertyName("endLine")] public int? EndLine { get; set; }
}

public class SourcePatch
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("widget")] public string Widget { get; set; } = "";
    [JsonPropertyName("edits")] public List<PatchEdit>? Edits { get; set; }
    [JsonPropertyName("skipped")] public List<string>? Skipped { get; set; }
    [JsonPropertyName("multiFiles")] public List<MultiFilePatch>? MultiFiles { get; set; }
}

public class MultiFilePatch
{
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("edits")] public List<PatchEdit>? Edits { get; set; }
}
