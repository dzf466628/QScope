// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;

namespace QScope.Arch.Html;

/// <summary>
/// 轻量 CSS 规则解析与匹配器：把工程内的 .css 文件解析成规则列表，
/// 用与 HtmlLocator 相同的元素树模拟选择器命中，供「CSS 文件回写」做安全判定。
///
/// 安全策略（刻意保守）：
///  - 只有当某属性恰好存在一条「可判定选择器、命中目标元素、且全文档只命中这一个元素」
///    的规则时，才把新值写进该规则——避免改一个卡片却动了共享同一类的所有元素；
///  - 含组合器（&gt; + ~）、伪类/伪元素、@keyframes 百分比等无法安全判定的选择器
///    一律视为不可命中，上层自动回退为 HTML 内联 style；
///  - 不做优先级（specificity）计算：同一元素若有多条规则声明同一属性，同样回退内联。
/// 本类只负责解析/匹配/定位声明区间，编辑组装与落盘由 WebPatcher 完成。
/// </summary>
public static class CssPatcher
{
    public sealed class CssDeclaration
    {
        public string Prop = "";
        public string Value = "";
        public int ValueStart;   // 值在文件中的区间（替换用）
        public int ValueEnd;
    }

    public sealed class CssRule
    {
        public string File = "";            // 绝对路径
        public string SelectorText = "";    // 选择器原文
        public int BlockStart;              // '{' 之后（声明区起点）
        public int BlockEnd;                // '}' 下标（声明区终点，不含）
        public List<CssDeclaration> Decls = new();
        public bool Selectable;             // 选择器可安全判定
        public bool Wildcard;               // 含 * 通配段（reset 类规则，禁止作为写入目标）
        private SelectorPart[][]? _compiled;

        /// <summary>
        /// 判断规则是否命中祖先链 chain（chain[0] 为文档根、末位为目标元素）。
        /// 任一复合选择器以「链尾元素 + 若干祖先」完整命中即视为命中。
        /// </summary>
        public bool Matches(CssSelectorEngine engine, List<HtmlLocator.Element> chain)
        {
            if (!Selectable || chain.Count == 0) return false;
            _compiled ??= SelectorText.Split(',')
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Select(engine.Compile)
                .ToArray();
            var target = chain[^1];
            foreach (var seq in _compiled)
            {
                if (seq.Length == 0) continue;
                if (!CssSelectorEngine.MatchPart(target, seq[^1])) continue;
                // 剩余段依次向祖先匹配（后代语义：允许隔代）
                int idx = seq.Length - 2;
                int chainIdx = chain.Count - 2;
                while (idx >= 0 && chainIdx >= 0)
                {
                    if (CssSelectorEngine.MatchPart(chain[chainIdx], seq[idx])) idx--;
                    chainIdx--;
                }
                if (idx < 0) return true;
            }
            return false;
        }
    }

    // ---------------- 解析 ----------------

    public static List<string> FindImports(string css)
    {
        var imports = new List<string>();
        int i = 0;
        int braceDepth = 0;
        bool afterRule = false;
        while (i < css.Length)
        {
            if (css[i] == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int close = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? css.Length : close + 2;
                continue;
            }
            if (css[i] is '\'' or '"')
            {
                char quote = css[i++];
                while (i < css.Length)
                {
                    if (css[i] == '\\') { i += Math.Min(2, css.Length - i); continue; }
                    if (css[i++] == quote) break;
                }
                continue;
            }
            if (css[i] == '{') { if (braceDepth == 0) afterRule = true; braceDepth++; i++; continue; }
            if (css[i] == '}') { braceDepth = Math.Max(0, braceDepth - 1); i++; continue; }
            if (braceDepth != 0 || afterRule || css[i] != '@' || i + 7 > css.Length ||
                !css.AsSpan(i + 1, 6).Equals("import", StringComparison.OrdinalIgnoreCase) ||
                (i + 7 < css.Length && (char.IsLetterOrDigit(css[i + 7]) || css[i + 7] == '-')))
            {
                i++;
                continue;
            }

            int j = i + 7;
            while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
            string? value = null;
            int end = j;
            if (j < css.Length && css[j] is '\'' or '"')
            {
                char quote = css[j++];
                int start = j;
                while (j < css.Length && css[j] != quote && css[j] != '\\') j++;
                if (j < css.Length && css[j] == quote) { value = css[start..j]; end = j + 1; }
            }
            else if (j + 3 <= css.Length && css.AsSpan(j, 3).Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                j += 3;
                while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                if (j < css.Length && css[j] == '(')
                {
                    j++;
                    while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                    if (j < css.Length && css[j] is '\'' or '"')
                    {
                        char quote = css[j++];
                        int start = j;
                        while (j < css.Length && css[j] != quote && css[j] != '\\') j++;
                        if (j < css.Length && css[j] == quote)
                        {
                            value = css[start..j];
                            j++;
                            while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                            if (j < css.Length && css[j] == ')') end = j + 1;
                            else value = null;
                        }
                    }
                    else
                    {
                        int start = j;
                        while (j < css.Length && css[j] != ')' && !char.IsWhiteSpace(css[j]) && css[j] != '\\') j++;
                        if (j > start)
                        {
                            value = css[start..j];
                            while (j < css.Length && char.IsWhiteSpace(css[j])) j++;
                            if (j < css.Length && css[j] == ')') end = j + 1;
                            else value = null;
                        }
                    }
                }
            }
            if (!string.IsNullOrEmpty(value)) imports.Add(value);
            i = Math.Max(end, i + 1);
        }
        return imports;
    }

    /// <summary>解析 CSS 文本为规则列表（支持顶层与 @media/@supports 嵌套块内的规则）。</summary>
    public static List<CssRule> Parse(string css, string file)
    {
        var rules = new List<CssRule>();
        int i = 0;
        int n = css.Length;
        // 大括号深度：>0 表示处于 @media 等容器块内，内部仍按普通规则解析
        while (i < n)
        {
            SkipTrivia(css, ref i);
            if (i >= n) break;
            char c = css[i];
            if (c == '}') { i++; continue; }             // 容器块闭合
            if (c == '@')
            {
                // @ 容器（media/supports）递入其块；其余 @ 规则整体跳过。
                // 关键：@charset/@import/@layer 这类**没有花括号**的 at-rule 只到 ';' 为止，
                // 若一律按「下一个 '{' 起算」，就会把紧随其后的第一条规则整块吃掉
                //（CSS 文件以 @charset 开头是常见写法）。
                var (atEnd, atIsBrace) = FindAtRuleEnd(css, i);
                if (atEnd < 0) break;                       // 文件在此结束
                if (!atIsBrace) { i = atEnd + 1; continue; } // 整条 at-rule 到 ';'
                int brace = atEnd;
                string atName = ReadAtName(css, i);
                int close = FindMatchingBrace(css, brace);
                if (atName is "media" or "supports")
                {
                    i = brace + 1;
                    // 解析容器内规则：临时把 i 推进到块内，由主循环自然处理
                    int end = close < 0 ? n : close;
                    ParseInner(css, i, end, file, rules);
                    i = end;
                    continue;
                }
                i = close < 0 ? n : close + 1;
                continue;
            }

            int selStart = i;
            int brace2 = css.IndexOf('{', i);
            if (brace2 < 0) break;
            string selector = css.Substring(selStart, brace2 - selStart).Trim();
            int close2 = FindMatchingBrace(css, brace2);
            if (close2 < 0) { i = n; break; }
            rules.Add(MakeRule(css, selector, brace2, close2, file));
            i = close2 + 1;
        }
        return rules;
    }

    private static void ParseInner(string css, int start, int end, string file, List<CssRule> rules)
    {
        int i = start;
        while (i < end)
        {
            SkipTrivia(css, ref i);
            if (i >= end) break;
            if (css[i] == '}') { i++; continue; }
            int brace = css.IndexOf('{', i);
            if (brace < 0 || brace >= end) break;
            string selector = css.Substring(i, brace - i).Trim();
            int close = FindMatchingBrace(css, brace);
            if (close < 0) break;
            if (close < end)
                rules.Add(MakeRule(css, selector, brace, close, file));
            i = Math.Min(close + 1, end);
        }
    }

    private static CssRule MakeRule(string css, string selector, int openBrace, int closeBrace, string file)
    {
        var rule = new CssRule
        {
            File = file,
            SelectorText = selector,
            BlockStart = openBrace + 1,
            BlockEnd = closeBrace,
            Selectable = IsSelectable(selector),
            Wildcard = IsWildcard(selector),
        };
        // 声明解析（跳过注释；按 ';' 分隔，属性:值）
        int i = rule.BlockStart;
        while (i < closeBrace)
        {
            SkipTrivia(css, ref i, stopAt: closeBrace);
            if (i >= closeBrace) break;
            int colon = css.IndexOf(':', i);
            if (colon < 0 || colon >= closeBrace) break;
            string prop = css.Substring(i, colon - i).Trim().ToLowerInvariant();
            if (prop.Length == 0) { i = colon + 1; continue; }
            int semi = NextSemiOutsideParens(css, colon + 1, closeBrace);
            int vEnd = (semi < 0 ? closeBrace : semi);
            int vs = colon + 1, ve = vEnd;
            TrimRange(css, ref vs, ref ve);
            if (vs < ve)
            {
                rule.Decls.Add(new CssDeclaration
                {
                    Prop = prop,
                    Value = css.Substring(vs, ve - vs),
                    ValueStart = vs,
                    ValueEnd = ve,
                });
            }
            i = semi < 0 ? closeBrace : semi + 1;
        }
        return rule;
    }

    /// <summary>是否含 * 通配段（如 "* { box-sizing }"）：命中一切元素，禁止作为回写目标。</summary>
    private static bool IsWildcard(string selector)
        => selector.Split(',').Any(s => s.Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("*"));

    private static string ReadAtName(string css, int at)
    {
        int i = at + 1;
        while (i < css.Length && (char.IsLetterOrDigit(css[i]) || css[i] == '-')) i++;
        return css.Substring(at + 1, i - at - 1).ToLowerInvariant();
    }

    /// <summary>
    /// 从 at-rule 起点向后找第一个「不在引号内、不在注释内」的 ';' 或 '{'。
    /// 返回 (下标, 是否为 '{')；找不到返回 (-1, false)。
    /// 必须跳过引号/注释，否则 @import url("a;b.css") 里的 ';' 会被误当规则结束。
    /// </summary>
    private static (int index, bool isBrace) FindAtRuleEnd(string css, int from)
    {
        char quote = '\0';
        for (int i = from; i < css.Length; i++)
        {
            char c = css[i];
            if (quote != '\0')
            {
                if (c == '\\') { i++; continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            if (c == '"' || c == '\'') { quote = c; continue; }
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return (-1, false);
                i = end + 1;
                continue;
            }
            if (c == ';') return (i, false);
            if (c == '{') return (i, true);
        }
        return (-1, false);
    }

    private static void SkipTrivia(string css, ref int i, int stopAt = int.MaxValue)
    {
        int n = css.Length;
        while (i < n && i < stopAt)
        {
            char c = css[i];
            if (c == '/' && i + 1 < n && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            break;
        }
    }

    private static int NextSemiOutsideParens(string css, int from, int limit)
    {
        int depth = 0;
        for (int i = from; i < limit; i++)
        {
            char c = css[i];
            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
            else if (c == ';' && depth == 0) return i;
        }
        return -1;
    }

    private static void TrimRange(string s, ref int start, ref int end)
    {
        while (start < end && char.IsWhiteSpace(s[start])) start++;
        while (end > start && char.IsWhiteSpace(s[end - 1])) end--;
    }

    /// <summary>
    /// 找与 openBrace 配对的 '}'。**必须跳过注释与字符串**。
    ///
    /// 手写 CSS 里 `/* 旧写法： } */`、`content: "}"`、`url("data:...{...}")` 都很常见。
    /// 按字符硬数括号时，注释里的第一个 '}' 就会被当成规则块结尾：
    /// 后续往这条规则里写声明会插进注释中间（改动静默失效，用户以为保存成功），
    /// 解析指针还会落在注释尾巴上，把后面的规则误读成一条，导出区间全部错位。
    /// </summary>
    private static int FindMatchingBrace(string css, int openBrace)
    {
        int depth = 0;
        for (int i = openBrace; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return -1;      // 注释未闭合：结构不可信，让上层回退到内联
                i = end + 1;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                i = SkipString(css, i);
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    /// <summary>跳过从 quoteAt 开始的字符串，返回闭引号下标（未闭合则返回文末）。</summary>
    private static int SkipString(string css, int quoteAt)
    {
        char q = css[quoteAt];
        for (int i = quoteAt + 1; i < css.Length; i++)
        {
            if (css[i] == '\\') { i++; continue; }   // 转义：跳过下一个字符
            if (css[i] == q) return i;
        }
        return Math.Max(quoteAt, css.Length - 1);
    }

    /// <summary>
    /// 回写后的 CSS 结构校验 —— 这是 CSS 侧那道「ast.parse」。
    ///
    /// 没有它，区间算错（规则块被切开、声明插到块外）会写出语法上还"像"CSS、
    /// 实际已经不生效的文件：不报错、不崩，只是样式悄悄坏掉，比直接失败更难查。
    /// 判据刻意宽松，只保证「不比原文更糟」：
    ///   · 括号数量差值与原文一致（原文本身残缺的手写文件不会被误杀）；
    ///   · 原文配平时，扫描过程中深度不得为负（= 没有凭空多出 '}'）。
    /// </summary>
    public static (bool Ok, string Reason) ValidateStructure(string css, string? original = null)
    {
        var (min, open, close) = ScanBraces(css);
        int delta = open - close;
        int origDelta = 0;
        if (!string.IsNullOrEmpty(original))
        {
            var (_, oOpen, oClose) = ScanBraces(original);
            origDelta = oOpen - oClose;
        }
        if (delta != origDelta)
            return (false, $"大括号数量变了（原文 {origDelta:+#;-#;0}，回写后 {delta:+#;-#;0}），规则块可能被切开");
        if (delta == 0 && min < 0)
            return (false, "出现了多余的 '}'，规则块边界算错");
        return (true, "");
    }

    /// <summary>扫描括号：跳过注释与字符串，返回 (最小深度, '{' 数, '}' 数)。</summary>
    private static (int Min, int Open, int Close) ScanBraces(string css)
    {
        int depth = 0, min = 0, open = 0, close = 0;
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? css.Length : end + 1;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                i = SkipString(css, i);
                continue;
            }
            if (c == '{') { open++; depth++; }
            else if (c == '}')
            {
                close++;
                depth--;
                if (depth < min) min = depth;
            }
        }
        return (min, open, close);
    }

    /// <summary>选择器是否可安全判定：不含组合器/伪类/属性选择器/通配注入等。</summary>
    private static bool IsSelectable(string selector)
    {
        foreach (var raw in selector.Split(','))
        {
            // 统一空白为空格，便于按空格拆后代段
            var part = string.Concat(raw.Select(ch => char.IsWhiteSpace(ch) ? ' ' : ch)).Trim();
            if (part.Length == 0) return false;
            if (part.Contains('>') || part.Contains('+') || part.Contains('~')) return false;
            if (part.Contains('[') || part.Contains(':')) return false;   // 属性选择器/伪类/伪元素
            foreach (var simple in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (simple.Length == 0) return false;
                if (!(simple[0] == '.' || simple[0] == '#' || char.IsAsciiLetter(simple[0]) || simple == "*"))
                    return false; // %（keyframes）、& 等一律不可判定
            }
        }
        return true;
    }

    // ---------------- 选择器匹配 ----------------

    /// <summary>简单选择器：tag / #id / .class（可叠加，如 button.primary）。</summary>
    public sealed class SelectorPart
    {
        public string? Tag;         // null = 任意（*）
        public string? Id;
        public List<string> Classes = new();
    }

    public sealed class CssSelectorEngine
    {
        public SelectorPart[] Compile(string compoundSelector)
        {
            var seq = new List<SelectorPart>();
            foreach (var simple in compoundSelector.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = new SelectorPart();
                int i = 0;
                if (simple[0] == '*') { i = 1; p.Tag = null; }
                else if (char.IsAsciiLetter(simple[0]))
                {
                    while (i < simple.Length && (char.IsAsciiLetterOrDigit(simple[i]) || simple[i] == '-')) i++;
                    p.Tag = simple[..i].ToLowerInvariant();
                }
                while (i < simple.Length)
                {
                    if (simple[i] == '#')
                    {
                        int s = ++i;
                        while (i < simple.Length && (char.IsAsciiLetterOrDigit(simple[i]) || simple[i] == '-' || simple[i] == '_')) i++;
                        p.Id = simple[s..i];
                    }
                    else if (simple[i] == '.')
                    {
                        int s = ++i;
                        while (i < simple.Length && (char.IsAsciiLetterOrDigit(simple[i]) || simple[i] == '-' || simple[i] == '_')) i++;
                        if (i > s) p.Classes.Add(simple[s..i]);
                    }
                    else break; // 无法识别的字符：停止（IsSelectable 已拦截大部分）
                }
                seq.Add(p);
            }
            return seq.ToArray();
        }

        public static bool MatchPart(HtmlLocator.Element el, SelectorPart p)
        {
            if (p.Tag != null && !string.Equals(p.Tag, el.Tag, StringComparison.OrdinalIgnoreCase)) return false;
            if (p.Id != null && !string.Equals(p.Id, el.Id, StringComparison.Ordinal)) return false;
            if (p.Classes.Count > 0)
            {
                var classes = el.ClassAttr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var need in p.Classes)
                    if (!classes.Contains(need, StringComparer.Ordinal)) return false;
            }
            return true;
        }
    }

    /// <summary>找出元素到文档根的祖先链（chain[0]=根、末位=元素本身）；不在树中返回 null。</summary>
    public static List<HtmlLocator.Element>? BuildChain(List<HtmlLocator.Element> roots, HtmlLocator.Element target)
    {
        List<HtmlLocator.Element>? chain = null;
        void Walk(HtmlLocator.Element cur, List<HtmlLocator.Element> path)
        {
            path.Add(cur);
            if (chain == null && ReferenceEquals(cur, target)) chain = new List<HtmlLocator.Element>(path);
            if (chain == null)
                foreach (var c in cur.Children)
                {
                    Walk(c, path);
                    if (chain != null) return;
                }
            path.RemoveAt(path.Count - 1);
        }
        var stack = new List<HtmlLocator.Element>();
        foreach (var r in roots)
        {
            Walk(r, stack);
            if (chain != null) break;
        }
        return chain;
    }

    /// <summary>
    /// 为「元素 el 的属性 prop」寻找唯一可安全写入的规则。
    /// 安全语义：可判定选择器中恰好一条规则命中该元素，且全文档只有这一个元素命中它。
    /// （不要求规则已声明该属性：同规则内追加的声明在层叠中覆盖块内简写，
    /// 命中唯一保证不会误伤其他元素。）返回 null 表示没有安全目标，上层回退 HTML 内联。
    /// </summary>
    public static CssRule? FindUniqueRule(
        IEnumerable<CssRule> rules, CssSelectorEngine engine,
        List<HtmlLocator.Element> docRoots, HtmlLocator.Element el, string prop)
    {
        var chain = BuildChain(docRoots, el);
        if (chain == null) return null;
        CssRule? hit = null;
        foreach (var rule in rules)
        {
            if (rule.Wildcard) continue; // 通配 reset 规则命中一切，永不能作为写入目标
            if (!rule.Matches(engine, chain)) continue;
            // 已有一条候选：多条规则同时命中时无法判定优先级，直接放弃
            if (hit != null) return null;
            hit = rule;
        }
        if (hit == null) return null;
        // 全文档唯一命中才安全：避免「改一个卡片，三个同类卡片都变」
        int matchCount = 0;
        var chainBuf = new List<HtmlLocator.Element>();
        foreach (var root in docRoots) CountMatches(root, hit, engine, chainBuf, ref matchCount);
        return matchCount == 1 ? hit : null;
    }

    private static void CountMatches(HtmlLocator.Element cur, CssRule rule, CssSelectorEngine engine,
        List<HtmlLocator.Element> chain, ref int count)
    {
        // DFS 时沿途维护祖先链，避免对每个元素重建链（O(n²)）
        chain.Add(cur);
        if (rule.Matches(engine, chain)) count++;
        foreach (var c in cur.Children) CountMatches(c, rule, engine, chain, ref count);
        chain.RemoveAt(chain.Count - 1);
    }
}
