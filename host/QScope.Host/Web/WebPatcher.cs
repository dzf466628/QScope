using System.IO;
using System.Text;

namespace QScope.Host.Web;

/// <summary>
/// 网页源码回写器：把网页模式里的改动（元素的样式/文本）映射回 HTML 源码。
///
/// 流程与 PyQt 版一致：构建补丁（旧→新差异，供预览）→ 写前校验（文件未被外部改动）
/// → 原子落盘（保持原编码）。无法安全定位的改动进入 Skipped 提示，绝不静默写错。
/// 本类只依赖 System（不依赖 WPF），便于测试项目直接链接。
/// </summary>
public static class WebPatcher
{
    /// <summary>一条用户改动（由 WebModeController 在实时修改成功后记录）。</summary>
    public sealed class Change
    {
        public string PagePath { get; set; } = "";     // 页面相对路径（如 index.html）
        public string ElementPath { get; set; } = "";  // 元素 CSS 路径（probe.js 同构）
        public string Prop { get; set; } = "";         // "text" 或 CSS 属性名
        public string Value { get; set; } = "";
        public string IdAttr { get; set; } = "";       // 定位后校验用（运行时值）
        public string ClassAttr { get; set; } = "";
        public string TagAttr { get; set; } = "";      // 元素标签（快照）：无 id/class 的元素靠它拦截结构漂移
    }

    public sealed class Edit
    {
        public int Start { get; set; }
        public int End { get; set; }
        public string NewText { get; set; } = "";
        public string Note { get; set; } = "";
        public string OldLinePreview { get; set; } = "";
        public string NewLinePreview { get; set; } = "";
    }

    public sealed class FilePatch
    {
        public string File { get; set; } = "";         // 绝对路径
        public string Encoding { get; set; } = "utf-8";
        public bool HasBom { get; set; }
        public string Original { get; set; } = "";     // 构建时读到的文本（写前校验用）
        public List<Edit> Edits { get; set; } = new();
    }

    public sealed class PatchResult
    {
        public List<FilePatch> Files { get; set; } = new();
        public List<string> Skipped { get; set; } = new();
        public int TotalEdits => Files.Sum(f => f.Edits.Count);
    }

    // ---------------- 编码 ----------------

    private static bool _encProviderRegistered;

    private static void EnsureEncodings()
    {
        if (_encProviderRegistered) return;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        _encProviderRegistered = true;
    }

    /// <summary>读文件并检测编码（UTF-8 含 BOM / UTF-8 / GB18030），返回文本与编码信息。</summary>
    public static (string text, string encoding, bool hasBom) ReadText(string path)
    {
        EnsureEncodings();
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "utf-8", true);
        try
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return (strict.GetString(bytes), "utf-8", false);
        }
        catch (DecoderFallbackException) { }
        try
        {
            var gbk = Encoding.GetEncoding("GB18030");
            return (gbk.GetString(bytes), "gb18030", false);
        }
        catch { }
        return (Encoding.UTF8.GetString(bytes), "utf-8", false); // 最后兜底（可能有替换符）
    }

    // ---------------- 补丁构建 ----------------

    /// <summary>为一批改动生成补丁（含差异预览信息）。</summary>
    public static PatchResult Build(string workdir, IEnumerable<Change> changes)
    {
        var result = new PatchResult();
        string rootFull = Path.GetFullPath(workdir);

        // ---- CSS 回写支撑：惰性扫描工程内 .css 并解析规则，供样式属性分流判定 ----
        var cssCache = new Dictionary<string, List<CssPatcher.CssRule>>(StringComparer.OrdinalIgnoreCase);
        bool cssScanned = false;
        var cssPatchMap = new Dictionary<string, FilePatch>(StringComparer.OrdinalIgnoreCase);

        CssPatcher.CssRule? FindUniqueCssRule(List<HtmlLocator.Element> docRoots, HtmlLocator.Element el, string prop)
        {
            if (!cssScanned)
            {
                cssScanned = true;
                foreach (var cssPath in EnumerateCssFiles(rootFull))
                {
                    try
                    {
                        var (cssText, _, _) = ReadText(cssPath);
                        cssCache[cssPath] = CssPatcher.Parse(cssText, cssPath);
                    }
                    catch { /* 单个 CSS 读取失败不阻塞其余文件 */ }
                }
            }
            if (cssCache.Count == 0) return null;
            var engine = new CssPatcher.CssSelectorEngine();
            return CssPatcher.FindUniqueRule(
                cssCache.Values.SelectMany(r => r), engine, docRoots, el, prop);
        }

        FilePatch? GetOrCreateCssFilePatch(string file)
        {
            if (cssPatchMap.TryGetValue(file, out var fp)) return fp;
            try
            {
                var (cssText, enc2, bom2) = ReadText(file);
                fp = new FilePatch { File = file, Encoding = enc2, HasBom = bom2, Original = cssText };
                cssPatchMap[file] = fp;
                return fp;
            }
            catch { return null; }
        }

        // 按页面文件 + 元素分组：同元素的多个属性合并进一个 style 属性改动
        var byFile = new Dictionary<string, Dictionary<string, List<Change>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
        {
            if (string.IsNullOrEmpty(c.PagePath) || string.IsNullOrEmpty(c.ElementPath)) continue;
            if (!byFile.TryGetValue(c.PagePath, out var byElement))
            {
                byElement = new Dictionary<string, List<Change>>(StringComparer.Ordinal);
                byFile[c.PagePath] = byElement;
            }
            if (!byElement.TryGetValue(c.ElementPath, out var list))
            {
                list = new List<Change>();
                byElement[c.ElementPath] = list;
            }
            // 同属性取最新值
            list.RemoveAll(x => x.Prop == c.Prop);
            list.Add(c);
        }

        foreach (var (pagePath, byElement) in byFile)
        {
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(rootFull, pagePath.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch { result.Skipped.Add($"{pagePath}：路径无效"); continue; }
            // 路径穿越防护：必须落在工程目录内（补目录分隔符，
            // 避免 C:\proj2 被当成 C:\proj 的子路径误放行）
            string rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar.ToString())
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                result.Skipped.Add($"{pagePath}：越出工程目录，已跳过");
                continue;
            }
            if (!File.Exists(full))
            {
                result.Skipped.Add($"{pagePath}：文件不存在");
                continue;
            }

            var (text, enc, bom) = ReadText(full);
            var filePatch = new FilePatch { File = full, Encoding = enc, HasBom = bom, Original = text };
            var docRoots = HtmlLocator.Parse(text);

            foreach (var (elementPath, elementChanges) in byElement)
            {
                var element = HtmlLocator.FindByPath(docRoots, elementPath);
                if (element == null)
                {
                    result.Skipped.Add($"{pagePath} · {elementPath}：源码中未找到该元素（可能是脚本生成的结构）");
                    continue;
                }
                // 定位校验：对同元素的每条改动逐条校验（不能只看第一条——
                // 同元素多条改动可能来自不同时刻的快照，混入一条漂移的就会错写该属性）。
                // tag 校验对无 id/class 的元素尤其关键——nth-of-type 路径在兄弟增删后
                // 会指向别的元素，tag 一致才基本可信，不一致绝不落笔。
                var validChanges = new List<Change>();
                foreach (var c in elementChanges)
                {
                    if (!string.IsNullOrEmpty(c.TagAttr) &&
                        !string.Equals(element.Tag, c.TagAttr, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素标签 <{element.Tag}> 与页面 <{c.TagAttr}> 不一致（结构漂移），已跳过");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(c.IdAttr) &&
                        !string.Equals(element.Id, c.IdAttr, StringComparison.Ordinal))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素 id 与页面不一致（结构漂移），已跳过");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(c.ClassAttr) &&
                        !string.Equals(element.ClassAttr.Trim(), c.ClassAttr.Trim(), StringComparison.Ordinal))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素 class 与页面不一致（结构漂移），已跳过");
                        continue;
                    }
                    validChanges.Add(c);
                }
                if (validChanges.Count == 0) continue;

                // --- 样式改动（按属性安全分流）---
                // 内联 style 已声明该属性 → 合并进内联（内联优先级最高，写 CSS 会被盖住）；
                // 否则若工程 CSS 中存在「唯一命中该元素」的规则且它声明了该属性 → 写 CSS 文件
                //（改一个元素不会误伤共享同类/同标签的其他元素）；
                // 找不到安全 CSS 目标 → 回退为 HTML 内联（合并或新增 style 属性）。
                var styleProps = validChanges.Where(c => c.Prop != "text").ToList();
                if (styleProps.Count > 0)
                {
                    var styleRange = HtmlLocator.FindStyleValueRange(text, element);
                    string? inlineStyle = styleRange is { } sr0
                        ? text.Substring(sr0.start, sr0.end - sr0.start)
                        : null;
                    var inlineProps = ParseInlinePropNames(inlineStyle);

                    var inlineMerge = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var cssWrites = new List<(CssPatcher.CssRule Rule, string Prop, string Value)>();
                    foreach (var sp in styleProps)
                    {
                        if (inlineProps.Contains(sp.Prop))
                        {
                            inlineMerge[sp.Prop] = sp.Value;
                            continue;
                        }
                        var rule = FindUniqueCssRule(docRoots, element, sp.Prop);
                        if (rule != null) cssWrites.Add((rule, sp.Prop, sp.Value));
                        else inlineMerge[sp.Prop] = sp.Value;
                    }

                    if (inlineMerge.Count > 0)
                    {
                        if (styleRange is { } sr)
                        {
                            var merged = MergeStyle(text.Substring(sr.start, sr.end - sr.start), inlineMerge);
                            if (!string.Equals(merged, text.Substring(sr.start, sr.end - sr.start), StringComparison.Ordinal))
                            {
                                filePatch.Edits.Add(MakeEdit(text, sr.start, sr.end, merged,
                                    $"样式（{string.Join(", ", inlineMerge.Keys)}）"));
                            }
                        }
                        else
                        {
                            // 源码里没有 style 属性：在开标签 '>' 前插入（自闭合标签插在 '/' 之前）
                            int insertAt = element.OpenEnd;
                            if (insertAt > 0 && text[insertAt - 1] == '/') insertAt--;
                            string styleText = MergeStyle("", inlineMerge);
                            filePatch.Edits.Add(MakeEdit(text, insertAt, insertAt,
                                $" style=\"{EscapeAttr(styleText)}\"",
                                $"样式（新增 style 属性：{string.Join(", ", inlineMerge.Keys)}）"));
                        }
                    }

                    // CSS 部分：按规则聚合为一次声明块编辑（避免同规则多编辑重叠）
                    foreach (var g in cssWrites.GroupBy(w => w.Rule))
                    {
                        var cssFp = GetOrCreateCssFilePatch(g.Key.File);
                        if (cssFp == null) continue;
                        AddCssEdits(cssFp, g.Key,
                            g.ToDictionary(x => x.Prop, x => x.Value, StringComparer.OrdinalIgnoreCase));
                        // 有实际编辑才进入落盘集合（空补丁不参与写前校验）
                        if (cssFp.Edits.Count > 0 && !result.Files.Contains(cssFp))
                            result.Files.Add(cssFp);
                    }
                }

                // --- 文本改动 ---
                var textChange = validChanges.FirstOrDefault(c => c.Prop == "text");
                if (textChange != null)
                {
                    var tr = HtmlLocator.FindFirstTextRange(text, element);
                    if (tr is { } range)
                    {
                        string escaped = EscapeText(textChange.Value);
                        if (!string.Equals(escaped, text.Substring(range.start, range.end - range.start), StringComparison.Ordinal))
                        {
                            filePatch.Edits.Add(MakeEdit(text, range.start, range.end, escaped, "文本"));
                        }
                    }
                    else
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath}：元素无可替换的直接文本（可能全部是子元素），已跳过");
                    }
                }
            }

            if (filePatch.Edits.Count > 0)
            {
                // 重叠防护：同一文件内编辑区间不得重叠
                var sorted = filePatch.Edits.OrderBy(e => e.Start).ToList();
                bool overlap = false;
                for (int i = 1; i < sorted.Count; i++)
                {
                    if (sorted[i].Start < sorted[i - 1].End) { overlap = true; break; }
                }
                if (overlap)
                {
                    result.Skipped.Add($"{pagePath}：检测到重叠编辑，该文件已整体跳过（请刷新后重试）");
                    continue;
                }
                result.Files.Add(filePatch);
            }
        }
        return result;
    }

    // ---------------- CSS 文件回写辅助 ----------------

    /// <summary>枚举工程内全部 .css（排除第三方/构建目录），供 CSS 回写判定。</summary>
    private static IEnumerable<string> EnumerateCssFiles(string workdir)
    {
        string[] excluded =
        {
            $"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}build{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}out{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
            $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
        };
        var files = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(workdir, "*.css", SearchOption.AllDirectories))
            {
                string norm = f.Replace('/', Path.DirectorySeparatorChar);
                if (excluded.Any(e => norm.Contains(e, StringComparison.OrdinalIgnoreCase))) continue;
                files.Add(f);
            }
        }
        catch { /* 目录不可读时按无 CSS 处理 */ }
        return files;
    }

    /// <summary>解析内联 style 值中已声明的属性名（字面级；不展开 padding 等简写）。</summary>
    private static HashSet<string> ParseInlinePropNames(string? inlineStyle)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(inlineStyle)) return set;
        foreach (var part in inlineStyle.Split(';'))
        {
            int c = part.IndexOf(':');
            if (c <= 0) continue;
            var name = part[..c].Trim();
            if (name.Length > 0) set.Add(name);
        }
        return set;
    }

    /// <summary>把一批属性写进一条 CSS 规则：已声明的替换值，未声明的追加到声明块尾部。</summary>
    private static void AddCssEdits(FilePatch fp, CssPatcher.CssRule rule, Dictionary<string, string> props)
    {
        string css = fp.Original;
        var remaining = new Dictionary<string, string>(props, StringComparer.OrdinalIgnoreCase);

        // 1) 替换已声明属性的值区间（同名声明取第一个）
        foreach (var d in rule.Decls)
        {
            if (remaining.Count == 0) break;
            if (!remaining.TryGetValue(d.Prop, out var v)) continue;
            if (!string.Equals(v, d.Value, StringComparison.Ordinal))
            {
                fp.Edits.Add(MakeEdit(css, d.ValueStart, d.ValueEnd, v,
                    $"CSS · {Path.GetFileName(fp.File)} · {rule.SelectorText} · {d.Prop}"));
            }
            remaining.Remove(d.Prop);
        }

        // 2) 追加未声明属性到声明块尾部（插入点为 '}' 前，保持缩进风格）
        if (remaining.Count > 0)
        {
            string block = css.Substring(rule.BlockStart, rule.BlockEnd - rule.BlockStart);
            string tail = block.TrimEnd();
            bool multiline = tail.Contains('\n');
            var parts = remaining.Select(kv => $"{kv.Key}: {kv.Value}").ToList();
            string insert;
            if (tail.Length == 0)
            {
                // 空声明块 {}
                insert = string.Join("; ", parts) + ";";
            }
            else if (multiline)
            {
                string indent = InferIndent(css, rule.BlockStart, rule.BlockEnd);
                bool needSemi = !tail.EndsWith(";");
                // 原文 '}' 前的换行+缩进已在插入点之前，首行直接贴上去
                insert = (needSemi ? ";" : "")
                         + string.Join(";\n" + indent, parts)
                         + ";\n";
            }
            else
            {
                // 单行/压缩块：紧凑插入
                bool needSemi = !tail.EndsWith(";");
                insert = (needSemi ? ";" : "") + string.Join("; ", parts) + ";";
            }
            fp.Edits.Add(MakeEdit(css, rule.BlockEnd, rule.BlockEnd, insert,
                $"CSS · {Path.GetFileName(fp.File)} · {rule.SelectorText} · 新增 {string.Join(", ", remaining.Keys)}"));
        }
    }

    /// <summary>推断 CSS 声明块内使用的缩进（取块内最后一个换行后的前导空白）。</summary>
    private static string InferIndent(string css, int blockStart, int blockEnd)
    {
        int nl = css.LastIndexOf('\n', Math.Max(blockStart, blockEnd - 1));
        if (nl < 0 || nl + 1 >= blockEnd) return "  ";
        int i = nl + 1;
        while (i < blockEnd && (css[i] == ' ' || css[i] == '\t')) i++;
        return i > nl + 1 ? css.Substring(nl + 1, i - nl - 1) : "  ";
    }

    /// <summary>写前逐文件校验并原子落盘。返回 (是否成功, 消息)。</summary>
    public static (bool ok, string message) Apply(PatchResult patch)
    {
        if (patch.Files.Count == 0)
            return (false, "没有可写入的改动");

        // 1) 全量校验：任一文件被外部改动则整体放弃（与 PyQt 版事务语义一致）
        foreach (var fp in patch.Files)
        {
            string current;
            try
            {
                var (text, _, _) = ReadText(fp.File);
                current = text;
            }
            catch (Exception e)
            {
                return (false, $"读取失败：{fp.File}：{e.Message}");
            }
            if (!string.Equals(current, fp.Original, StringComparison.Ordinal))
                return (false, $"文件已被外部修改，放弃回写：{Path.GetFileName(fp.File)}（请刷新后重试）");
        }

        // 2) 应用（同一文件内按位置倒序替换）
        var written = new List<string>();
        foreach (var fp in patch.Files)
        {
            string text = fp.Original;
            foreach (var ed in fp.Edits.OrderByDescending(e => e.Start))
            {
                text = text.Substring(0, ed.Start) + ed.NewText + text.Substring(ed.End);
            }
            try
            {
                EnsureEncodings();
                var enc = fp.Encoding == "gb18030" ? Encoding.GetEncoding("GB18030") : new UTF8Encoding(false);
                var bytes = fp.HasBom && fp.Encoding == "utf-8"
                    ? new UTF8Encoding(true).GetPreamble().Concat(enc.GetBytes(text)).ToArray()
                    : enc.GetBytes(text);
                string tmp = fp.File + ".qscope_tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, fp.File, overwrite: true);
                written.Add(Path.GetFileName(fp.File));
            }
            catch (Exception e)
            {
                return (false, $"写入失败：{fp.File}：{e.Message}（此处已完成的部分文件不回滚，请检查后重试）");
            }
        }
        int total = patch.TotalEdits;
        return (true, $"已写入 {total} 处改动（{string.Join("、", written)}）");
    }

    // ---------------- 内部工具 ----------------

    private static Edit MakeEdit(string original, int start, int end, string newText, string note)
    {
        var (oldLine, _) = GetLinePreview(original, start, end, isInsert: start == end);
        return new Edit
        {
            Start = start,
            End = end,
            NewText = newText,
            Note = note,
            OldLinePreview = oldLine,
            NewLinePreview = BuildNewLinePreview(original, start, end, newText),
        };
    }

    /// <summary>取改动所在行的原文（截断）。</summary>
    private static (string line, int lineStart) GetLinePreview(string text, int start, int end, bool isInsert)
    {
        int anchor = Math.Min(start, Math.Max(0, text.Length - 1));
        int ls = text.LastIndexOf('\n', Math.Max(0, anchor - 1)) + 1;
        int le = text.IndexOf('\n', anchor);
        if (le < 0) le = text.Length;
        string line = text.Substring(ls, le - ls).TrimEnd('\r');
        if (line.Length > 200) line = line[..200] + "…";
        return (line, ls);
    }

    /// <summary>用原文 + 改动合成「新行」用于预览。</summary>
    private static string BuildNewLinePreview(string text, int start, int end, string newText)
    {
        int anchor = Math.Min(start, Math.Max(0, text.Length - 1));
        int ls = text.LastIndexOf('\n', Math.Max(0, anchor - 1)) + 1;
        int le = text.IndexOf('\n', anchor);
        if (le < 0) le = text.Length;
        string newLine = text.Substring(ls, Math.Max(0, start - ls))
                         + newText
                         + text.Substring(Math.Min(end, le), Math.Max(0, le - end));
        newLine = newLine.TrimEnd('\r');
        if (newLine.Length > 200) newLine = newLine[..200] + "…";
        return newLine;
    }

    /// <summary>把新属性并入已有 CSS 声明串（同名覆盖、保持原顺序、歧义时保留原声明在前）。</summary>
    private static string MergeStyle(string oldValue, Dictionary<string, string> props)
    {
        var order = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (oldValue ?? "").Split(';'))
        {
            var p = part.Trim();
            if (p.Length == 0) continue;
            int c = p.IndexOf(':');
            if (c <= 0) continue;
            var k = p[..c].Trim();
            var v = p[(c + 1)..].Trim();
            if (!map.ContainsKey(k)) order.Add(k);
            map[k] = v;
        }
        foreach (var kv in props)
        {
            if (!map.ContainsKey(kv.Key)) order.Add(kv.Key);
            map[kv.Key] = kv.Value;
        }
        return string.Join("; ", order.Select(k => $"{k}: {map[k]}")) + ";";
    }

    private static string EscapeAttr(string s)
        => s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeText(string s)
        => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
