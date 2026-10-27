// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using System.Linq;

namespace QScope.Host.Services;

/// <summary>
/// 元素类别：两模式共用的一套词汇（网页按标签、PyQt 按 role/类名映射到同一套）。
/// 类别只决定**排序、图标与默认展开哪一段**，不决定"哪些属性可见"——那是 traits 的事。
/// 见 <see cref="ElementProfile"/> 的设计说明。
/// </summary>
public enum ElementCategory
{
    Unknown,
    Text,
    Link,
    Media,
    Button,
    Form,
    ListTable,
    Container,
    Root,
    Progress,
    /// <summary>数据项：列表行 / 表格单元格 / 下拉选项 / 页签文字 / 表头段。
    /// 不是控件，但要在树上和筛选里能单独认出来（探针 role=Item）。</summary>
    Item,
}

/// <summary>
/// 元素特征（多标签）。真实元素是混合体：`&lt;a&gt;` 既是链接又是文本，
/// 带 pixmap 的 QLabel 既是文本又是图片，所以用多标签而不是单一类别。
/// </summary>
[Flags]
public enum ElementTraits
{
    None = 0,
    /// <summary>有可编辑的文字内容。</summary>
    Text = 1,
    /// <summary>字号 / 字体族 / 字形可设。</summary>
    Font = 2,
    /// <summary>是容器（有子元素，或本身是容器类标签/控件）。</summary>
    Container = 4,
    /// <summary>含图片 / 图标。</summary>
    Image = 8,
    /// <summary>可输入（文本框 / 下拉 / 数值等）。</summary>
    Input = 16,
    /// <summary>有"值/状态"类属性（勾选、数值、进度、滑块）。</summary>
    Value = 32,
    /// <summary>顶层：页面根（html/body）或窗口（QMainWindow/QDialog）。</summary>
    TopLevel = 64,
    /// <summary>几何可自由改（不受父布局管理）。</summary>
    FreeGeometry = 128,
}

/// <summary>属性面板的段落。顺序即展示顺序，由 <see cref="ElementProfile.SectionsFor"/> 决定。</summary>
public enum PanelSection
{
    Identity,
    Window,
    Text,
    Font,
    Color,
    BoxModel,
    Geometry,
    State,
    Input,
    Media,
    Container,
    Progress,
    Qss,
    Source,
    Note,
    /// <summary>高级兜底：全部可写属性（默认折叠，保证没有任何属性够不到）。</summary>
    Advanced,
}

/// <summary>
/// 分类所需的原始信号 —— 只放"两种模式都已经能提供"的字段，
/// 避免为了分类去动探针（网页标签/input type、PyQt 的 role 与能力位都是现成的）。
/// </summary>
/// <param name="IsWeb">网页模式为 true，PyQt 模式为 false。</param>
/// <param name="Tag">网页：标签名（H1/DIV/IMG…）；PyQt：Qt 类名（QLabel/QPushButton…）。</param>
/// <param name="InputType">网页：&lt;input type="…"&gt; 的值；PyQt 传 null。</param>
/// <param name="Role">PyQt：探针算好的 role（Button/Input/Label…）；网页传 null。</param>
/// <param name="HasImage">PyQt：hasPixmap / hasIcon；网页：标签本身是媒体。</param>
/// <param name="HasText">当前确实有文字内容。</param>
/// <param name="HasValue">有值/状态类属性可用。</param>
/// <param name="IsTopLevel">顶层（页面根 / 窗口）。</param>
/// <param name="InLayout">几何被父布局管理（只读）。</param>
/// <param name="ChildCount">子节点数量。</param>
public readonly record struct NodeFacts(
    bool IsWeb,
    string Tag,
    string? InputType = null,
    string? Role = null,
    bool HasImage = false,
    bool HasText = false,
    bool HasValue = false,
    bool IsTopLevel = false,
    bool InLayout = false,
    int ChildCount = 0);

/// <summary>
/// 元素分类 → 属性面板段落组合（纯逻辑，WebSmoke / HostSmoke 各自链接测试）。
///
/// **为什么不做"一类一块、其余不显示"**：真实元素是混合体，单标签必然藏属性
/// （`&lt;a&gt;` 是链接也是文本、带 pixmap 的 QLabel 是文本也是图片）。所以：
///
///     多标签 traits → 主导类别（只管排序/图标/默认展开）→ 段落 = 通用 + 类别相关 + 高级兜底
///
/// 「高级兜底」始终存在（默认折叠），保证任何属性都不会因为分类而够不到。
/// 本文件只产出"该显示哪些段落、什么顺序"，具体控件仍由各模式的 RenderProps 负责。
/// </summary>
public static class ElementProfile
{
    // ---------------- 网页：标签 → 类别 ----------------

    private static readonly Dictionary<string, ElementCategory> WebTagCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["H1"] = ElementCategory.Text, ["H2"] = ElementCategory.Text, ["H3"] = ElementCategory.Text,
        ["H4"] = ElementCategory.Text, ["H5"] = ElementCategory.Text, ["H6"] = ElementCategory.Text,
        ["P"] = ElementCategory.Text, ["SPAN"] = ElementCategory.Text, ["STRONG"] = ElementCategory.Text,
        ["EM"] = ElementCategory.Text, ["B"] = ElementCategory.Text, ["I"] = ElementCategory.Text,
        ["U"] = ElementCategory.Text, ["S"] = ElementCategory.Text, ["SMALL"] = ElementCategory.Text,
        ["MARK"] = ElementCategory.Text, ["CITE"] = ElementCategory.Text, ["CODE"] = ElementCategory.Text,
        ["PRE"] = ElementCategory.Text, ["BLOCKQUOTE"] = ElementCategory.Text, ["Q"] = ElementCategory.Text,
        ["LI"] = ElementCategory.Text, ["DT"] = ElementCategory.Text, ["DD"] = ElementCategory.Text,
        ["TD"] = ElementCategory.Text, ["TH"] = ElementCategory.Text, ["CAPTION"] = ElementCategory.Text,
        ["LABEL"] = ElementCategory.Text, ["LEGEND"] = ElementCategory.Text,
        ["FIGCAPTION"] = ElementCategory.Text, ["SUMMARY"] = ElementCategory.Text,
        ["TIME"] = ElementCategory.Text, ["ADDRESS"] = ElementCategory.Text,

        ["A"] = ElementCategory.Link, ["AREA"] = ElementCategory.Link,

        ["IMG"] = ElementCategory.Media, ["PICTURE"] = ElementCategory.Media,
        ["VIDEO"] = ElementCategory.Media, ["AUDIO"] = ElementCategory.Media,
        ["SVG"] = ElementCategory.Media, ["CANVAS"] = ElementCategory.Media,
        ["IFRAME"] = ElementCategory.Media, ["EMBED"] = ElementCategory.Media,
        ["OBJECT"] = ElementCategory.Media, ["SOURCE"] = ElementCategory.Media,

        ["BUTTON"] = ElementCategory.Button,

        ["INPUT"] = ElementCategory.Form, ["TEXTAREA"] = ElementCategory.Form,
        ["SELECT"] = ElementCategory.Form, ["OPTION"] = ElementCategory.Form,
        ["OPTGROUP"] = ElementCategory.Form, ["DATALIST"] = ElementCategory.Form,
        ["OUTPUT"] = ElementCategory.Form, ["FIELDSET"] = ElementCategory.Form,

        ["UL"] = ElementCategory.ListTable, ["OL"] = ElementCategory.ListTable,
        ["DL"] = ElementCategory.ListTable, ["TABLE"] = ElementCategory.ListTable,
        ["THEAD"] = ElementCategory.ListTable, ["TBODY"] = ElementCategory.ListTable,
        ["TFOOT"] = ElementCategory.ListTable, ["TR"] = ElementCategory.ListTable,
        ["COLGROUP"] = ElementCategory.ListTable, ["COL"] = ElementCategory.ListTable,

        ["DIV"] = ElementCategory.Container, ["SECTION"] = ElementCategory.Container,
        ["ARTICLE"] = ElementCategory.Container, ["HEADER"] = ElementCategory.Container,
        ["FOOTER"] = ElementCategory.Container, ["NAV"] = ElementCategory.Container,
        ["MAIN"] = ElementCategory.Container, ["ASIDE"] = ElementCategory.Container,
        ["FORM"] = ElementCategory.Container, ["FIGURE"] = ElementCategory.Container,
        ["DETAILS"] = ElementCategory.Container, ["DIALOG"] = ElementCategory.Container,
        ["TEMPLATE"] = ElementCategory.Container, ["SLOT"] = ElementCategory.Container,

        ["HTML"] = ElementCategory.Root, ["BODY"] = ElementCategory.Root,

        ["PROGRESS"] = ElementCategory.Progress, ["METER"] = ElementCategory.Progress,
    };

    /// <summary>网页里不能承载文字（与 WebModeController.CanHaveText 同一份判断）。</summary>
    private static readonly HashSet<string> WebNoText = new(StringComparer.OrdinalIgnoreCase)
    {
        "IMG", "BR", "HR", "INPUT", "AREA", "BASE", "COL", "EMBED", "LINK", "META",
        "PARAM", "SOURCE", "TRACK", "WBR", "IFRAME", "CANVAS", "VIDEO", "AUDIO",
        "OBJECT", "SVG",
    };

    /// <summary>input 的 type 决定它是"文本类输入"还是别的（默认 text）。</summary>
    private static readonly HashSet<string> TextInputTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "TEXT", "SEARCH", "EMAIL", "URL", "TEL", "PASSWORD", "NUMBER",
        "DATE", "TIME", "DATETIME-LOCAL", "MONTH", "WEEK",
    };

    private static readonly HashSet<string> ButtonInputTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUBMIT", "BUTTON", "RESET", "IMAGE",
    };

    // ---------------- PyQt：role → 类别 ----------------

    private static readonly Dictionary<string, ElementCategory> QtRoleCategory = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Button"] = ElementCategory.Button, ["Radio"] = ElementCategory.Button,
        ["CheckBox"] = ElementCategory.Button,
        ["Input"] = ElementCategory.Form, ["TextArea"] = ElementCategory.Form,
        ["SpinBox"] = ElementCategory.Form, ["ComboBox"] = ElementCategory.Form,
        ["Slider"] = ElementCategory.Form, ["ScrollBar"] = ElementCategory.Form,
        ["Label"] = ElementCategory.Text,
        ["List"] = ElementCategory.ListTable, ["Tree"] = ElementCategory.ListTable,
        ["Table"] = ElementCategory.ListTable,
        ["Tab"] = ElementCategory.Container, ["TabBar"] = ElementCategory.Container,
        ["Page"] = ElementCategory.Container, ["Panel"] = ElementCategory.Container,
        ["Group"] = ElementCategory.Container, ["Splitter"] = ElementCategory.Container,
        ["ToolBar"] = ElementCategory.Container, ["StatusBar"] = ElementCategory.Container,
        ["Dock"] = ElementCategory.Container, ["MenuBar"] = ElementCategory.Container,
        ["Menu"] = ElementCategory.Container,
        ["Window"] = ElementCategory.Root, ["Dialog"] = ElementCategory.Root,
        ["Progress"] = ElementCategory.Progress,
        // 数据项（不是控件）：单独一类，树徽标与类别筛选要能把它和控件区分开
        ["Item"] = ElementCategory.Item,
        // 菜单项（QAction）：命令语义，不是容器。没有这一项时 QtClassFallback 会把
        // "QAction" 猜成「容器布局」——菜单项挨个标成容器显然不对。
        ["Action"] = ElementCategory.Button,
    };

    /// <summary>role 未知时按类名兜底（探针的 role 表没收录的自定义子类）。</summary>
    private static ElementCategory QtClassFallback(string className)
    {
        if (string.IsNullOrWhiteSpace(className)) return ElementCategory.Container;
        string c = className;
        if (c.Contains("Button", StringComparison.OrdinalIgnoreCase)) return ElementCategory.Button;
        if (c.Contains("Label", StringComparison.OrdinalIgnoreCase)) return ElementCategory.Text;
        if (c.Contains("Table", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Tree", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("List", StringComparison.OrdinalIgnoreCase)) return ElementCategory.ListTable;
        if (c.Contains("Edit", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Box", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Slider", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Combo", StringComparison.OrdinalIgnoreCase)) return ElementCategory.Form;
        if (c.Contains("Progress", StringComparison.OrdinalIgnoreCase)) return ElementCategory.Progress;
        if (c.Contains("Dialog", StringComparison.OrdinalIgnoreCase) ||
            c.Contains("Window", StringComparison.OrdinalIgnoreCase)) return ElementCategory.Root;
        return ElementCategory.Container;
    }

    // ---------------- 对外：类别 / 特征 / 段落 ----------------

    /// <summary>主导类别（单一，只用于排序、图标、默认展开哪一段）。</summary>
    public static ElementCategory Dominant(NodeFacts f)
    {
        ElementCategory cat = f.IsWeb ? WebCategory(f) : QtCategory(f);
        // 混合修正：没有文字、只有图片的"文本类/容器类"其实是图片
        // （QLabel 只放了 pixmap、空 div 只放了 img）
        if (f.HasImage && !f.HasText &&
            (cat == ElementCategory.Text || cat == ElementCategory.Container || cat == ElementCategory.Unknown))
            return ElementCategory.Media;
        return cat == ElementCategory.Unknown ? ElementCategory.Container : cat;
    }

    private static ElementCategory WebCategory(NodeFacts f)
    {
        string tag = (f.Tag ?? "").ToUpperInvariant();
        if (tag == "INPUT" && ButtonInputTypes.Contains(f.InputType ?? "TEXT"))
            return ElementCategory.Button;
        return WebTagCategory.TryGetValue(tag, out var cat) ? cat : ElementCategory.Unknown;
    }

    private static ElementCategory QtCategory(NodeFacts f)
    {
        if (!string.IsNullOrWhiteSpace(f.Role) && QtRoleCategory.TryGetValue(f.Role!, out var cat))
            return cat;
        return QtClassFallback(f.Tag ?? "");
    }

    /// <summary>特征（多标签）。决定"哪些段落会出现"，与主导类别解耦。</summary>
    public static ElementTraits TraitsOf(NodeFacts f)
    {
        var t = ElementTraits.None;
        ElementCategory cat = Dominant(f);
        string tag = (f.Tag ?? "").ToUpperInvariant();

        bool canText = f.IsWeb
            ? !WebNoText.Contains(tag) ||
              (tag == "INPUT" && TextInputTypes.Contains(f.InputType ?? "TEXT")) ||
              tag == "TEXTAREA" || tag == "SELECT"
            : cat is ElementCategory.Text or ElementCategory.Link or ElementCategory.Button
                 or ElementCategory.Form or ElementCategory.ListTable or ElementCategory.Progress;

        if (canText) t |= ElementTraits.Text;

        // 字体：能承载文字、且不是"勾选/单选/颜色/范围/文件"这类没有字体语义的控件
        bool fontMakesSense = f.IsWeb
            ? tag != "INPUT" || TextInputTypes.Contains(f.InputType ?? "TEXT") || tag == "BUTTON"
            : f.Role is "Label" or "Input" or "TextArea" or "Button" or "SpinBox"
                     or "ComboBox" or "Radio" or "CheckBox";
        if (canText && fontMakesSense) t |= ElementTraits.Font;

        if (cat == ElementCategory.Container || f.ChildCount > 0) t |= ElementTraits.Container;
        if (f.HasImage || cat == ElementCategory.Media) t |= ElementTraits.Image;
        if (f.IsWeb
            ? tag is "INPUT" or "TEXTAREA" or "SELECT"
            : f.Role is "Input" or "TextArea" or "SpinBox" or "ComboBox" or "Slider")
            t |= ElementTraits.Input;
        if (f.HasValue || cat == ElementCategory.Progress ||
            (f.IsWeb && tag is "INPUT" or "SELECT" or "METER" or "PROGRESS"))
            t |= ElementTraits.Value;
        if (f.IsTopLevel || cat == ElementCategory.Root) t |= ElementTraits.TopLevel;
        if (!f.InLayout) t |= ElementTraits.FreeGeometry;
        return t;
    }

    /// <summary>
    /// 该元素的属性面板段落（按展示顺序）。
    /// 「通用段」按类别与特征组合，「Advanced」永远在最后（默认折叠，兜住一切）。
    /// </summary>
    public static IReadOnlyList<PanelSection> SectionsFor(NodeFacts f)
    {
        var t = TraitsOf(f);
        var cat = Dominant(f);
        var list = new List<PanelSection>();

        // 顶层窗口（PyQt）先给"窗口"段：标题/模态/尺寸
        if (!f.IsWeb && t.HasFlag(ElementTraits.TopLevel)) list.Add(PanelSection.Window);
        list.Add(PanelSection.Identity);

        if (t.HasFlag(ElementTraits.Text)) list.Add(PanelSection.Text);
        if (t.HasFlag(ElementTraits.Font)) list.Add(PanelSection.Font);
        if (f.IsWeb && t.HasFlag(ElementTraits.Font)) list.Add(PanelSection.Color);

        if (f.IsWeb)
        {
            // 页面根（html/body）没有盒模型语义，给了只会误导
            if (cat != ElementCategory.Root) list.Add(PanelSection.BoxModel);
        }
        else
        {
            list.Add(PanelSection.Geometry);   // 布局内的几何是只读展示，仍有价值
            if (t.HasFlag(ElementTraits.Value) || t.HasFlag(ElementTraits.Input))
                list.Add(PanelSection.State);
            if (t.HasFlag(ElementTraits.Input)) list.Add(PanelSection.Input);
            if (t.HasFlag(ElementTraits.Image)) list.Add(PanelSection.Media);
            if (t.HasFlag(ElementTraits.Container)) list.Add(PanelSection.Container);
            if (cat == ElementCategory.Progress) list.Add(PanelSection.Progress);
            list.Add(PanelSection.Qss);
            list.Add(PanelSection.Source);
        }

        list.Add(PanelSection.Note);
        list.Add(PanelSection.Advanced);
        return list;
    }

    /// <summary>类别中文名（日志/提示/后续树图标用）。</summary>
    /// <summary>
    /// 类别单字符图标（树上扫读用，配合 CategoryLabel 徽标）。
    /// 选字原则：微软雅黑必有的常见字符、形状或含义直白；不用生僻符号，
    /// 否则在部分系统字体下会渲染成豆腐块。
    /// </summary>
    public static string CategoryGlyph(ElementCategory cat) => cat switch
    {
        ElementCategory.Text => "A",          // 文本
        ElementCategory.Link => "\u2197",    // ↗ 外链
        ElementCategory.Media => "\u266A",   // ♪ 媒体
        ElementCategory.Button => "\u25B7",  // ▷ 可点动作
        ElementCategory.Form => "\u25AD",    // ▭ 输入框
        ElementCategory.ListTable => "\u2261", // ≡ 列表/表格
        ElementCategory.Container => "\u25A1", // □ 容器
        ElementCategory.Root => "\u25C6",    // ◆ 根（延续网页树原符号）
        ElementCategory.Progress => "%",      // 进度
        ElementCategory.Item => "\u25AA",    // ▪ 数据项（与 PyQt KindGlyph 一致）
        _ => "\u00B7",                       // · 未知
    };

    public static string CategoryLabel(ElementCategory cat) => cat switch
    {
        ElementCategory.Text => "文本",
        ElementCategory.Link => "链接",
        ElementCategory.Media => "图片媒体",
        ElementCategory.Button => "按钮",
        ElementCategory.Form => "输入表单",
        ElementCategory.ListTable => "列表表格",
        ElementCategory.Container => "容器布局",
        ElementCategory.Root => "窗口根",
        ElementCategory.Progress => "进度指示",
        ElementCategory.Item => "数据项",
        _ => "未知",
    };

    /// <summary>段落中文名（面板分组标题用）。</summary>
    public static string SectionLabel(PanelSection s) => s switch
    {
        PanelSection.Identity => "标识",
        PanelSection.Window => "窗口",
        PanelSection.Text => "文字",
        PanelSection.Font => "字体与对齐",
        PanelSection.Color => "颜色",
        PanelSection.BoxModel => "盒模型",
        PanelSection.Geometry => "几何",
        PanelSection.State => "状态",
        PanelSection.Input => "输入",
        PanelSection.Media => "图片与图标",
        PanelSection.Container => "容器",
        PanelSection.Progress => "进度",
        PanelSection.Qss => "QSS 样式表",
        PanelSection.Source => "源码定位",
        PanelSection.Note => "说明",
        PanelSection.Advanced => "全部属性（高级）",
        _ => s.ToString(),
    };
}
