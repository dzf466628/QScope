// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.Json.Serialization;

namespace QScope.Arch.Html;

/// <summary>
/// 轻量 HTML 定位器：把手写静态工程（格式良好）的 HTML 源码解析成元素结构，
/// 按与 probe.js 相同的 CSS 路径（body > tag:nth-of-type(n) ...）定位元素，
/// 并提供「style 属性范围」「直接文本范围」查询，供源码回写使用。
///
/// 设计取舍：不引入完整 HTML 解析器——CDP 无法给出「新增内联样式」和「文本节点」
/// 的源码位置，两套机制反而更复杂。文本级定位器 + 差异预览 + 写前校验的组合
/// 与 PyQt 版回写的方法论一致，且可自动化测试。
/// 局限：对压缩/脚本生成的 HTML 可能定位失败——此时交由上层给用户明确提示。
/// 本类只依赖 System（不依赖 WPF），便于测试项目直接链接。
/// </summary>
public static class HtmlLocator
{
    public sealed class Element
    {
        public string Tag = "";
        public int TagNameStart;   // 标签名首字符下标（'&lt;' 的下一字符）
        public int OpenEnd;        // 开标签 '&gt;' 的下标
        public int ContentStart;   // 开标签之后的内容起点
        public int ContentEnd;     // 闭标签 '&lt;' 的下标；自闭合/void 时等于 ContentStart
        public int CloseEnd;       // 闭标签 '&gt;' 下标；自闭合/void 时等于 OpenEnd
        public bool SelfClosed;
        public string Id = "";
        public string ClassAttr = "";
        public string RelAttr = "";
        public string HrefAttr = "";
        public string CharsetAttr = "";
        public string HttpEquivAttr = "";
        public string ContentAttr = "";
        public List<Element> Children = new();

        public int OpenStart => TagNameStart - 1;                    // '<' 的下标
        public bool HasContent => ContentEnd > ContentStart;
    }

    public sealed record ElementIdentity(
        [property: JsonPropertyName("t")] string Tag,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("c")] string Class);

    // void 元素（HTML5 定义，写不写 '/' 都一样，无内容无闭标签）
    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr",
    };

    // 内容按原文处理、不解析内部标签的原始文本元素
    private static readonly HashSet<string> RawTextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "title", "textarea",
    };

    /// <summary>解析 HTML，返回文档中的顶层元素（通常含 html/head/body 与注释外的根元素）。</summary>
    public static List<Element> Parse(string html)
    {
        var roots = new List<Element>();
        var stack = new Stack<Element>();
        int i = 0;
        int n = html.Length;

        while (i < n)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0) break;

            // 注释 / DOCTYPE / CDATA / 处理指令
            if (StartsWith(html, lt, "<!--"))
            {
                int end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            if (lt + 1 < n && (html[lt + 1] == '!' || html[lt + 1] == '?'))
            {
                int end = html.IndexOf('>', lt + 2);
                i = end < 0 ? n : end + 1;
                continue;
            }

            // 闭标签
            if (lt + 1 < n && html[lt + 1] == '/')
            {
                int nameEnd = ScanName(html, lt + 2);
                string closeTag = html.Substring(lt + 2, nameEnd - (lt + 2));
                int gt = html.IndexOf('>', nameEnd);
                if (gt < 0) break;
                PopTo(stack, closeTag, lt, gt);
                i = gt + 1;
                continue;
            }

            // 开标签
            int tNameStart = lt + 1;
            int tNameEnd = ScanName(html, tNameStart);
            if (tNameEnd == tNameStart) { i = lt + 1; continue; } // '<' 后不是标签名，跳过
            string tag = html.Substring(tNameStart, tNameEnd - tNameStart);

            int openGt = FindOpenTagEnd(html, tNameEnd);
            if (openGt < 0) { i = n; break; }
            // 属性区里的引号内 '>' 已被 FindOpenTagEnd 跳过；openGt 是真正的 '>'

            bool selfClosed = openGt > 0 && html[openGt - 1] == '/';
            bool isVoid = VoidTags.Contains(tag);

            var el = new Element
            {
                Tag = tag,
                TagNameStart = tNameStart,
                OpenEnd = openGt,
                SelfClosed = selfClosed || isVoid,
            };
            var attrs = ReadAttributes(html, tNameEnd, openGt);
            el.Id = attrs.GetValueOrDefault("id", "");
            el.ClassAttr = attrs.GetValueOrDefault("class", "");
            el.RelAttr = attrs.GetValueOrDefault("rel", "");
            el.HrefAttr = attrs.GetValueOrDefault("href", "");
            el.CharsetAttr = attrs.GetValueOrDefault("charset", "");
            el.HttpEquivAttr = attrs.GetValueOrDefault("http-equiv", "");
            el.ContentAttr = attrs.GetValueOrDefault("content", "");

            if (stack.Count > 0) stack.Peek().Children.Add(el);
            else roots.Add(el);

            if (el.SelfClosed)
            {
                el.ContentStart = openGt + 1;
                el.ContentEnd = openGt + 1;
                el.CloseEnd = openGt;
                i = openGt + 1;
                continue;
            }

            el.ContentStart = openGt + 1;

            if (RawTextTags.Contains(tag))
            {
                // script/style：找到对应闭标签整体跳过
                int closeStart = IndexOfCloseTag(html, tag, el.ContentStart);
                if (closeStart < 0)
                {
                    el.ContentEnd = n;
                    el.CloseEnd = n;
                    i = n;
                    break;
                }
                el.ContentEnd = closeStart;
                int closeGt = html.IndexOf('>', closeStart);
                el.CloseEnd = closeGt < 0 ? n : closeGt;
                i = el.CloseEnd + 1;
                continue;
            }

            stack.Push(el);
            i = openGt + 1;
        }

        // 未闭合元素：内容延伸到文末
        while (stack.Count > 0)
        {
            var el = stack.Pop();
            el.ContentEnd = n;
            el.CloseEnd = n;
        }
        return roots;
    }

    /// <summary>按 CSS 路径定位（与 probe.js cssPath 生成的路径同构）。</summary>
    public static Element? FindByPath(List<Element> roots, string cssPath)
        => FindByPath(roots, cssPath, null);

    /// <summary>按 CSS/元素身份路径找回源码行号（1 起）；定位不到返回 null。</summary>
    public static int? FindLine(string html, string cssPath,
        IReadOnlyList<ElementIdentity>? identityPath = null)
    {
        var roots = Parse(html);
        var el = FindByPath(roots, cssPath, identityPath);
        if (el == null) return null;
        int line = 1;
        for (int i = 0; i < el.TagNameStart && i < html.Length; i++)
            if (html[i] == '\n') line++;
        return line;
    }

    public static Element? FindByPath(List<Element> roots, string cssPath,
        IReadOnlyList<ElementIdentity>? identityPath)
    {
        if (string.IsNullOrWhiteSpace(cssPath)) return null;
        var segments = cssPath.Split('>', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0) return null;
        if (!segments[0].Equals("body", StringComparison.OrdinalIgnoreCase) &&
            !segments[0].Equals("html", StringComparison.OrdinalIgnoreCase))
            return null;

        Element? current = segments[0].Equals("html", StringComparison.OrdinalIgnoreCase)
            ? FindDescendant(roots, "html", 1)
            : FindDescendant(roots, "body", 1) ?? FindDescendant(roots, "body", -1);
        if (current == null) return null;
        var route = new List<Element> { current };

        for (int i = 1; i < segments.Length; i++)
        {
            var (tag, nth) = ParseSegment(segments[i]);
            current = SelectChild(current, tag, nth);
            if (current == null) return null;
            route.Add(current);
        }

        if (identityPath != null)
        {
            if (identityPath.Count != route.Count) return null;
            for (int i = 0; i < route.Count; i++)
            {
                var actual = route[i];
                var expected = identityPath[i];
                if (!string.Equals(actual.Tag, expected.Tag, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(actual.Id, expected.Id, StringComparison.Ordinal) ||
                    !string.Equals(actual.ClassAttr, expected.Class, StringComparison.Ordinal))
                    return null;
            }
        }
        return current;
    }

    public static List<string> FindStylesheetLinks(List<Element> roots)
    {
        var links = new List<string>();
        void Walk(IEnumerable<Element> elements)
        {
            foreach (var el in elements)
            {
                var relTokens = el.RelAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (el.Tag.Equals("link", StringComparison.OrdinalIgnoreCase) &&
                    relTokens.Contains("stylesheet", StringComparer.OrdinalIgnoreCase) &&
                    !relTokens.Contains("alternate", StringComparer.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(el.HrefAttr))
                    links.Add(el.HrefAttr);
                Walk(el.Children);
            }
        }
        Walk(roots);
        return links;
    }


    /// <summary>返回元素 style 属性「值」的范围（不含引号）。找不到返回 null。</summary>
    public static (int start, int end)? FindStyleValueRange(string html, Element el)
        => FindAttrValueRange(html, el, "style");

    public static char FindAttrQuote(string html, Element el, string attrName)
    {
        var range = FindAttrValueRange(html, el, attrName);
        if (range == null || range.Value.start == 0) return '\0';
        char before = html[range.Value.start - 1];
        return before is '"' or '\'' ? before : '\0';
    }

    /// <summary>在元素的直接内容里找第一个非空白纯文本片段（跳过子元素标签）。</summary>
    public static (int start, int end)? FindFirstTextRange(string html, Element el)
    {
        if (!el.HasContent) return null;
        int i = el.ContentStart;
        int limit = el.ContentEnd;
        while (i < limit)
        {
            int lt = html.IndexOf('<', i);
            if (lt < 0 || lt >= limit)
            {
                // 剩余全为文本
                var (s, e) = TrimRange(html, i, limit);
                return s < e ? (s, e) : null;
            }
            if (lt > i)
            {
                var (s, e) = TrimRange(html, i, lt);
                if (s < e) return (s, e);
            }
            // 跳过注释块（内容里的 '<' 不是标签）
            if (StartsWith(html, lt, "<!--"))
            {
                int end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                i = end < 0 ? limit : end + 3;
                continue;
            }
            // 跳过子元素（含嵌套）
            int gt = html.IndexOf('>', lt);
            if (gt < 0 || gt >= limit) return null;
            // 该子元素可能带嵌套内容：用解析结果找不到就保守向后扫描
            i = gt + 1;
            // 若这是开标签（非闭、非自闭合），跳到其匹配闭标签
            if (lt + 1 < html.Length && html[lt + 1] != '/' && !html[lt + 1].ToString().Equals("!", StringComparison.Ordinal))
            {
                int nameEnd = ScanName(html, lt + 1);
                string childTag = html.Substring(lt + 1, nameEnd - (lt + 1));
                if (childTag.Length > 0 && !VoidTags.Contains(childTag) && !(gt > 0 && html[gt - 1] == '/'))
                {
                    int closeStart = IndexOfCloseTag(html, childTag, gt + 1);
                    if (closeStart >= 0 && closeStart < limit)
                    {
                        int closeGt = html.IndexOf('>', closeStart);
                        i = closeGt < 0 ? limit : closeGt + 1;
                    }
                }
            }
        }
        return null;
    }

    // ---------------- 内部工具 ----------------

    private static bool StartsWith(string s, int idx, string token)
        => idx + token.Length <= s.Length && string.CompareOrdinal(s, idx, token, 0, token.Length) == 0;

    private static int ScanName(string s, int i)
    {
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '-' || s[i] == ':' || s[i] == '_'))
            i++;
        return i;
    }

    /// <summary>找到开标签的 '&gt;'（跳过引号内的内容）。</summary>
    private static int FindOpenTagEnd(string s, int i)
    {
        char quote = '\0';
        while (i < s.Length)
        {
            char c = s[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
            i++;
        }
        return -1;
    }

    private static Dictionary<string, string> ReadAttributes(string html, int attrStart, int openEnd)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = attrStart;
        while (i < openEnd)
        {
            while (i < openEnd && char.IsWhiteSpace(html[i])) i++;
            int nameStart = i;
            while (i < openEnd && html[i] != '=' && !char.IsWhiteSpace(html[i]) && html[i] != '/') i++;
            if (i == nameStart) { i++; continue; }
            string name = html.Substring(nameStart, i - nameStart);
            while (i < openEnd && char.IsWhiteSpace(html[i])) i++;
            if (i >= openEnd || html[i] != '=') continue;
            i++;
            while (i < openEnd && char.IsWhiteSpace(html[i])) i++;
            string value;
            if (i < openEnd && (html[i] == '"' || html[i] == '\''))
            {
                char q = html[i++];
                int vs = i;
                while (i < openEnd && html[i] != q) i++;
                value = html.Substring(vs, i - vs);
                if (i < openEnd) i++;
            }
            else
            {
                int vs = i;
                while (i < openEnd && !char.IsWhiteSpace(html[i]) && html[i] != '>') i++;
                value = html.Substring(vs, i - vs);
            }
            attrs.TryAdd(name, System.Net.WebUtility.HtmlDecode(value));
        }
        return attrs;
    }

    /// <summary>返回属性值的范围（不含引号；无引号时为裸值范围）。</summary>
    public static (int start, int end)? FindAttrValueRange(string html, Element el, string attrName)
    {
        int i = ScanName(html, el.TagNameStart);
        int openEnd = el.OpenEnd;
        while (i < openEnd)
        {
            while (i < openEnd && char.IsWhiteSpace(html[i])) i++;
            int nameStart = i;
            while (i < openEnd && html[i] != '=' && !char.IsWhiteSpace(html[i])) i++;
            string name = html.Substring(nameStart, i - nameStart);
            if (i >= openEnd || html[i] != '=')
            {
                if (name.Length == 0 && i >= openEnd) break;
                continue;
            }
            i++;
            while (i < openEnd && char.IsWhiteSpace(html[i])) i++;
            if (i < openEnd && (html[i] == '"' || html[i] == '\''))
            {
                char q = html[i];
                int vs = ++i;
                while (i < openEnd && html[i] != q) i++;
                int ve = i;
                if (name.Equals(attrName, StringComparison.OrdinalIgnoreCase)) return (vs, ve);
                if (i < openEnd) i++;
            }
            else
            {
                int vs = i;
                while (i < openEnd && !char.IsWhiteSpace(html[i])) i++;
                if (name.Equals(attrName, StringComparison.OrdinalIgnoreCase)) return (vs, i);
            }
        }
        return null;
    }

    private static void PopTo(Stack<Element> stack, string tag, int closeStart, int closeEnd)
    {
        // 容错：向上找匹配的 tag；找不到则忽略该闭标签
        var temp = new List<Element>();
        while (stack.Count > 0)
        {
            var top = stack.Pop();
            if (top.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase))
            {
                top.ContentEnd = closeStart;
                top.CloseEnd = closeEnd;
                return;
            }
            temp.Add(top);
        }
        // 没找到：按原栈序恢复（倒序 push，保证 temp[0] 回到栈顶）
        for (int i = temp.Count - 1; i >= 0; i--) stack.Push(temp[i]);
    }

    private static int IndexOfCloseTag(string html, string tag, int from)
    {
        string token = "</" + tag;
        int i = from;
        while (i < html.Length)
        {
            int idx = html.IndexOf(token, i, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return -1;
            int after = idx + token.Length;
            if (after >= html.Length || !char.IsLetterOrDigit(html[after])) return idx;
            i = idx + 1;
        }
        return -1;
    }

    private static Element? FindDescendant(List<Element> roots, string tag, int nth)
    {
        var matches = new List<Element>();
        void Walk(IEnumerable<Element> list)
        {
            foreach (var e in list)
            {
                if (e.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)) matches.Add(e);
                Walk(e.Children);
            }
        }
        Walk(roots);
        if (matches.Count == 0) return null;
        if (nth <= 0) return matches[0];
        return nth <= matches.Count ? matches[nth - 1] : null;
    }

    private static (string tag, int nth) ParseSegment(string seg)
    {
        int idx = seg.IndexOf(":nth-of-type(", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return (seg.Trim(), 1);
        string tag = seg[..idx].Trim();
        string numPart = seg[(idx + 13)..].TrimEnd(')').Trim();
        return int.TryParse(numPart, out int nth) ? (tag, nth) : (tag, 1);
    }

    private static Element? SelectChild(Element parent, string tag, int nth)
    {
        if (nth < 1) return null;
        var matches = parent.Children
            .Where(c => c.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0) return null;
        return nth <= matches.Count ? matches[nth - 1] : null;
    }

    private static (int start, int end) TrimRange(string s, int start, int end)
    {
        while (start < end && char.IsWhiteSpace(s[start])) start++;
        while (end > start && char.IsWhiteSpace(s[end - 1])) end--;
        return (start, end);
    }
}
