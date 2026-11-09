// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace QScope.Arch.Html;

/// <summary>
/// JSX 源码回写器（React 工程模式）：把带 React 定位的改动映射回 .jsx/.tsx 源码。
///
/// 定位来源：probe.js 反查 fiber（React 18 直出源行列；React 19 产物行列经
/// SourceMapResolver 反解），锚点精确到 JSX 标签起点（spike 实测 4/4）。
/// 产出与 WebPatcher 相同的 FilePatch/Edit 结构——差异预览、写前校验（文件未被
/// 外部修改）、原子落盘、备份与改动历史全部复用既有管线，零新机制。
///
/// P1 支持三类（其余明确 Skipped，绝不硬写）：
///  1. 文本：开标签结束后的**同行** JSX 字面文本，或 {"..."} 字符串字面量；
///  2. className / class 属性的静态引号字符串；
///  3. 样式属性：style={{"…"}} 对象字面量里的键替换或末尾插入
///     （CSS 属性名 → camelCase；值只能是字符串字面量或数字）。
/// 不支持的一律 Skipped 并说明原因：动态 className（{expr}）、模板串、表达式文本
/// （{count}）、没有 style 对象的样式改动、跨行文本等。
/// </summary>
public static class JsxPatcher
{
    /// <summary>jsx/tsx 文件扩展名（也含 mdx 之外的主流变体；js 里含 JSX 的工程少见，先不收）。</summary>
    private static bool IsJsxFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".jsx" or ".tsx";
    }

    /// <summary>
    /// 按框架类型分流：react → JSX 文本级回写（BuildReact）；vue → SFC 模板
    /// 特征匹配回写（BuildVue，__file 只有组件级定位，没有元素级行列——元素
    /// 位置靠模板内标签+class+祖先链匹配，全文件唯一命中才写，v-for 重复元素
    /// 因歧义跳过）。两个分支产出同一 FilePatch/Edit 结构，落盘管线共用。
    /// </summary>
    public static void Build(IEnumerable<WebPatcher.Change> changes, string workdir, WebPatcher.PatchResult result)
    {
        var all = changes as IList<WebPatcher.Change> ?? changes.ToList();
        var react = all.Where(c => !string.Equals(c.JsxKind, "vue", StringComparison.OrdinalIgnoreCase)).ToList();
        var vue = all.Where(c => string.Equals(c.JsxKind, "vue", StringComparison.OrdinalIgnoreCase)).ToList();
        if (react.Count > 0) BuildReact(react, workdir, result);
        if (vue.Count > 0) BuildVue(vue, workdir, result);
    }

    /// <summary>
    /// 把带 React 定位的改动补进 patch 结果（FilePatch 加入 result.Files，
    /// 无法安全定位的进 result.Skipped）。与 WebPatcher.Build 在同一出口汇合。
    /// </summary>
    public static void BuildReact(IEnumerable<WebPatcher.Change> changes, string workdir, WebPatcher.PatchResult result)
    {
        var rootFull = Path.GetFullPath(workdir);
        var cssFallback = new List<WebPatcher.Change>();   // style/hover 内联写不了 → CSS 文件通道

        // 按 JSX 文件分组；同文件再按「标签锚点」分组（同元素的多条改动合并处理）
        var byFile = new Dictionary<string, List<WebPatcher.Change>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
        {
            var file = c.JsxResolvedFile;
            if (string.IsNullOrEmpty(file)) continue;
            if (!byFile.TryGetValue(file, out var list)) byFile[file] = list = new();
            list.Add(c);
        }

        foreach (var (file, fileChanges) in byFile)
        {
            if (!IsJsxFile(file))
            {
                Skip(result, fileChanges, $"定位落在 {Path.GetExtension(file)} 文件上，不是 jsx/tsx，已跳过");
                continue;
            }
            if (!IsSafeUnderRoot(rootFull, file))
            {
                Skip(result, fileChanges, "源码位置不在工程目录内，拒绝回写");
                continue;
            }
            string text, enc; bool bom;
            try { (text, enc, bom) = WebPatcher.ReadText(file); }
            catch (Exception ex)
            {
                Skip(result, fileChanges, $"文件读取不安全，已跳过（{ex.Message}）");
                continue;
            }

            var filePatch = new WebPatcher.FilePatch { File = file, Encoding = enc, HasBom = bom, Original = text };
            var lineStarts = ComputeLineStarts(text, out var lines);

            // 按元素锚点分组：同一条 JSX 标签上的多条改动一次定位、一次生成
            var byAnchor = new Dictionary<(int Line, int Col), List<WebPatcher.Change>>();
            foreach (var c in fileChanges)
            {
                var key = (c.JsxResolvedLine, c.JsxResolvedCol);
                if (!byAnchor.TryGetValue(key, out var list)) byAnchor[key] = list = new();
                list.Add(c);
            }

            foreach (var ((line, col), anchorChanges) in byAnchor)
            {
                var tag = LocateTag(text, lines, lineStarts, line, col, anchorChanges[0], result);
                if (tag == null) continue;   // 原因已记入 Skipped
                foreach (var c in anchorChanges)
                {
                    try
                    {
                        if (c.Prop == "text") TryEditText(text, tag.Value, c, filePatch);
                        else if (c.Prop is "class" or "className") TryEditClassName(text, tag.Value, c, filePatch);
                        else if (!c.IsAttribute && c.Prop != "text") TryEditStyle(text, tag.Value, c, filePatch);
                        else if (c.IsAttribute && c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
                            cssFallback.Add(c);   // :hover 表达不了内联 → CSS 文件
                        else Skip(result, c, $"属性 {c.Prop} 在 JSX 模式下暂不支持回写");
                    }
                    catch (SkipException ex)
                    {
                        // 样式改动没有内联可写（无 style 对象等）→ 转 CSS 文件通道；
                        // 不是样式属性的其他原因照常 Skipped
                        if (IsStyleFallbackCandidate(c)) cssFallback.Add(c);
                        else Skip(result, c, ex.Message);
                    }
                    catch (Exception ex)
                    {
                        Skip(result, c, $"回写定位异常，已跳过（{ex.Message}）");
                    }
                }
            }

            if (filePatch.Edits.Count > 0 && NoOverlap(filePatch, result)) result.Files.Add(filePatch);
        }

        if (cssFallback.Count > 0) TryReactCssFallback(cssFallback, workdir, result);
    }

    /// <summary>样式/hover 类改动（可转 CSS 通道），与 class 编辑等普通失败区分开。</summary>
    private static bool IsStyleFallbackCandidate(WebPatcher.Change c)
        => !c.IsAttribute && (c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase)
            || (c.Prop != "text" && c.Prop is not ("class" or "className")));

    // ---------------- 定位 ----------------

    /// <summary>每行在全文中的起始偏移（按 '\n' 计数；行内容含 '\r' 不影响行内索引）。</summary>
    private static int[] ComputeLineStarts(string text, out string[] lines)
    {
        lines = text.Split('\n');
        var starts = new int[lines.Length];
        int acc = 0;
        for (int i = 0; i < lines.Length; i++) { starts[i] = acc; acc += lines[i].Length + 1; }
        return starts;
    }

    private readonly record struct TagRange(int Lt, int Gt, string TagName);

    /// <summary>
    /// 从反解行列定位 JSX 起始标签。反解列应落在 '&lt;' 上（spike 实测），
    /// 容差向左找 3 字符；标签名必须与页面 host 标签一致（不一致 = 结构漂移，拒绝）。
    /// </summary>
    private static TagRange? LocateTag(string text, string[] lines, int[] lineStarts,
        int line, int col, WebPatcher.Change c, WebPatcher.PatchResult result)
    {
        if (line < 1 || line > lines.Length)
        {
            result.Skipped.Add(SkipLabel(c) + "：定位行超出源文件范围（源码已变？），请刷新后重试");
            return null;
        }
        string row = lines[line - 1];
        int c0 = col - 1;
        int ltInRow = -1;
        for (int d = 0; d <= 3 && c0 - d >= 0; d++)
        {
            if (row[c0 - d] == '<') { ltInRow = c0 - d; break; }
        }
        if (ltInRow < 0)
        {
            result.Skipped.Add(SkipLabel(c) + $"：源文件第 {line} 行第 {col} 列附近没有 JSX 标签（结构漂移），已跳过");
            return null;
        }
        int lt = lineStarts[line - 1] + ltInRow;
        int nameStart = lt + 1;
        int i = nameStart;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or '.' or ':')) i++;
        string tagName = text[nameStart..i];
        // host 标签（BUTTON）与 JSX 标签（button）大小写不同，语义一致才放行
        if (!string.Equals(tagName, c.TagAttr, StringComparison.OrdinalIgnoreCase))
        {
            result.Skipped.Add(SkipLabel(c) + $":源码 <{tagName}> 与页面 <{c.TagAttr}> 不一致（组件结构漂移），已跳过");
            return null;
        }
        // 找开标签 '>'（跳过引号内容——className="a>b" 这类）
        char? quote = null;
        int gt = -1;
        for (; i < text.Length; i++)
        {
            char ch = text[i];
            if (quote != null)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = null;
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch == '>') { gt = i; break; }
            if (ch == '{')   // {/* */} 注释或属性表达式里有花括号，也靠引号跳不过去——直接粗扫到 '>'
            {
                // 表达式内容里可能出现 '>'（箭头函数）——进入花括号深度扫描
                int depth = 1; i++;
                char? q2 = null;
                for (; i < text.Length; i++)
                {
                    char ch2 = text[i];
                    if (q2 != null)
                    {
                        if (ch2 == '\\') { i++; continue; }
                        if (ch2 == q2) q2 = null;
                        continue;
                    }
                    if (ch2 is '"' or '\'') { q2 = ch2; continue; }
                    if (ch2 == '{') depth++;
                    else if (ch2 == '}') { depth--; if (depth == 0) break; }
                }
                continue;
            }
        }
        if (gt < 0)
        {
            result.Skipped.Add(SkipLabel(c) + $"：第 {line} 行的标签找不到闭合 '>'（源码截断或结构漂移），已跳过");
            return null;
        }
        return new TagRange(lt, gt, tagName);
    }

    // ---------------- 三类编辑 ----------------

    private static void TryEditText(string text, TagRange tag, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        // 开标签 '>' 到下一个 '<' 之间就是 JSX 的「直接文本」区域（JSX 语义里
        // 字面 '<' 必须写成 &lt;，所以这里遇到 '<' 一定是标签边界）。
        // 允许跨行——`<h1>\n  标题\n</h1>` 是最常见的形态。
        // 三种形态：纯字面文本（替换）/ {"..."} 字符串容器（替换引号内）/
        // 含表达式的混合（{count} 之类，拒绝——改了会被下一次渲染覆盖）。
        int i = tag.Gt + 1;
        int segEnd = i;
        while (segEnd < text.Length && text[segEnd] != '<') segEnd++;
        string seg = text[i..segEnd];
        string trimmed = seg.Trim();
        if (trimmed.Length == 0)
            throw new SkipException("开标签后没有直接文本（内容在子元素里或只有表达式），不能回写");
        if (trimmed.Contains('{') || trimmed.Contains('}'))
        {
            // {"..."} / {'...'} 纯字符串容器：内部是引号字面量才能替换
            if (trimmed.StartsWith("{") && trimmed.EndsWith("}"))
            {
                string inner = trimmed[1..^1].Trim();
                if (inner.Length >= 2 && (inner[0] == '"' || inner[0] == '\'') && inner[^1] == inner[0])
                {
                    // 引号内容在原文里的位置：容器起点 + '{' + 空白 + 引号
                    int contentStart = i + (seg.Length - seg.TrimStart().Length) + 2;   // '{' + quote
                    int contentEnd = segEnd - (seg.Length - seg.TrimEnd().Length) - 2;  // quote + '}'
                    if (contentEnd < contentStart)
                        throw new SkipException("字符串容器结构异常，已跳过");
                    AddEdit(fp, text, contentStart, contentEnd, EscapeJs(c.Value, inner[0]),
                        $"文本 {inner[1..^1]} → {c.Value}");
                    return;
                }
                throw new SkipException("文本是动态表达式（{count} 之类），改了会被下一次渲染覆盖，已跳过");
            }
            throw new SkipException("文本与表达式混排（如 \"共 {count} 条\"），只能整体改逻辑，已跳过");
        }
        // 纯字面文本：只替换非空白内容区，保留原有缩进与尾换行
        int start = i + (seg.Length - seg.TrimStart().Length);
        int end = segEnd - (seg.Length - seg.TrimEnd().Length);
        string old = text[start..end];
        if (string.Equals(old, c.Value, StringComparison.Ordinal)) return;   // 同值不写
        AddEdit(fp, text, start, end, c.Value, $"文本 {old} → {c.Value}");
    }

    private static readonly Regex ClassNameRx = new(
        @"\b(className|class)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|\{)",
        RegexOptions.Compiled);

    private static void TryEditClassName(string text, TagRange tag, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        var m = ClassNameRx.Match(text, tag.Lt, tag.Gt - tag.Lt + 1);
        if (!m.Success)
        {
            throw new SkipException("源码里没有静态 className/class 属性（可能是动态拼的或省略了），已跳过");
        }
        if (m.Value.EndsWith("{"))
        {
            throw new SkipException("className 是表达式（{styles.x} / {`...`}），动态值不能回写");
        }
        int contentStart, contentEnd;
        if (m.Groups["dq"].Success) { contentStart = m.Groups["dq"].Index; contentEnd = contentStart + m.Groups["dq"].Length; }
        else { contentStart = m.Groups["sq"].Index; contentEnd = contentStart + m.Groups["sq"].Length; }
        string old = text[contentStart..contentEnd];
        if (string.Equals(old, c.Value, StringComparison.Ordinal)) return;   // 同值，无需写
        AddEdit(fp, text, contentStart, contentEnd, c.Value, $"className {old} → {c.Value}");
    }

    private static void TryEditStyle(string text, TagRange tag, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        // React style 对象：CSS 属性名 → camelCase（background-color → backgroundColor）
        string camel = CssToCamel(c.Prop);
        var m = Regex.Match(text.Substring(tag.Lt, tag.Gt - tag.Lt + 1), @"\bstyle\s*=\s*\{\{");
        if (!m.Success)
        {
            throw new SkipException($"元素没有 style={{…}} 对象（样式多半写在 className/CSS 文件里）；"
                + "本版本不写 CSS 文件，已跳过");
        }
        int objStart = tag.Lt + m.Index + m.Length;          // 第一个键或 '}'
        // 从内层 '{'（objStart-1）扫配对 '}'：返回的是 "}}" 的第一个 '}'，
        // 即对象字面量的闭合（外层 '{' 会多套一层 depth，插错位置）。
        int objClose = FindBalancedClose(text, objStart - 1);
        if (objClose < 0)
            throw new SkipException("style 对象没有闭合（结构漂移），已跳过");

        // 对象内找键：backgroundColor: 或 'background-color':
        var keyRx = new Regex(
            @"(?:(?<dq>""" + camel + @""")|(?<sq>'" + camel + @"')|(?<bare>\b" + camel + @"\b))\s*:\s*",
            RegexOptions.Compiled);
        var km = keyRx.Match(text, objStart, objClose - objStart);
        if (km.Success)
        {
            int vStart = km.Index + km.Length;
            int vEnd = FindValueEnd(text, vStart, objClose);
            string v = text[vStart..vEnd].Trim();
            // 字符串字面量 → 替换内部；数字/px 数字 → 直接替换 token；其他（函数/变量）拒绝
            // 注意 vEnd 可能带尾随空白（对象闭合 '}' 之前），闭合引号必须按引号字符
            // 自己找——用 vEnd-1 会把引号连同空格一起吃掉，写出一个不闭合的字符串
            //（'#eee' → '#ffffff }}  这类事故，测试用例抓过）。
            if (v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[^1] == v[0])
            {
                char q = v[0];
                int closeQuote = text.IndexOf(q, vStart + 1);
                if (closeQuote < 0)
                    throw new SkipException($"style.{camel} 的字符串没有闭合（结构漂移），已跳过");
                int cs = vStart + 1, ce = closeQuote;
                AddEdit(fp, text, cs, ce, c.Value, $"style.{camel} {text[cs..ce]} → {c.Value}");
                return;
            }
            if (Regex.IsMatch(v, @"^[\d.]+$") || Regex.IsMatch(v, @"^[\d.]+px$", RegexOptions.IgnoreCase))
            {
                string numOnly = Regex.Replace(c.Value, @"px\s*$", "", RegexOptions.IgnoreCase);
                AddEdit(fp, text, vStart, vEnd, numOnly, $"style.{camel} {v} → {c.Value}");
                return;
            }
            throw new SkipException($"style.{camel} 是动态值（{v}），不能回写");
        }

        // 键不存在 → 对象末尾插入（字符串值统一单引号，React/ESLint 通行风格）
        int insertAt = objClose;   // 内层 '}' 之前
        // 对象是否为空：{{ 与 }} 之间只有空白
        string inner = text[objStart..objClose];
        if (string.IsNullOrWhiteSpace(inner))
        {
            AddEdit(fp, text, objStart, objClose, $"{camel}: '{EscapeJsSingle(c.Value)}' ",
                $"style.{camel}（新增）= {c.Value}");
            return;
        }
        // 非空对象：找最后一个属性后的位置（末尾可能有尾逗号）
        int tail = objClose;
        while (tail > objStart && char.IsWhiteSpace(text[tail - 1])) tail--;
        bool hasTrailingComma = tail > objStart && text[tail - 1] == ',';
        if (!hasTrailingComma)
        {
            // 前一个属性后面补逗号，再插入新键
            AddEdit(fp, text, tail, tail, $", {camel}: '{EscapeJsSingle(c.Value)}' ",
                $"style.{camel}（新增）= {c.Value}");
        }
        else
        {
            AddEdit(fp, text, tail, tail, $" {camel}: '{EscapeJsSingle(c.Value)}', ",
                $"style.{camel}（新增）= {c.Value}");
        }
    }

    // ---------------- 工具 ----------------

    private sealed class SkipException(string reason) : Exception(reason);

    private static void Skip(WebPatcher.PatchResult result, WebPatcher.Change c, string why)
        => result.Skipped.Add(SkipLabel(c) + "：" + why);

    private static void Skip(WebPatcher.PatchResult result, IEnumerable<WebPatcher.Change> cs, string why)
    {
        foreach (var c in cs) Skip(result, c, why);
    }

    private static string SkipLabel(WebPatcher.Change c)
        => $"{Path.GetFileName(c.JsxResolvedFile ?? "")}:{c.JsxResolvedLine} · {c.ComponentName} · {c.Prop}";

    /// <summary>同文件多 Edit 必须不重叠（Apply 按起点倒序应用，重叠会拼坏文本）。</summary>
    private static bool NoOverlap(WebPatcher.FilePatch fp, WebPatcher.PatchResult result)
    {
        var ordered = fp.Edits.OrderBy(e => e.Start).ToList();
        for (int i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Start < ordered[i - 1].End)
            {
                result.Skipped.Add($"{Path.GetFileName(fp.File)}：多条改动位置重叠，整文件放弃回写");
                return false;
            }
        }
        return true;
    }

    private static void AddEdit(WebPatcher.FilePatch fp, string text, int start, int end, string newText, string note)
    {
        int lineStart = text.LastIndexOf('\n', Math.Min(start, text.Length - 1)) + 1;
        int lineEnd = text.IndexOf('\n', start);
        if (lineEnd < 0) lineEnd = text.Length;
        string oldLine = text[lineStart..lineEnd].Trim();
        // 新行预览：把替换段套进旧行（只在预览用，长度差异不追求精确）
        string newLine = oldLine;
        int off = start - lineStart;
        newLine = newLine[..Math.Min(off, newLine.Length)] + newText + newLine[Math.Min(off + (end - start), newLine.Length)..];
        fp.Edits.Add(new WebPatcher.Edit
        {
            Start = start,
            End = end,
            NewText = newText,
            Note = note,
            OldLinePreview = oldLine,
            NewLinePreview = newLine.Trim(),
        });
    }

    /// <summary>从 openIdx（'{'）扫到配对 '}'；返回内层引号（'{'"x"'}' 时）否则 null。</summary>
    private static int FindBalancedClose(string text, int openIdx, out char? innerQuote)
    {
        innerQuote = null;
        int depth = 0;
        char? quote = null;
        for (int i = openIdx; i < text.Length; i++)
        {
            char ch = text[i];
            if (quote != null)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = null;
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; if (depth == 1 && innerQuote == null) innerQuote = ch; continue; }
            if (ch == '{') depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static int FindBalancedClose(string text, int openIdx) => FindBalancedClose(text, openIdx, out _);

    /// <summary>对象里属性值的结束位置（下一个同级 ',' 或对象闭合 '}' 之前，跳过字符串/嵌套）。</summary>
    private static int FindValueEnd(string text, int vStart, int objClose)
    {
        char? quote = null;
        int depth = 0;
        for (int i = vStart; i < objClose; i++)
        {
            char ch = text[i];
            if (quote != null)
            {
                if (ch == '\\') { i++; continue; }
                if (ch == quote) quote = null;
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (ch is '{' or '(' or '[') depth++;
            else if (ch is '}' or ')' or ']')
            {
                if (depth == 0) return i;   // 对象闭合
                depth--;
            }
            else if (ch == ',' && depth == 0) return i;
        }
        return objClose;
    }

    private static string CssToCamel(string prop)
    {
        var parts = prop.Split('-');
        var sb = new StringBuilder(parts[0]);
        for (int i = 1; i < parts.Length; i++)
        {
            sb.Append(char.ToUpperInvariant(parts[i][0]));
            if (parts[i].Length > 1) sb.Append(parts[i][1..]);
        }
        return sb.ToString();
    }

    private static string EscapeJs(string v, char quote)
    {
        string escaped = v.Replace("\\", "\\\\").Replace(quote.ToString(), "\\" + quote)
            .Replace("\r", "").Replace("\n", "\\n");
        return escaped;
    }

    private static string EscapeJsSingle(string v)
        => v.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "").Replace("\n", "\\n");

    /// <summary>工程根内路径校验（与 WebPatcher.IsSafePath 同口径的简化版：防 ../ 逃出工程目录）。</summary>
    private static bool IsSafeUnderRoot(string root, string file)
    {
        try
        {
            var full = Path.GetFullPath(file);
            var rootFull = Path.GetFullPath(root);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar)) rootFull += Path.DirectorySeparatorChar;
            return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // ================= Vue：SFC 模板特征匹配回写 =================
    //
    // Vue 3 没有 React 那样的元素级源码注入（spike 实测：__vueParentComponent 是
    // DevTools 注入的，Vue 3.5 核心不挂元素属性）——定位粒度是组件级（__file 指向
    // SFC），元素在模板内的位置由这里的特征匹配补上：
    //   标签名必须一致 + class/id 有值时必须一致（运行时 class 与模板静态字面量
    //   天然一致；:class 绑定不会匹配静态 class 属性）+ IdentityPath 快照存在时
    //   校验祖先链（尾部对齐）。
    // 恰好一个候选才写；零个（动态渲染/结构已变）或多个（v-for 重复元素）都 Skipped。
    // SFC 的 script/style 块不是 HTML——只解析 <template> 块，编辑偏移映射回全文。

    private static void BuildVue(List<WebPatcher.Change> changes, string workdir, WebPatcher.PatchResult result)
    {
        var rootFull = Path.GetFullPath(workdir);
        var cssFallback = new List<(WebPatcher.Change c, HtmlLocator.Element el)>();   // style/hover → SFC style 块
        var byFile = new Dictionary<string, List<WebPatcher.Change>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
        {
            var file = c.JsxResolvedFile;
            if (string.IsNullOrEmpty(file)) continue;
            if (!byFile.TryGetValue(file, out var list)) byFile[file] = list = new();
            list.Add(c);
        }

        foreach (var (file, fileChanges) in byFile)
        {
            if (!file.EndsWith(".vue", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var c in fileChanges)
                    result.Skipped.Add(SkipLabel(c) + $"：定位落在 {Path.GetExtension(file)} 文件上，不是 .vue，已跳过");
                continue;
            }
            if (!IsSafeUnderRoot(rootFull, file))
            {
                foreach (var c in fileChanges)
                    result.Skipped.Add(SkipLabel(c) + "：源码位置不在工程目录内，拒绝回写");
                continue;
            }
            string text, enc; bool bom;
            try { (text, enc, bom) = WebPatcher.ReadText(file); }
            catch (Exception ex)
            {
                foreach (var c in fileChanges)
                    result.Skipped.Add(SkipLabel(c) + $"：文件读取不安全，已跳过（{ex.Message}）");
                continue;
            }

            var tpl = FindTemplateRange(text);
            if (tpl == null)
            {
                foreach (var c in fileChanges)
                    result.Skipped.Add(SkipLabel(c) + "：SFC 里没有 <template> 块，已跳过");
                continue;
            }
            var filePatch = new WebPatcher.FilePatch { File = file, Encoding = enc, HasBom = bom, Original = text };
            // 模板区间单独解析（script/style 块不是 HTML，混进来会干扰标签扫描）。
            // el 与 HtmlLocator.* 的所有偏移都在 tplText 坐标系内，Edit 构造时 +tpl.start 映射全文。
            var tplText = text.Substring(tpl.Value.start, tpl.Value.length);
            var docRoots = HtmlLocator.Parse(tplText);

            foreach (var c in fileChanges)
            {
                var el = FindVueElement(docRoots, c, result);
                if (el == null) continue;
                try
                {
                    if (c.Prop == "text") VueEditText(text, tplText, tpl.Value.start, el, c, filePatch);
                    else if (c.Prop is "class" or "className") VueEditAttr(text, tplText, tpl.Value.start, el, c, filePatch);
                    else if (!c.IsAttribute && !c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
                        VueEditStyle(text, tplText, tpl.Value.start, el, c, filePatch);
                    else if (c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
                        cssFallback.Add((c, el));   // :hover → SFC style 块
                    else
                        result.Skipped.Add(SkipLabel(c) + $"：属性 {c.Prop} 在 Vue 模板模式下暂不支持回写");
                }
                catch (SkipException ex)
                {
                    // 样式改动没有内联可写（无静态 style 属性 / :style 绑定）→ 转 SFC style 块
                    if (IsStyleFallbackCandidate(c)) cssFallback.Add((c, el));
                    else result.Skipped.Add(SkipLabel(c) + ex.Message);
                }
                catch (Exception ex)
                {
                    result.Skipped.Add(SkipLabel(c) + $"：回写定位异常，已跳过（{ex.Message}）");
                }
            }

            if (filePatch.Edits.Count > 0 && NoOverlap(filePatch, result)) result.Files.Add(filePatch);
        }

        if (cssFallback.Count > 0) TryVueSfcFallback(cssFallback, result);
    }

    /// <summary>
    /// SFC 顶层 &lt;template&gt; 块的全文区间（含开/闭标签本身）。
    /// 嵌套 &lt;template #slot&gt; 用深度计数配对；属性字符串里的 "&lt;/template&gt;" 靠引号跳过。
    /// </summary>
    private static (int start, int length)? FindTemplateRange(string text)
    {
        int open = text.IndexOf("<template", StringComparison.Ordinal);
        if (open < 0) return null;
        // 开标签必须完整（<template> 或 <template 空白），避免误命中 "<templateX"
        if (open + 9 < text.Length && text[open + 9] != '>' && !char.IsWhiteSpace(text[open + 9])) return null;
        int i = open, depth = 0;
        char? quote = null;
        while (i < text.Length)
        {
            char ch = text[i];
            if (quote != null)
            {
                if (ch == '\\') { i += 2; continue; }
                if (ch == quote) quote = null;
                i++;
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; i++; continue; }
            if (ch == '<')
            {
                if (text.AsSpan(i).StartsWith("</template", StringComparison.Ordinal))
                {
                    depth--;
                    i += "</template".Length;
                    if (depth == 0)
                    {
                        while (i < text.Length && text[i] != '>') i++;
                        if (i < text.Length) i++;   // 含 '>'
                        return (open, i - open);
                    }
                    continue;
                }
                if (text.AsSpan(i).StartsWith("<template", StringComparison.Ordinal)
                    && (i + 9 >= text.Length || text[i + 9] == '>' || char.IsWhiteSpace(text[i + 9])))
                {
                    depth++;
                    i += 9;
                    continue;
                }
            }
            i++;
        }
        return null;   // 闭合标签缺失（文件截断）
    }

    /// <summary>模板里找与页面元素对应的节点；唯一候选返回，零/多个写 Skipped 返回 null。</summary>
    private static HtmlLocator.Element? FindVueElement(List<HtmlLocator.Element> docRoots,
        WebPatcher.Change c, WebPatcher.PatchResult result)
    {
        var all = new List<HtmlLocator.Element>();
        void Walk(List<HtmlLocator.Element> els)
        {
            foreach (var e in els) { all.Add(e); Walk(e.Children); }
        }
        Walk(docRoots);

        var candidates = all.Where(e =>
            string.Equals(e.Tag, c.TagAttr, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(c.ClassAttr) || string.Equals(e.ClassAttr, c.ClassAttr, StringComparison.Ordinal)) &&
            (string.IsNullOrEmpty(c.IdAttr) || string.Equals(e.Id, c.IdAttr, StringComparison.Ordinal)))
            .ToList();

        if (candidates.Count > 1 && c.HasIdentitySnapshot && c.IdentityPath.Count > 0)
            candidates = candidates.Where(e => AncestorChainMatches(docRoots, e, c.IdentityPath)).ToList();

        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0)
            result.Skipped.Add(SkipLabel(c) + "：模板里找不到匹配的元素（动态渲染、:class 绑定或结构已变），已跳过");
        else
            result.Skipped.Add(SkipLabel(c) + $"：模板里有 {candidates.Count} 处匹配（v-for 生成的重复元素），定位歧义，已跳过");
        return null;
    }

    /// <summary>
    /// 祖先链校验：模板内身份链（自身到根）与运行时 IdentityPath **尾部对齐**比对。
    /// 比对是宽松的：运行时 class 是超集（静态 class + 绑定 class 拼接）即算一致；
    /// 模板段 id/class 为空时不参与比对（模板里没写就是没写）。
    /// </summary>
    private static bool AncestorChainMatches(List<HtmlLocator.Element> docRoots, HtmlLocator.Element el,
        List<HtmlLocator.ElementIdentity> runtimeChain)
    {
        // 模板内身份链（叶子→根）
        var tplChain = new List<HtmlLocator.Element>();
        var seen = new HashSet<HtmlLocator.Element>();
        bool Find(List<HtmlLocator.Element> els, List<HtmlLocator.Element> path)
        {
            foreach (var e in els)
            {
                if (seen.Contains(e)) continue;
                seen.Add(e);
                path.Add(e);
                if (ReferenceEquals(e, el)) return true;
                if (Find(e.Children, path)) return true;
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }
        if (!Find(docRoots, tplChain)) return false;
        tplChain.Reverse();   // 根→叶

        // 尾部对齐：模板链最短，运行时链尾部与它逐段比（运行时链含 body/html，模板链没有）
        int offset = runtimeChain.Count - tplChain.Count;
        if (offset < 0) return false;
        for (int i = 0; i < tplChain.Count; i++)
        {
            var tplSeg = tplChain[i];
            var runSeg = runtimeChain[offset + i];
            if (!string.Equals(tplSeg.Tag, runSeg.Tag, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(tplSeg.Id) && !string.Equals(tplSeg.Id, runSeg.Id, StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(tplSeg.ClassAttr) &&
                !string.IsNullOrEmpty(runSeg.Class) &&
                !runSeg.Class.Split(' ').Contains(tplSeg.ClassAttr, StringComparer.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>Vue 模板的直接文本：模板插值 {{ }} 拒绝，字面文本替换（坐标经 tpl.start 映射全文）。</summary>
    private static void VueEditText(string text, string tplText, int tplStart,
        HtmlLocator.Element el, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        var tr = HtmlLocator.FindFirstTextRange(tplText, el);
        if (tr == null)
            throw new SkipException("模板里该元素没有直接文本（内容在子元素或只有表达式），不能回写");
        string seg = tplText.Substring(tr.Value.start, tr.Value.end - tr.Value.start);
        if (seg.Contains("{{"))
            throw new SkipException("文本是插值表达式（{{ x }}），改了会被下一次渲染覆盖，已跳过");
        int start = tplStart + tr.Value.start;
        int end = tplStart + tr.Value.end;
        AddEdit(fp, text, start, end, c.Value, $"文本 {seg.Trim()} → {c.Value}");
    }

    /// <summary>class / 其他静态属性编辑：只有静态字面量才写，:class 绑定天然不匹配（属性名不同）。</summary>
    private static void VueEditAttr(string text, string tplText, int tplStart,
        HtmlLocator.Element el, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        var range = HtmlLocator.FindAttrValueRange(tplText, el, c.Prop);
        if (range == null || range.Value.end <= range.Value.start)
            throw new SkipException($"模板里该元素没有静态 {c.Prop} 属性（可能是 :class 绑定或省略了），已跳过");
        char quote = HtmlLocator.FindAttrQuote(tplText, el, c.Prop);
        string newValue = quote == '\0' ? WebPatcher.EscapeAttr(c.Value) : WebPatcher.EscapeAttr(c.Value, quote);
        int start = tplStart + range.Value.start;
        int end = tplStart + range.Value.end;
        string old = text[start..end];
        if (string.Equals(old, c.Value, StringComparison.Ordinal)) return;   // 同值不写
        AddEdit(fp, text, start, end, newValue, $"{c.Prop} {old} → {c.Value}");
    }

    /// <summary>
    /// style 编辑：模板里静态 style 属性（style="…"）合并 CSS 声明，复用 WebPatcher 的
    /// 定位与合并工具；:style 绑定（对象/数组语法）不匹配静态属性名，天然 Skipped。
    /// </summary>
    private static void VueEditStyle(string text, string tplText, int tplStart,
        HtmlLocator.Element el, WebPatcher.Change c, WebPatcher.FilePatch fp)
    {
        // :style 绑定（对象/数组语法）的元素不能插静态 style 属性——绑定渲染时会覆盖
        // 静态 style，用户改了看不到效果 → 抛给 CSS 回退通道（写 style 块）
        if (HtmlLocator.FindAttrValueRange(tplText, el, ":style") != null)
            throw new SkipException("元素用了 :style 绑定（内联会被绑定覆盖），已跳过");
        var sr = HtmlLocator.FindStyleValueRange(tplText, el);
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [c.Prop] = c.Value };
        if (sr is { } range && range.end > range.start)
        {
            string inline = WebPatcher.MergeStyle(tplText.Substring(range.start, range.end - range.start), props);
            if (string.Equals(inline, tplText.Substring(range.start, range.end - range.start), StringComparison.Ordinal)) return;
            int start = tplStart + range.start;
            int end = tplStart + range.end;
            char quote = HtmlLocator.FindAttrQuote(tplText, el, "style");
            string escaped = quote == '\0' ? WebPatcher.EscapeAttr(inline) : WebPatcher.EscapeAttr(inline, quote);
            AddEdit(fp, text, start, end, escaped, $"样式（{c.Prop}）→ {c.Value}");
        }
        else
        {
            // 模板里没有 style 属性：开标签 '>' 前插入（自闭合标签插在 '/' 之前），
            // 与 WebPatcher 的 HTML 插入方式一致。偏移经 tpl.start 映射全文。
            int insertAt = el.OpenEnd + tplStart;
            if (insertAt > 0 && text[insertAt - 1] == '/') insertAt--;
            string styleText = WebPatcher.MergeStyle("", props);
            AddEdit(fp, text, insertAt, insertAt,
                $" style=\"{WebPatcher.EscapeAttr(styleText)}\"",
                $"样式（新增 style 属性：{c.Prop}）→ {c.Value}");
        }
    }

    // ================= CSS 回退通道（React → CSS 文件；Vue → SFC style 块） =================
    //
    // style / :hover 改动在源码里没有内联可写（无 style 对象、无静态 style 属性、
    // :style 绑定、:hover 本身表达不了内联）时，尝试写进 CSS。
    // 安全边界（与静态 HTML 模式同口径）：
    //   · 合并仅限「该选择器的规则唯一」——同名规则出现在多个块/多个文件即歧义 Skipped；
    //   · 追加用完整 class 组合选择器（.card.red 的波及面小于单个 .card）；
    //   · Tailwind utility class 不写 CSS（utility 本身就是样式，写进文件是无意义的重复）；
    //   · 没有静态 class/className 的元素一律 Skipped（无处安放选择器）。

    private static string BuildRuleText(string sel, Dictionary<string, string> props)
        => $"\n{sel} {{\n" + string.Join("\n", props.Select(kv => $"  {kv.Key}: {kv.Value};")) + "\n}\n";

    /// <summary>React：style/hover 改动写进组件同目录的 CSS 文件。</summary>
    private static void TryReactCssFallback(List<WebPatcher.Change> changes, string workdir, WebPatcher.PatchResult result)
    {
        var rootFull = Path.GetFullPath(workdir);

        // 1) 逐条筛选可用项：有静态 className、非 utility；选择器 = .class[:hover]
        var usable = new List<(WebPatcher.Change c, string sel)>();
        foreach (var c in changes)
        {
            string cls = c.ClassAttr ?? "";
            if (string.IsNullOrWhiteSpace(cls))
            {
                Skip(result, c, "元素没有静态 className，CSS 文件里没有可用的选择器，已跳过");
                continue;
            }
            if (WebPatcher.LooksLikeUtilityClasses(cls))
            {
                Skip(result, c, "Tailwind utility class 不写 CSS 文件（utility 本身就是样式），已跳过");
                continue;
            }
            var classes = cls.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var sel = "." + string.Join(".", classes);
            if (c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
                sel += ":hover";
            usable.Add((c, sel));
        }
        if (usable.Count == 0) return;

        // 2) 按 JSX 源文件分组 → 在其同目录找 CSS 文件候选
        foreach (var g in usable.GroupBy(u => u.c.JsxResolvedFile ?? "", StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(g.Key)) continue;
            var dir = Path.GetDirectoryName(g.Key);
            if (dir == null || !IsSafeUnderRoot(rootFull, g.Key))
            {
                Skip(result, g.Select(u => u.c), "源码位置不在工程目录内，拒绝 CSS 回写");
                continue;
            }
            string sameName = Path.GetFileNameWithoutExtension(g.Key) + ".css";
            var candidates = new[] { sameName, "index.css", "styles.css", "style.css", "main.css" }
                .Select(n => Path.Combine(dir, n))
                .Where(f => File.Exists(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count == 0)
            {
                Skip(result, g.Select(u => u.c), "组件目录里没有 CSS 文件（index/styles/style/main.css 或同名 css），无处可写");
                continue;
            }

            // 3) 解析候选：每个选择器找含其规则的文件/规则（唯一才合并）
            var parsed = new List<(string file, string css, List<CssPatcher.CssRule> rules)>();
            foreach (var f in candidates)
            {
                try
                {
                    var (cssText, enc, bom) = WebPatcher.ReadText(f);
                    parsed.Add((f, cssText, CssPatcher.Parse(cssText, f)));
                }
                catch { /* 坏文件跳过 */ }
            }

            // 按 (目标文件, 选择器) 聚合 props——同选择器多条改动合成一次编辑
            var byTarget = new Dictionary<(string sel, string file), Dictionary<string, string>>();
            var selFileCount = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (c, sel) in g)
            {
                var owners = parsed.Where(p => p.rules.Any(r =>
                    string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal))).ToList();
                if (owners.Count > 1)
                {
                    Skip(result, c, $"{sel} 规则同时出现在 {owners.Count} 个 CSS 文件里，无法确定目标，已跳过");
                    continue;
                }
                string target;
                if (owners.Count == 1)
                {
                    // 唯一文件里有规则——但文件内同名规则必须也唯一
                    var inFile = owners[0].rules.Where(r =>
                        string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal)).ToList();
                    if (inFile.Count > 1)
                    {
                        Skip(result, c, $"{sel} 在 {Path.GetFileName(owners[0].file)} 里有 {inFile.Count} 条规则，合并歧义，已跳过");
                        continue;
                    }
                    target = owners[0].file;
                }
                else
                {
                    target = candidates[0];   // 无既有规则 → 追加到第一候选（同名 css 优先）
                }
                var key = (sel, target);
                if (!byTarget.TryGetValue(key, out var props)) byTarget[key] = props = new(StringComparer.OrdinalIgnoreCase);
                var prop = c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase)
                    ? c.Prop["hover:".Length..] : c.Prop;
                props[prop] = c.Value;
            }

            // 4) 逐目标生成/追加 FilePatch
            foreach (var kv in byTarget)
            {
                var (sel, target) = kv.Key;
                var props = kv.Value;
                if (props.Count == 0) continue;
                var owner = parsed.FirstOrDefault(p => p.file == target);
                var fp = owner.file != null && owner.css != null
                    ? new WebPatcher.FilePatch { File = target, Original = owner.css }
                    : null;
                if (fp == null)
                {
                    try
                    {
                        var (cssText, enc, bom) = WebPatcher.ReadText(target);
                        fp = new WebPatcher.FilePatch { File = target, Encoding = enc, HasBom = bom, Original = cssText };
                    }
                    catch (Exception ex)
                    {
                        result.Skipped.Add($"CSS · {Path.GetFileName(target)} · 读取失败：{ex.Message}");
                        continue;
                    }
                }
                var rule = owner.rules != null
                    ? owner.rules.FirstOrDefault(r => string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal))
                    : null;
                if (rule != null)
                {
                    WebPatcher.AddCssEdits(fp, rule, props);   // 合并进已有规则
                }
                else if (sel.EndsWith(":hover", StringComparison.Ordinal))
                {
                    WebPatcher.AppendHoverRuleAtEnd(fp, sel[..^":hover".Length], props);   // 基础规则末尾追加 hover
                }
                else
                {
                    fp.Edits.Add(WebPatcher.MakeEdit(fp.Original, fp.Original.Length, fp.Original.Length,
                        BuildRuleText(sel, props), $"CSS · {Path.GetFileName(target)} · 末尾新增 {sel}"));
                }
                if (fp.Edits.Count > 0 && NoOverlap(fp, result)) result.Files.Add(fp);
            }
        }
    }

    /// <summary>SFC 顶层块的全文区间集合（template / style 通用）。</summary>
    private static List<(int start, int length)> FindTopLevelBlocks(string text, string tag)
    {
        var blocks = new List<(int start, int length)>();
        int searchFrom = 0;
        while (true)
        {
            int open = text.IndexOf("<" + tag, searchFrom, StringComparison.Ordinal);
            if (open < 0) break;
            if (open + 1 + tag.Length < text.Length
                && text[open + 1 + tag.Length] != '>' && !char.IsWhiteSpace(text[open + 1 + tag.Length]))
            {
                searchFrom = open + 1;
                continue;
            }
            int i = open, depth = 0;
            char? quote = null;
            int close = -1;
            while (i < text.Length)
            {
                char ch = text[i];
                if (quote != null)
                {
                    if (ch == '\\') { i += 2; continue; }
                    if (ch == quote) quote = null;
                    i++;
                    continue;
                }
                if (ch is '"' or '\'') { quote = ch; i++; continue; }
                if (ch == '<')
                {
                    if (text.AsSpan(i).StartsWith("</" + tag, StringComparison.Ordinal))
                    {
                        depth--;
                        i += 2 + tag.Length;
                        if (depth == 0)
                        {
                            while (i < text.Length && text[i] != '>') i++;
                            if (i < text.Length) i++;
                            close = i;
                            break;
                        }
                        continue;
                    }
                    if (text.AsSpan(i).StartsWith("<" + tag, StringComparison.Ordinal)
                        && (i + 1 + tag.Length >= text.Length || text[i + 1 + tag.Length] == '>' || char.IsWhiteSpace(text[i + 1 + tag.Length])))
                    {
                        depth++;
                        i += 1 + tag.Length;
                        continue;
                    }
                }
                i++;
            }
            if (close < 0) break;   // 闭合缺失（文件截断）
            blocks.Add((open, close - open));
            searchFrom = close;
        }
        return blocks;
    }

    /// <summary>Vue：style/hover 改动写进 SFC 的 &lt;style&gt; 块（无块则在文件末尾新建）。</summary>
    private static void TryVueSfcFallback(List<(WebPatcher.Change c, HtmlLocator.Element el)> changes, WebPatcher.PatchResult result)
    {
        foreach (var g in changes.GroupBy(u => u.c.JsxResolvedFile ?? "", StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(g.Key)) continue;
            var sfcFile = g.Key;

            // 1) 筛可用项（静态 class + 非 utility → 选择器）
            var usable = new List<(WebPatcher.Change c, string sel)>();
            foreach (var (c, el) in g)
            {
                string cls = el.ClassAttr ?? "";
                if (string.IsNullOrWhiteSpace(cls))
                {
                    Skip(result, c, "元素没有静态 class，style 块里没有可用的选择器，已跳过");
                    continue;
                }
                if (WebPatcher.LooksLikeUtilityClasses(cls))
                {
                    Skip(result, c, "Tailwind utility class 不写 style 块（utility 本身就是样式），已跳过");
                    continue;
                }
                var classes = cls.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var sel = "." + string.Join(".", classes);
                if (c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
                    sel += ":hover";
                usable.Add((c, sel));
            }
            if (usable.Count == 0) return;

            string text, enc; bool bom;
            try { (text, enc, bom) = WebPatcher.ReadText(sfcFile); }
            catch (Exception ex)
            {
                Skip(result, usable.Select(u => u.c), $"SFC 文件读取失败：{ex.Message}");
                return;
            }

            // 2) 找 style 块并解析（块内坐标；编辑时映射回全文）
            var blocks = FindTopLevelBlocks(text, "style");
            var parsed = new List<(int start, int length, string css, List<CssPatcher.CssRule> rules)>();
            foreach (var b in blocks)
            {
                int cssStart = text.IndexOf('>', b.start) + 1;                  // 开标签 '>' 之后
                int cssEnd = text.LastIndexOf("</style", b.start + b.length, b.length) >= 0
                    ? text.LastIndexOf("</style", b.start + b.length, b.length) : b.start + b.length;
                if (cssEnd <= cssStart) continue;
                int len = cssEnd - cssStart;
                var css = text.Substring(cssStart, len);
                parsed.Add((cssStart, len, css, CssPatcher.Parse(css, sfcFile)));
            }

            // 3) 按 (选择器) 聚合 props；规则唯一才合并，追加到最后一个 style 块
            var bySel = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var skipAmbiguous = false;
            foreach (var (c, sel) in usable)
            {
                var owners = parsed.Where(p => p.rules.Any(r =>
                    string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal))).ToList();
                if (owners.Count > 1)
                {
                    Skip(result, c, $"{sel} 规则同时出现在 {owners.Count} 个 style 块里，无法确定目标，已跳过");
                    skipAmbiguous = true;
                    continue;
                }
                if (owners.Count == 1 && owners[0].rules.Count(r =>
                        string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal)) > 1)
                {
                    Skip(result, c, $"{sel} 在同一 style 块里有 {owners[0].rules.Count(r => string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal))} 条规则，合并歧义，已跳过");
                    continue;
                }
                if (!bySel.TryGetValue(sel, out var props)) bySel[sel] = props = new(StringComparer.OrdinalIgnoreCase);
                props[c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase)
                    ? c.Prop["hover:".Length..] : c.Prop] = c.Value;
            }
            var blockList = parsed.Count > 0 ? parsed : null;
            if (bySel.Count == 0)
            {
                if (skipAmbiguous) { /* 歧义已逐条记入 Skipped */ }
                return;
            }

            var fp2 = new WebPatcher.FilePatch { File = sfcFile, Encoding = enc, HasBom = bom, Original = text };
            foreach (var kv in bySel)
            {
                string sel = kv.Key;
                var props = kv.Value;
                var owner = blockList?.Where(p => p.rules.Any(r =>
                    string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal))).ToList();
                if (owner != null && owner.Count == 1)
                {
                    var blk = owner[0];
                    var rule = blk.rules.First(r => string.Equals(r.SelectorText.Trim(), sel, StringComparison.Ordinal));
                    // 规则坐标从块内映射到全文（Decls 的值区间一并偏移），AddCssEdits 直接用全文坐标
                    var shifted = new CssPatcher.CssRule
                    {
                        File = rule.File, SelectorText = rule.SelectorText,
                        BlockStart = rule.BlockStart + blk.start, BlockEnd = rule.BlockEnd + blk.start,
                    };
                    foreach (var d in rule.Decls)
                        shifted.Decls.Add(new CssPatcher.CssDeclaration
                        {
                            Prop = d.Prop, Value = d.Value,
                            ValueStart = d.ValueStart + blk.start, ValueEnd = d.ValueEnd + blk.start,
                        });
                    WebPatcher.AddCssEdits(fp2, shifted, props);
                }
                else
                {
                    // 无既有规则 → 追加到最后一个 style 块的 CSS 区末尾；没有块 → 文件末尾新建
                    if (blockList is { Count: > 0 })
                    {
                        var last = blockList[^1];
                        int insertAt = last.start + last.length;
                        fp2.Edits.Add(WebPatcher.MakeEdit(text, insertAt, insertAt,
                            BuildRuleText(sel, props), $"CSS · {Path.GetFileName(sfcFile)} · style 块新增 {sel}"));
                    }
                    else
                    {
                        int insertAt = text.Length;
                        string styleBlock = $"\n<style>{BuildRuleText(sel, props)}</style>\n";
                        fp2.Edits.Add(WebPatcher.MakeEdit(text, insertAt, insertAt,
                            styleBlock, $"CSS · {Path.GetFileName(sfcFile)} · 新建 style 块 {sel}"));
                    }
                }
            }
            if (fp2.Edits.Count > 0 && NoOverlap(fp2, result)) result.Files.Add(fp2);
        }
    }
}
