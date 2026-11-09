// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;

namespace QScope.Arch.Html;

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
        public string PagePath { get; set; } = "";
        public string ElementPath { get; set; } = "";
        public string Prop { get; set; } = "";
        public string Value { get; set; } = "";
        /// <summary>
        /// true 表示这是 **HTML 属性**改动（placeholder/alt/href/target…）而不是样式属性：
        /// 回写时写进标签（新增或替换该属性），不进 style。
        /// </summary>
        public bool IsAttribute { get; set; }
        public string IdAttr { get; set; } = "";
        public string ClassAttr { get; set; } = "";
        public string TagAttr { get; set; } = "";
        public bool HasIdentitySnapshot { get; set; }
        public List<HtmlLocator.ElementIdentity> IdentityPath { get; set; } = new();

        // ---- React 定位（非空 = 这条改动回写走 JsxPatcher，见 JsxPatcher.Build）----
        /// <summary>反解后的 JSX 源文件绝对路径（React18 直出或 React19 sourcemap 反解）。</summary>
        public string? JsxResolvedFile { get; set; }
        /// <summary>JSX 源码行号（1-based，指向元素起始标签的 '&lt;'）。</summary>
        public int JsxResolvedLine { get; set; }
        /// <summary>JSX 源码列号（1-based）。</summary>
        public int JsxResolvedCol { get; set; }
        /// <summary>React 组件名（Skipped 提示与预览里显示）。</summary>
        public string? ComponentName { get; set; }
        /// <summary>
        /// 前端框架类型："react"（缺省）/ "vue"（SFC 组件级定位，回写走模板特征匹配分支）。
        /// </summary>
        public string JsxKind { get; set; } = "react";
        /// <summary>
        /// React 19 的转译模块 URL（保存后向 dev server 重新请求做转译校验——
        /// 转译失败说明写出了语法错误，告警提示从改动历史回退）。
        /// React 18 直出路径没有 URL，不做此校验（备份历史兜底）。
        /// </summary>
        public string? JsxModuleUrl { get; set; }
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
        public string Root { get; set; } = "";
        public List<FilePatch> Files { get; set; } = new();
        public List<string> Skipped { get; set; } = new();
        /// <summary>不影响落盘、但用户应该知道的事（如疑似 Tailwind 工程的内联落盘提示）。</summary>
        public List<string> Warnings { get; set; } = new();
        public int TotalEdits => Files.Sum(f => f.Edits.Count);
    }

    // ---------------- 编码 ----------------

    private static bool _encProviderRegistered;

    private static void EnsureEncodings()
    {
        if (_encProviderRegistered) return;
        // GBK/GB18030 这类代码页要靠它注册；注册失败的后果是这类文件被当 UTF-8 读成乱码，
        // 进而把乱码写回去。实际在 Windows + .NET 上不会失败，但失败时没有兜底手段，
        // 所以这里只留注释说明风险，不做假动作。
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { /* 见上 */ }
        _encProviderRegistered = true;
    }

    /// <summary>读网页文件并严格检测编码；不确定时拒绝回写，避免替换字符破坏源码。</summary>
    public static (string text, string encoding, bool hasBom) ReadText(string path)
        => DecodeText(path, File.ReadAllBytes(path));

    private static (string text, string encoding, bool hasBom) DecodeText(string path, byte[] bytes)
    {
        EnsureEncodings();
        if (bytes.Length >= 4 && ((bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0) ||
                                  (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)))
            throw new InvalidDataException("不支持 UTF-32 编码");
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3), "utf-8", true);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2), "utf-16le", true);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return (new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2), "utf-16be", true);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
            throw new InvalidDataException("无 BOM 的文本包含 NUL 字节，编码不安全；已拒绝回写");

        // HTML 看 <meta charset>；CSS 看开头的 @charset "..."。两者都是文件自己声明的编码，
        // 声明了就按其读取（而不是猜 GB18030），否则中文 GBK 样式表会被整份拒绝回写。
        string? declared = IsHtmlFile(path)
            ? DetectHtmlCharset(bytes)
            : IsCssFile(path) ? DetectCssCharset(bytes) : null;
        if (declared != null)
        {
            try
            {
                var enc = Encoding.GetEncoding(declared, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return (enc.GetString(bytes), enc.WebName, false);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"文件声明了无法安全读取的编码 {declared}", ex);
            }
        }

        try
        {
            return (new UTF8Encoding(false, true).GetString(bytes), "utf-8", false);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("文件不是有效 UTF-8，且未声明可识别的 charset；为避免损坏源码已拒绝回写", ex);
        }
    }

    private static bool IsHtmlFile(string path)
        => Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase) ||
           Path.GetExtension(path).Equals(".htm", StringComparison.OrdinalIgnoreCase);

    private static bool IsCssFile(string path)
        => Path.GetExtension(path).Equals(".css", StringComparison.OrdinalIgnoreCase);

    /// <summary>取 CSS 开头的 @charset "xxx"; 声明（必须位于文件最前，规范如此）。</summary>
    private static string? DetectCssCharset(byte[] bytes)
    {
        string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        var m = System.Text.RegularExpressions.Regex.Match(head,
            "^\\s*@charset\\s+[\"']([A-Za-z0-9._:-]+)[\"']\\s*;",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? DetectHtmlCharset(byte[] bytes)
    {
        string header = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024));
        var roots = HtmlLocator.Parse(header);
        string? found = null;
        void Walk(IEnumerable<HtmlLocator.Element> elements)
        {
            foreach (var el in elements)
            {
                if (found == null && el.Tag.Equals("meta", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(el.CharsetAttr)) found = el.CharsetAttr.Trim();
                    else if (el.HttpEquivAttr.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                    {
                        var match = System.Text.RegularExpressions.Regex.Match(el.ContentAttr,
                            @"(?:^|[;\s])charset\s*=\s*['""]?\s*([A-Za-z0-9._:-]+)",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                        if (match.Success) found = match.Groups[1].Value;
                    }
                }
                Walk(el.Children);
            }
        }
        Walk(roots);
        return found;
    }

    private static Encoding GetEncoding(string name) => name switch
    {
        "utf-8" => new UTF8Encoding(false, true),
        "utf-16le" => new UnicodeEncoding(false, false, true),
        "utf-16be" => new UnicodeEncoding(true, false, true),
        _ => Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };

    // ---------------- 补丁构建 ----------------

    /// <summary>为一批改动生成补丁（含差异预览信息）。</summary>
    public static PatchResult Build(string workdir, IEnumerable<Change> changes)
    {
        var rootFull = Path.GetFullPath(workdir);
        var result = new PatchResult { Root = rootFull };
        var cssPatchMap = new Dictionary<string, FilePatch>(StringComparer.OrdinalIgnoreCase);

        // React 定位的改动分流给 JsxPatcher（产出同一个 FilePatch/Edit 结构，
        // 差异预览 / 写前校验 / 原子落盘 / 备份历史管线完全复用，零新机制）。
        // 没有定位的改动（静态 HTML / CSS）走下面的既有路径——React 工程里
        // index.html 自身的改动也是这条路，两边互不干扰。
        var allChanges = changes as IList<Change> ?? changes.ToList();
        var jsxChanges = allChanges.Where(c => !string.IsNullOrEmpty(c.JsxResolvedFile)).ToList();
        if (jsxChanges.Count > 0) JsxPatcher.Build(jsxChanges, workdir, result);
        if (jsxChanges.Count == allChanges.Count) return result;
        changes = allChanges.Where(c => string.IsNullOrEmpty(c.JsxResolvedFile));

        CssPatcher.CssRule? FindUniqueCssRule(List<HtmlLocator.Element> docRoots, HtmlLocator.Element el,
            string prop, List<CssPatcher.CssRule> rules)
        {
            if (rules.Count == 0) return null;
            return CssPatcher.FindUniqueRule(rules, new CssPatcher.CssSelectorEngine(), docRoots, el, prop);
        }

        FilePatch? GetOrCreateCssFilePatch(string file)
        {
            if (cssPatchMap.TryGetValue(file, out var fp)) return fp;
            try
            {
                if (!IsSafePath(rootFull, file)) return null;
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
            // 跨文档路径（shadow DOM / iframe 内容，cssPath 用 " >>> " 标记边界）：
            // shadow 内容是脚本渲染的、源码里根本没有；iframe 内容在另一个文档里，
            // 对应哪个文件与哪段源码都不是本页能回答的。如实跳过，不猜。
            if (c.ElementPath.Contains(">>>", StringComparison.Ordinal))
            {
                result.Skipped.Add($"{c.PagePath} · {c.ElementPath} · {c.Prop}：Shadow DOM / iframe "
                    + "内容不在本页源码里（脚本渲染或另一文档），无法回写；页面上的实时效果保留");
                continue;
            }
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
            if (!TryResolveProjectPath(rootFull, rootFull, pagePath, out string full) || !IsSafePath(rootFull, full))
            {
                result.Skipped.Add($"{pagePath}：路径越界或包含链接，已跳过");
                continue;
            }
            if (!File.Exists(full))
            {
                result.Skipped.Add($"{pagePath}：文件不存在");
                continue;
            }

            string text;
            string enc;
            bool bom;
            try { (text, enc, bom) = ReadText(full); }
            catch (Exception ex)
            {
                result.Skipped.Add($"{pagePath}：编码或读取不安全，已跳过（{ex.Message}）");
                continue;
            }
            var filePatch = new FilePatch { File = full, Encoding = enc, HasBom = bom, Original = text };
            var docRoots = HtmlLocator.Parse(text);
            var cssRules = LoadLinkedCssRules(rootFull, full, docRoots);

            foreach (var (elementPath, elementChanges) in byElement)
            {
                var element = HtmlLocator.FindByPath(docRoots, elementPath);
                if (element == null)
                {
                    result.Skipped.Add($"{pagePath} · {elementPath}：源码中未找到该元素（可能是脚本生成的结构）");
                    continue;
                }
                var validChanges = new List<Change>();
                foreach (var c in elementChanges)
                {
                    if (c.HasIdentitySnapshot &&
                        !ReferenceEquals(HtmlLocator.FindByPath(docRoots, elementPath, c.IdentityPath), element))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：CSS 路径位置上的元素身份与运行时快照不一致（结构漂移），已跳过");
                        continue;
                    }
                    if ((c.HasIdentitySnapshot || !string.IsNullOrEmpty(c.TagAttr)) &&
                        !string.Equals(element.Tag, c.TagAttr, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素标签 <{element.Tag}> 与页面 <{c.TagAttr}> 不一致（结构漂移），已跳过");
                        continue;
                    }
                    if ((c.HasIdentitySnapshot || !string.IsNullOrEmpty(c.IdAttr)) &&
                        !string.Equals(element.Id, c.IdAttr, StringComparison.Ordinal))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素 id 与页面不一致（结构漂移），已跳过");
                        continue;
                    }
                    if ((c.HasIdentitySnapshot || !string.IsNullOrEmpty(c.ClassAttr)) &&
                        !string.Equals(element.ClassAttr, c.ClassAttr, StringComparison.Ordinal))
                    {
                        result.Skipped.Add($"{pagePath} · {elementPath} · {c.Prop}：源码元素 class 与页面不一致（结构漂移），已跳过");
                        continue;
                    }
                    validChanges.Add(c);
                }
                if (validChanges.Count == 0) continue;

                // --- Tailwind / 工具类工程提示 ---
                // 工具类工程里 FindUniqueCssRule 几乎必失败，改动全部落内联 style；
                // 内联虽优先级高，但与构建产物脱节，用户应当知情。
                if (validChanges.Count > 0
                    && LooksLikeUtilityClasses(validChanges[0].ClassAttr))
                {
                    string warnKey = $"tailwind:{elementPath}";
                    if (!result.Warnings.Any(w => w.StartsWith(warnKey)))
                        result.Warnings.Add($"{warnKey}|{elementPath} 的 class 疑似 Tailwind/工具类，"
                            + "本次改动以内联样式落盘，可能与构建产物叠加或脱节，保存后建议复核页面");
                }

                // --- 样式改动（按属性安全分流）---
                // 内联 style 已声明该属性 → 合并进内联（内联优先级最高，写 CSS 会被盖住）；
                // 否则若工程 CSS 中存在「唯一命中该元素」的规则且它声明了该属性 → 写 CSS 文件
                //（改一个元素不会误伤共享同类/同标签的其他元素）；
                // 找不到安全 CSS 目标 → 回退为 HTML 内联（合并或新增 style 属性）。
                // hover: 前缀的属性走悬浮态分支（内联 style 表达不了伪类，
                // 混进来会写出 style="hover:color: …" 这种垃圾）
                var styleProps = validChanges.Where(c => !c.IsAttribute && c.Prop != "text"
                    && !c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase)).ToList();
                if (styleProps.Count > 0)
                {
                    var styleRange = HtmlLocator.FindStyleValueRange(text, element);
                    string? inlineStyle = styleRange is { } sr0
                        ? System.Net.WebUtility.HtmlDecode(text.Substring(sr0.start, sr0.end - sr0.start))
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
                        var rule = FindUniqueCssRule(docRoots, element, sp.Prop, cssRules);
                        if (rule != null) cssWrites.Add((rule, sp.Prop, sp.Value));
                        else inlineMerge[sp.Prop] = sp.Value;
                    }

                    if (inlineMerge.Count > 0)
                    {
                        if (styleRange is { } sr)
                        {
                            var merged = MergeStyle(inlineStyle ?? "", inlineMerge);
                            if (!string.Equals(merged, inlineStyle, StringComparison.Ordinal))
                            {
                                char quote = HtmlLocator.FindAttrQuote(text, element, "style");
                                string escaped = quote == '\0'
                                    ? "\"" + EscapeAttr(merged) + "\""
                                    : EscapeAttr(merged, quote);
                                filePatch.Edits.Add(MakeEdit(text, sr.start, sr.end, escaped,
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

                // --- 悬浮态（:hover）---
                // 内联 style 表达不了伪类，:hover 只能写进 CSS 文件。选择器必须能
                // **唯一圈定这个元素**：只有 #id 做得到（tag.class 会波及共享类名的
                // 其他元素，与普通样式的安全边界一致），没有 id 就明确跳过——
                // 页面里注入的实时效果仍然保留，只是不回写。
                // 属性名形如 "hover:background-color"，冒号后面才是真实属性。
                var hoverChanges = validChanges.Where(c => !c.IsAttribute
                    && c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase)).ToList();
                if (hoverChanges.Count > 0)
                {
                    foreach (var hc in hoverChanges.Where(h => string.IsNullOrWhiteSpace(h.IdAttr)))
                    {
                        result.Skipped.Add($"{pagePath} · {hc.ElementPath} · {hc.Prop}：元素没有 id，"
                            + ":hover 规则会波及同类元素，已跳过回写（页面上的实时效果保留）");
                    }
                    foreach (var hc in hoverChanges.Where(h => !string.IsNullOrWhiteSpace(h.IdAttr)
                              && string.IsNullOrWhiteSpace(h.Value)))
                    {
                        result.Skipped.Add($"{pagePath} · {hc.ElementPath} · {hc.Prop}：置空暂不支持从"
                            + "源码规则里删声明（页面里已清除），保存时忽略这条");
                    }

                    foreach (var g in hoverChanges.Where(h => !string.IsNullOrWhiteSpace(h.IdAttr)
                                  && !string.IsNullOrWhiteSpace(h.Value))
                                  .GroupBy(h => "#" + h.IdAttr!.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        string sel = g.Key;
                        var decls = g.ToDictionary(
                            h => h.Prop.Substring("hover:".Length),
                            h => h.Value,
                            StringComparer.OrdinalIgnoreCase);

                        // 1) 已有同选择器的 :hover 规则 → 合并声明（和普通样式同一套编辑逻辑）
                        var hoverRule = cssRules.FirstOrDefault(r =>
                            string.Equals(r.SelectorText.Trim(), sel + ":hover",
                                StringComparison.OrdinalIgnoreCase));
                        // 2) 有基础规则 → 紧跟其后追加（用户在 CSS 里能就近看到）
                        // 3) 什么都没有 → 追加到页面链接的第一张样式表末尾
                        CssPatcher.CssRule? target = hoverRule
                            ?? cssRules.FirstOrDefault(r =>
                                string.Equals(r.SelectorText.Trim(), sel,
                                    StringComparison.OrdinalIgnoreCase));
                        if (target != null)
                        {
                            var cssFp = GetOrCreateCssFilePatch(target.File);
                            if (cssFp == null)
                            {
                                result.Skipped.Add($"{pagePath} · {sel}:hover：样式表无法安全读取，已跳过");
                                continue;
                            }
                            if (hoverRule != null)
                                AddCssEdits(cssFp, hoverRule, decls);
                            else
                                AppendHoverRule(cssFp, target, sel, decls);
                            if (cssFp.Edits.Count > 0 && !result.Files.Contains(cssFp))
                                result.Files.Add(cssFp);
                            continue;
                        }
                        var anyCss = cssRules.FirstOrDefault();
                        if (anyCss == null)
                        {
                            result.Skipped.Add($"{pagePath} · {sel}:hover：页面没有链接任何样式文件，改动只在页面里生效");
                            continue;
                        }
                        var tailFp = GetOrCreateCssFilePatch(anyCss.File);
                        if (tailFp == null)
                        {
                            result.Skipped.Add($"{pagePath} · {sel}:hover：样式表无法安全读取，已跳过");
                            continue;
                        }
                        AppendHoverRuleAtEnd(tailFp, sel, decls);
                        if (!result.Files.Contains(tailFp)) result.Files.Add(tailFp);
                    }
                }

                // --- 属性改动（placeholder / alt / href / target…）---
                // 属性改动不进 style：有该属性就替换值，没有就在开标签 '>' 前插入
                // （自闭合标签插在 '/' 之前，与 style 的插入方式一致）。
                foreach (var ap in validChanges.Where(c => c.IsAttribute))
                {
                    var ar = HtmlLocator.FindAttrValueRange(text, element, ap.Prop);
                    if (ar is { } range)
                    {
                        char aq = HtmlLocator.FindAttrQuote(text, element, ap.Prop);
                        string escaped = aq == '\0'
                            ? "\"" + EscapeAttr(ap.Value) + "\""
                            : EscapeAttr(ap.Value, aq);
                        if (!string.Equals(escaped, text.Substring(range.start, range.end - range.start), StringComparison.Ordinal))
                            filePatch.Edits.Add(MakeEdit(text, range.start, range.end, escaped, $"属性 {ap.Prop}"));
                    }
                    else
                    {
                        int insertAt = element.OpenEnd;
                        if (insertAt > 0 && text[insertAt - 1] == '/') insertAt--;
                        filePatch.Edits.Add(MakeEdit(text, insertAt, insertAt,
                            $" {ap.Prop}=\"{EscapeAttr(ap.Value)}\"", $"属性 {ap.Prop}（新增）"));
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

    private static List<CssPatcher.CssRule> LoadLinkedCssRules(string root, string pageFile,
        List<HtmlLocator.Element> docRoots)
    {
        var rules = new List<CssPatcher.CssRule>();
        var pending = new Queue<(string BaseDirectory, string Reference)>();
        foreach (var href in HtmlLocator.FindStylesheetLinks(docRoots))
            pending.Enqueue((Path.GetDirectoryName(pageFile)!, href));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            var (baseDirectory, reference) = pending.Dequeue();
            if (!TryResolveProjectPath(root, baseDirectory, reference, out var cssFile, rejectTraversal: false) ||
                !IsSafePath(root, cssFile) || !Path.GetExtension(cssFile).Equals(".css", StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(cssFile)) continue;
            try
            {
                var (cssText, _, _) = ReadText(cssFile);
                rules.AddRange(CssPatcher.Parse(cssText, cssFile));
                foreach (var import in CssPatcher.FindImports(cssText))
                    pending.Enqueue((Path.GetDirectoryName(cssFile)!, import));
            }
            catch { /* 无法安全读取的样式表不作为回写目标 */ }
        }
        return rules;
    }

    private static bool TryResolveProjectPath(string root, string baseDirectory, string reference, out string full,
        bool rejectTraversal = true)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(reference) || reference.Contains('\\') || reference.Contains('\0')) return false;
        int suffix = reference.IndexOfAny(new[] { '?', '#' });
        if (suffix >= 0) reference = reference[..suffix];
        if (reference.Length == 0) return false;
        string decoded = reference;
        try
        {
            for (int i = 0; i < 5; i++)
            {
                var next = Uri.UnescapeDataString(decoded);
                if (next == decoded) break;
                decoded = next;
            }
        }
        catch { return false; }
        if (decoded.Contains('%') || decoded.Contains('\\') || decoded.Contains('\0') || decoded.Contains(':')) return false;
        bool siteRooted = decoded.StartsWith('/');
        if (decoded.StartsWith("//", StringComparison.Ordinal)) return false;
        if (siteRooted) decoded = decoded[1..];
        if (Path.IsPathRooted(decoded)) return false;
        var parts = decoded.Split('/');
        if (parts.Any(p => p.Length == 0) ||
            (rejectTraversal && parts.Any(p => p == "." || p == ".."))) return false;
        try
        {
            string rootFull = Path.GetFullPath(root);
            string baseFull = siteRooted ? rootFull : Path.GetFullPath(baseDirectory);
            if (!IsWithinRoot(rootFull, baseFull)) return false;
            full = Path.GetFullPath(Path.Combine(baseFull, decoded.Replace('/', Path.DirectorySeparatorChar)));
            return IsWithinRoot(rootFull, full);
        }
        catch { return false; }
    }

    private static bool IsWithinRoot(string root, string full)
    {
        string rootFull = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullPath = Path.GetFullPath(full)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // 允许「就是根目录本身」：TryResolveProjectPath 会以工程根作为基准目录来解析
        // 页面相对路径（如 index.html），此时 base 与 root 相等。若只认严格子路径，
        // 所有页面级回写都会被误判为「越界」而整体跳过。
        if (string.Equals(rootFull, fullPath, StringComparison.OrdinalIgnoreCase)) return true;
        return fullPath.StartsWith(rootFull + Path.DirectorySeparatorChar,
                                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafePath(string root, string full)
    {
        if (!IsWithinRoot(root, full)) return false;
        // 只检查**工程目录内部**的每一段是否为链接/联接点 —— 那才是「绕过根目录跑到外面」的
        // 真实风险。工程根自身是 junction / 符号链接（部分 OneDrive、重定向的用户目录）
        // 属于用户主动选择的工程位置，拒掉会让整个网页模式静默失效。
        string current = Path.GetFullPath(root);
        string relative = Path.GetRelativePath(current, Path.GetFullPath(full));
        foreach (var part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !Directory.Exists(current)) return false;
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            catch { return false; }
        }
        return true;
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
    public static void AddCssEdits(FilePatch fp, CssPatcher.CssRule rule, Dictionary<string, string> props)  // public：JsxPatcher CSS 回退通道复用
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
                // 插入点是 '}' 的位置。原文若写成「声明;\n}」则最后一个换行后**没有**缩进，
                // 新声明的首行必须自己补上 indent，否则会顶格写（其余行靠 Join 的 "\n"+indent 缩进）。
                string lead = HasTrailingIndent(css, rule.BlockStart, rule.BlockEnd) ? "" : indent;
                insert = (needSemi ? ";" : "")
                         + lead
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

    /// <summary>插入点（'}' 位置）之前的最后一个换行之后是否已有缩进空白。</summary>
    private static bool HasTrailingIndent(string css, int blockStart, int blockEnd)
    {
        int nl = css.LastIndexOf('\n', Math.Max(blockStart, blockEnd - 1));
        if (nl < 0 || nl + 1 >= blockEnd) return false;
        for (int i = nl + 1; i < blockEnd; i++)
            if (css[i] != ' ' && css[i] != '\t') return false;
        return true;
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

    /// <summary>写前逐文件校验并以多文件事务方式落盘。返回 (是否成功, 消息)。</summary>
    public static (bool ok, string message) Apply(PatchResult patch)
    {
        if (patch.Files.Count == 0) return (false, "没有可写入的改动");
        if (string.IsNullOrWhiteSpace(patch.Root)) return (false, "缺少工程根目录，拒绝回写");

        var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var outputs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var fp in patch.Files)
            {
                if (!IsSafePath(patch.Root, fp.File))
                    return (false, $"目标路径包含符号链接/越界路径，拒绝回写：{fp.File}");
                var bytes = File.ReadAllBytes(fp.File);
                originals.Add(fp.File, bytes);
                var (current, _, _) = DecodeText(fp.File, bytes);
                if (!string.Equals(current, fp.Original, StringComparison.Ordinal))
                    return (false, $"文件已被外部修改，放弃回写：{Path.GetFileName(fp.File)}（请刷新后重试）");

                string text = fp.Original;
                foreach (var ed in fp.Edits.OrderByDescending(e => e.Start))
                {
                    if (ed.Start < 0 || ed.End < ed.Start || ed.End > text.Length)
                        return (false, $"补丁位置无效，拒绝回写：{Path.GetFileName(fp.File)}");
                    text = text.Substring(0, ed.Start) + ed.NewText + text.Substring(ed.End);
                }

                // CSS 侧的结构闸门（等价于 PyQt 侧的 ast.parse）：规则块被切开、
                // 声明插到块外这类错误生成阶段拦不住，但它们会让样式静默失效。
                if (fp.File.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                {
                    var (cssOk, cssWhy) = CssPatcher.ValidateStructure(text, fp.Original);
                    if (!cssOk)
                        return (false, $"回写会破坏 CSS 结构，已拒绝写入：{Path.GetFileName(fp.File)}（{cssWhy}）");
                }

                outputs.Add(fp.File, EncodeText(text, fp.Encoding, fp.HasBom));
            }
        }
        catch (Exception e)
        {
            return (false, $"写入前校验失败：{e.Message}");
        }

        var replaced = new List<string>();
        try
        {
            foreach (var fp in patch.Files)
            {
                if (!IsSafePath(patch.Root, fp.File))
                    throw new IOException($"目标路径在写入期间变成链接或越界：{fp.File}");
                AtomicWrite(fp.File, outputs[fp.File]);
                replaced.Add(fp.File);
            }
        }
        catch (Exception writeError)
        {
            var rollbackErrors = new List<string>();
            foreach (var file in replaced.AsEnumerable().Reverse())
            {
                try
                {
                    if (!IsSafePath(patch.Root, file)) throw new IOException("目标路径变成链接或越界");
                    AtomicWrite(file, originals[file]);
                }
                catch (Exception rollbackError) { rollbackErrors.Add($"{Path.GetFileName(file)}：{rollbackError.Message}"); }
            }
            string rollback = rollbackErrors.Count == 0
                ? "已还原所有已替换文件"
                : "部分还原失败：" + string.Join("；", rollbackErrors);
            return (false, $"写入失败：{writeError.Message}；{rollback}");
        }

        int total = patch.TotalEdits;
        return (true, $"已写入 {total} 处改动（{string.Join("、", patch.Files.Select(f => Path.GetFileName(f.File)))}）");
    }

    private static byte[] EncodeText(string text, string encodingName, bool hasBom)
    {
        EnsureEncodings();
        var enc = GetEncoding(encodingName);
        var content = enc.GetBytes(text);
        if (!hasBom) return content;
        byte[] preamble = encodingName switch
        {
            "utf-8" => new UTF8Encoding(true).GetPreamble(),
            "utf-16le" => new UnicodeEncoding(false, true, true).GetPreamble(),
            "utf-16be" => new UnicodeEncoding(true, true, true).GetPreamble(),
            _ => enc.GetPreamble(),
        };
        return preamble.Concat(content).ToArray();
    }

    private static void AtomicWrite(string file, byte[] bytes)
    {
        string tmp = file + ".qscope_tmp_" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes, 0, bytes.Length);
            File.Move(tmp, file, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 临时文件残留不影响结果，下次同路径会覆盖 */ }
        }
    }

    // ---------------- 工具类工程检测（Tailwind 等） ----------------

    private static readonly System.Text.RegularExpressions.Regex _utilitySpacing =
        new(@"^(p|px|py|pt|pb|pl|pr|m|mx|my|mt|mb|ml|mr|gap|w|h|min-w|min-h|max-w|max-h|top|bottom|left|right|inset|z)-\d",
            System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// 疑似 Tailwind / 工具类 class（启发式，**宁漏勿误**）：
    /// - 任意值语法（`bg-[#123456]`、`w-[40px]`）——几乎独占 Tailwind，命中 1 个就算；
    /// - 间距/尺寸类前缀 + 数字（`p-4`、`w-full` 前缀 + 数字）——命中 ≥2 个才算
    ///   （单个 `p-4` 也可能是用户自己的普通 class 名，两个以上几乎只有工具类库会这么起名）。
    /// 误报的代价只是多一行提示；漏报的代价是用户不知道改动与构建产物脱节。
    /// </summary>
    public static bool LooksLikeUtilityClasses(string? classAttr)
    {
        if (string.IsNullOrWhiteSpace(classAttr)) return false;
        int hits = 0;
        foreach (var token in classAttr.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = token.Trim();
            if (t.Contains("-[") && t.EndsWith("]")) return true;
            if (_utilitySpacing.IsMatch(t)) hits++;
        }
        return hits >= 2;
    }

    // ---------------- 内部工具 ----------------

    /// <summary>悬浮态规则的缩进与换行跟随目标文件（CRLF/LF、两空格缩进）。</summary>
    private static string BuildHoverRuleText(string css, string sel,
        Dictionary<string, string> decls, bool withLeadingBlank)
    {
        string nl = css.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var sb = new System.Text.StringBuilder();
        if (withLeadingBlank)
        {
            sb.Append(nl);
            if (css.Length > 0 && !css.EndsWith("\n", StringComparison.Ordinal)) sb.Append(nl);
        }
        sb.Append(sel).Append(":hover {").Append(nl);
        foreach (var kv in decls)
            sb.Append("  ").Append(kv.Key).Append(": ").Append(kv.Value).Append(';').Append(nl);
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>在基础规则之后插入一条 `sel:hover` 规则（用户在 CSS 里能就近看到）。</summary>
    private static void AppendHoverRule(FilePatch fp, CssPatcher.CssRule baseRule,
        string sel, Dictionary<string, string> decls)
    {
        string css = fp.Original;
        int at = Math.Min(baseRule.BlockEnd + 1, css.Length);
        fp.Edits.Add(MakeEdit(css, at, at,
            BuildHoverRuleText("", sel, decls, withLeadingBlank: true),
            $"CSS · {Path.GetFileName(fp.File)} · 新增 {sel}:hover"));
    }

    /// <summary>页面没有任何相关规则时，追加到样式表末尾。</summary>
    public static void AppendHoverRuleAtEnd(FilePatch fp, string sel, Dictionary<string, string> decls)  // public：JsxPatcher CSS 回退通道复用
    {
        string css = fp.Original;
        fp.Edits.Add(MakeEdit(css, css.Length, css.Length,
            BuildHoverRuleText(css, sel, decls, withLeadingBlank: true),
            $"CSS · {Path.GetFileName(fp.File)} · 末尾新增 {sel}:hover"));
    }

    public static Edit MakeEdit(string original, int start, int end, string newText, string note)  // public：JsxPatcher 的 Vue 分支复用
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

    /// <summary>把新属性并入已有 CSS 声明串（同名覆盖、保持原顺序、歧义时保留原声明在前）。public：JsxPatcher 的 Vue 分支复用。</summary>
    public static string MergeStyle(string oldValue, Dictionary<string, string> props)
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

    public static string EscapeAttr(string s) => EscapeAttr(s, '"');  // public：JsxPatcher 的 Vue 分支复用

    public static string EscapeAttr(string s, char quote)
    {
        var escaped = s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        return quote == '\'' ? escaped.Replace("'", "&#39;") : escaped.Replace("\"", "&quot;");
    }

    private static string EscapeText(string s)
        => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
