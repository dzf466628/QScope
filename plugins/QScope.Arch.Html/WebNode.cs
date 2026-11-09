// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows;

namespace QScope.Arch.Html;

/// <summary>
/// 网页 DOM 节点模型（与 inject/probe.js 的枚举输出对齐）。
/// 独立于 PyQt 模式的 UiNode：语义围绕标签/CSS 而非 Qt 属性。
/// 字段名与 probe.js 输出的短键一一对应。
/// </summary>
public class WebNode : INotifyPropertyChanged, IWebNode
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>空字符串通知会让 WPF 刷新该节点全部绑定（增量合并后调用）。</summary>
    public void RaiseChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    [JsonPropertyName("p")] public string Path { get; set; } = "";       // CSS 路径（元素身份）
    [JsonPropertyName("t")] public string Tag { get; set; } = "";        // 标签名（DIV/H1/...）
    /// <summary>仅 &lt;input&gt; 有意义：type 属性（text/checkbox/submit…）。分类靠它分流。</summary>
    [JsonPropertyName("ty")] public string InputType { get; set; } = "";
    [JsonPropertyName("id")] public string IdAttr { get; set; } = "";    // 元素 id 属性
    [JsonPropertyName("c")] public string ClassAttr { get; set; } = "";  // 元素 class 属性
    [JsonPropertyName("a")] public List<HtmlLocator.ElementIdentity> IdentityPath { get; set; } = new();
    [JsonPropertyName("x")] public string Text { get; set; } = "";       // 直接文本内容（截断）
    /// <summary>文本是否被 MAX_TEXT 截断过。截断文本不能当撤销基准（会丢 80 字以后的内容）。</summary>
    [JsonPropertyName("xt")] public bool TextTruncated { get; set; }
    /// <summary>文本写在子元素里时的只读摘要
    /// （`&lt;button&gt;&lt;span&gt;保存&lt;/span&gt;&lt;/button&gt;` 是最常见的写法，
    /// 直接文本节点为空，树里就成了一个没有名字的 BUTTON）。
    /// setText 改的是直接文本节点，所以这段字**改不了**，面板必须标明来源。</summary>
    [JsonPropertyName("tx")] public string DescendantText { get; set; } = "";
    /// <summary>表单/媒体状态：禁用、只读、勾选、当前值、选中项、图片地址与破图。</summary>
    [JsonPropertyName("st")] public WebStateInfo State { get; set; } = new();
    /// <summary>元素**自身**的内联声明（属性名小写 → 值），不含继承来的。
    /// 撤销靠它判断「该属性原本就写在内联里吗」：原本有 → 还原原值；
    /// 原本没有 → 移除内联，让样式回到样式表/默认。</summary>
    [JsonPropertyName("il")] public Dictionary<string, string> InlineStyle { get; set; } = new();
    /// <summary>元素自身的 HTML 属性（面板白名单内的那些：placeholder/alt/href/target/
    /// title/name/type）。属性改动走 setAttr 通道，回写时写进标签而不是 style。</summary>
    [JsonPropertyName("at")] public Dictionary<string, string> Attrs { get; set; } = new();
    [JsonPropertyName("r")] public List<int> Rect { get; set; } = new() { 0, 0, 0, 0 }; // x,y,w,h
    [JsonPropertyName("v")] public bool Visible { get; set; }
    [JsonPropertyName("s")] public WebStyleInfo Style { get; set; } = new();

    /// <summary>接口视图：只暴露主壳读得到的字段，完整样式仍用 WebStyleInfo。</summary>
    IWebNodeStyle IWebNode.Style => Style;

    /// <summary>
    /// 悬浮态（:hover）当前声明。探针只对"被改过 hover 的元素"上报这个键，
    /// 键是 CSS 属性名（color / background-color）。实时效果来自注入的
    /// <style id="qscope-hover">，保存时按 #id:hover 写进源码。
    /// </summary>
    [JsonPropertyName("hv")] public Dictionary<string, string>? Hover { get; set; }

    /// <summary>
    /// React/JSX 源码定位（probe.js 的 "jx"）：树与属性面板由此显示「组件 · 文件:行」，
    /// 回写时 JsxPatcher 靠它把运行时改动映射回 JSX 源码。非 React 页面为 null。
    /// </summary>
    [JsonPropertyName("jx")] public WebJsxInfo? Jsx { get; set; }

    /// <summary>类别单字符图标（树上扫读用；由 ElementProfile 现算，不落快照）。</summary>
    [JsonIgnore]
    public string CategoryGlyph =>
        ElementProfile.CategoryGlyph(
            ElementProfile.Dominant(WebNodeFacts.Of(this)));
    /// <summary>子节点（JSON 里的 "k"）。反序列化出 null 时归一为空列表，
    /// 避免合并/渲染路径到处判空。</summary>
    [JsonPropertyName("k")]
    public List<WebNode> Children
    {
        get => _children;
        set => _children = value ?? new List<WebNode>();
    }
    private List<WebNode> _children = new();

    // ---- UI 绑定用（不参与 JSON） ----
    [JsonIgnore] public ObservableCollection<WebNode> Kids { get; set; } = new();
    [JsonIgnore] public WebNode? Parent { get; set; }
    [JsonIgnore] public bool IsExpanded { get; set; }
    [JsonIgnore] public Visibility UIVisible { get; set; } = Visibility.Visible;
    [JsonIgnore] public double Dimmed => Visible ? 1.0 : 0.45;

    /// <summary>显示数据自上次构建属性面板后是否变化（树刷新时避免无谓重建面板）。</summary>
    [JsonIgnore] public bool PropsDirty { get; set; } = true;

    /// <summary>元素类别中文名（树上的小徽标；由 ElementProfile 现算，不落快照）。</summary>
    [JsonIgnore]
    public string CategoryLabel =>
        ElementProfile.CategoryLabel(
            ElementProfile.Dominant(WebNodeFacts.Of(this)));

    public string RectText => Rect is { Count: 4 } r ? $"{r[0]},{r[1]} · {r[2]}×{r[3]}" : "";

    public string DisplayTitle
    {
        get
        {
            string label = !string.IsNullOrEmpty(IdAttr) ? "#" + IdAttr
                : !string.IsNullOrEmpty(ClassAttr) ? "." + ClassAttr.Split(' ')[0]
                : !string.IsNullOrEmpty(Text) ? Text
                : !string.IsNullOrEmpty(DescendantText) ? DescendantText : "";
            string display = string.IsNullOrEmpty(label) ? Tag : $"{Tag}  {label}";
            if (display.Length > 70)
            {
                int cut = 70;
                // 避免把代理对（emoji 等）截成半个字符
                if (char.IsHighSurrogate(display[cut - 1])) cut--;
                display = display[..cut] + "…";
            }
            return display;
        }
    }

    public string StatusGlyph
    {
        get
        {
            if (State.Broken) return "破图";
            if (State.Disabled) return "禁用";
            if (!Visible) return "隐藏";
            return "";
        }
    }
}

/// <summary>
/// 网页元素的表单/媒体状态。与 PyQt 侧已有的 enabled / value / checked 对齐：
/// 排查"按钮为什么点不动""这张图是不是破的""输入框里现在填的是什么"全靠这些，
/// 而它们既不在 computed style 里，也不在属性白名单里。
/// </summary>
public class WebStateInfo
{
    [JsonPropertyName("dis")] public bool Disabled { get; set; }
    [JsonPropertyName("ro")] public bool ReadOnly { get; set; }
    /// <summary>只有 checkbox / radio 有值，其余为 null（不要凭空造一个 false）。</summary>
    [JsonPropertyName("chk")] public bool? Checked { get; set; }
    /// <summary>输入框当前值（密码框是掩码，不回传明文）。</summary>
    [JsonPropertyName("val")] public string Value { get; set; } = "";
    /// <summary>select 当前选中项的文本。</summary>
    [JsonPropertyName("sel")] public string Selected { get; set; } = "";
    /// <summary>img / video / audio / source 的资源地址。</summary>
    [JsonPropertyName("src")] public string Src { get; set; } = "";
    /// <summary>img 有 src 却解码不出尺寸 —— 就是页面上的破图。</summary>
    [JsonPropertyName("broken")] public bool Broken { get; set; }
    /// <summary>details 的展开状态。</summary>
    [JsonPropertyName("open")] public bool? Open { get; set; }
}

public class WebStyleInfo : IWebNodeStyle
{
    [JsonPropertyName("color")] public string Color { get; set; } = "";
    [JsonPropertyName("bg")] public string Background { get; set; } = "";
    [JsonPropertyName("fs")] public double FontSize { get; set; }
    [JsonPropertyName("ff")] public string FontFamily { get; set; } = "";
    [JsonPropertyName("b")] public bool Bold { get; set; }
    [JsonPropertyName("i")] public bool Italic { get; set; }
    /// <summary>computed text-align 原值（start/left/center/right/end/justify），
    /// 面板回显时由 TextAlign 归一到四档。</summary>
    [JsonPropertyName("ta")] public string TextAlign { get; set; } = "";
    [JsonPropertyName("br")] public double BorderRadius { get; set; }

    // ---- 外观/层叠（OPT-028 网页侧补齐）----
    // 都是"看一眼才有判断"的东西：半透明遮罩、被压住的弹层、点不动的按钮，
    // 光看颜色和字号看不出来。回显用，写入仍只记录用户实际改过的属性。
    [JsonPropertyName("op")] public double Opacity { get; set; } = 1;
    /// <summary>computed z-index 原值：auto 时为空串（面板显示为空，不假装是 0）。</summary>
    [JsonPropertyName("z")] public string ZIndex { get; set; } = "";
    [JsonPropertyName("cu")] public string Cursor { get; set; } = "";
    /// <summary>上边框宽度（px）。四边不一致时只反映上边，面板标注「四边统一」写入。</summary>
    [JsonPropertyName("bw")] public double BorderWidth { get; set; }
    [JsonPropertyName("bs")] public string BorderStyle { get; set; } = "";
    [JsonPropertyName("bc")] public string BorderColor { get; set; } = "";
    /// <summary>computed background-image：无背景时为空串（面板显示空，输入 none 可清除）。</summary>
    [JsonPropertyName("bi")] public string BackgroundImage { get; set; } = "";


    // 盒模型当前值（面板回显用）
    [JsonPropertyName("mt")] public double MarginTop { get; set; }
    [JsonPropertyName("mr")] public double MarginRight { get; set; }
    [JsonPropertyName("mb")] public double MarginBottom { get; set; }
    [JsonPropertyName("ml")] public double MarginLeft { get; set; }
    [JsonPropertyName("pt")] public double PaddingTop { get; set; }
    [JsonPropertyName("pr")] public double PaddingRight { get; set; }
    [JsonPropertyName("pb")] public double PaddingBottom { get; set; }
    [JsonPropertyName("pl")] public double PaddingLeft { get; set; }
}

/// <summary>
/// React/Vue 定位信息（probe.js 每个元素的 "jx"，非前端框架页面不上报）。
/// React：18 直出源行列（SourceFile）、19 给模块 URL + 产物行列（SourceMapResolver 反解）。
/// Vue：只有组件级定位（Kind=vue，SourceFile 为 SFC 绝对路径，**无行列**）——
/// 元素在模板内的位置由回写器特征匹配补上（见 JsxPatcher 的 Vue 分支）。
/// </summary>
public class WebJsxInfo
{
    /// <summary>框架类型："react"（缺省，兼容旧数据）/ "vue"。</summary>
    [JsonPropertyName("k")] public string Kind { get; set; } = "react";
    /// <summary>直接宿主组件名（App / Header / …），树上与面板显示用。</summary>
    [JsonPropertyName("n")] public string ComponentName { get; set; } = "";
    /// <summary>React 18 及以下：源文件绝对路径（babel 注入，无需反解）。
    /// Vue：SFC 绝对路径（dev 下 __file 即绝对路径），同样无需反解。</summary>
    [JsonPropertyName("f")] public string? SourceFile { get; set; }
    /// <summary>React 19+：转译模块 URL（如 http://localhost:5173/src/App.jsx），
    /// 行列是**产物**行列，宿主拉 dev server 的内嵌 sourcemap 反解。Vue 恒为空。</summary>
    [JsonPropertyName("u")] public string? ModuleUrl { get; set; }
    /// <summary>产物/源码行号（1-based；含义随 SourceFile/ModuleUrl 哪个非空而定）。Vue 恒为 0。</summary>
    [JsonPropertyName("l")] public int Line { get; set; }
    /// <summary>产物/源码列号（1-based）。Vue 恒为 0。</summary>
    [JsonPropertyName("c")] public int Col { get; set; }

    // ---- 宿主反解结果（SourceMapResolver 填充；不参与 JSON 序列化）----
    /// <summary>反解出的源文件绝对路径；反解失败或不需要反解时为 null。</summary>
    [JsonIgnore] public string? ResolvedFile { get; set; }
    [JsonIgnore] public int ResolvedLine { get; set; }
    [JsonIgnore] public int ResolvedCol { get; set; }
    /// <summary>有可回写的源码定位（React18 直出成功 / React19 反解成功 / Vue SFC 文件在盘上）。</summary>
    [JsonIgnore] public bool Resolved => ResolvedFile != null;

    public bool IsVue => string.Equals(Kind, "vue", StringComparison.OrdinalIgnoreCase);

    /// <summary>面板/树显示用：组件名 + 文件:行（文件只取文件名，完整路径在提示里给）。</summary>
    [JsonIgnore] public string SourceLabel
    {
        get
        {
            var file = ResolvedFile ?? SourceFile;
            var line = ResolvedFile != null ? ResolvedLine : Line;
            string filePart = file == null ? "" : System.IO.Path.GetFileName(file) + (IsVue ? "" : ":" + line);
            if (!string.IsNullOrEmpty(ComponentName) && !string.IsNullOrEmpty(filePart))
                return ComponentName + " · " + filePart;
            return ComponentName is { Length: > 0 } ? ComponentName : filePart;
        }
    }
}

/// <summary>整页枚举快照（probe.js enum() 的返回）。</summary>
public class WebDomSnapshot
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("tree")] public WebNode? Tree { get; set; }
    /// <summary>当前页面在工程内的相对路径（如 index.html），回写定位用。</summary>
    [JsonPropertyName("page")] public string Page { get; set; } = "index.html";
    /// <summary>节点数超上限被截断（probe.js MAX_NODES），树不完整。</summary>
    [JsonPropertyName("truncated")] public bool Truncated { get; set; }
}

/// <summary>probe.js 推送的小事件（拾取/状态/日志）。</summary>
public class WebEvent
{
    [JsonPropertyName("t")] public string Type { get; set; } = "";
    [JsonPropertyName("p")] public string? Path { get; set; }
    [JsonPropertyName("on")] public bool? On { get; set; }
    [JsonPropertyName("m")] public string? Message { get; set; }
}
