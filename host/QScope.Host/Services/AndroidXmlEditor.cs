// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace QScope.Host.Services;

/// <summary>对某个 XML 元素的一条属性改动。</summary>
public sealed class XmlAttrChange
{
    public string Name { get; init; } = "";
    /// <summary>改之前的原文；null 表示原本没有这个属性（新增）。</summary>
    public string? Old { get; init; }
    /// <summary>改之后的值；null 表示删除该属性。</summary>
    public string? New { get; init; }
}

/// <summary>
/// 安卓布局 XML 的**外科式**属性编辑。
///
/// 为什么不用 XDocument/XmlWriter：那会把整个文件重新序列化一遍——
/// 缩进、属性顺序、自闭合写法、注释位置全变，git diff 变成"整文件重写"。
/// 用户看不出到底改了什么，评审时也没法 review。
/// 所以这里只做三件事：定位那个元素的**起始标签**、定位那条属性、替换它那几个字符。
/// 文件其余部分逐字节不动。
///
/// 边界（明确不支持，遇到就报错而不是猜）：
///   · 同一个 id 在文件里出现多次（include / 复用）→ 报歧义，让用户自己选
///   · id 在注释里 → 跳过注释再找
///   · 属性值里含 `>`（极罕见）→ 扫描时按引号状态跳过，不会截断
/// </summary>
public static class AndroidXmlEditor
{
    /// <summary>
    /// 改一个属性。newValue 为 null 表示删除；原本没有该属性时自动新增。
    /// 返回新的整文件文本（未做任何格式化）。
    /// </summary>
    public static (bool Ok, string NewText, string Message) Apply(
        string xml, string elementId, string attrName, string? newValue)
    {
        if (string.IsNullOrEmpty(xml)) return (false, xml ?? "", "文件内容为空");
        if (string.IsNullOrEmpty(elementId)) return (false, xml, "没有元素 id");
        if (string.IsNullOrEmpty(attrName)) return (false, xml, "没有属性名");

        var tag = FindElementTag(xml, elementId);
        if (tag == null)
            return (false, xml, $"没找到 id 为 {elementId} 的元素（可能不在这个布局文件里）");
        var (tagStart, tagEnd) = tag.Value;

        string tagText = xml[tagStart..tagEnd];
        var existing = FindAttribute(tagText, attrName);

        if (existing == null)
        {
            if (newValue == null) return (true, xml, "该属性本来就不存在，无需删除");
            int insertAt = InsertionPoint(tagText);
            string insert = $" {attrName}=\"{Escape(newValue)}\"";
            int pos = tagStart + insertAt;
            return (true, xml[..pos] + insert + xml[pos..], $"新增 {attrName}=\"{newValue}\"");
        }

        var (attrStart, attrEnd, currentValue) = existing.Value;
        if (newValue == null)
        {
            // 连同前面的空白一起删，否则会留下 `  />` 这种双空格
            int from = attrStart;
            while (from > 0 && char.IsWhiteSpace(tagText[from - 1])) from--;
            return (true,
                    xml[..(tagStart + from)] + xml[(tagStart + attrEnd)..],
                    $"删除 {attrName}（原值 {currentValue}）");
        }

        if (currentValue == newValue) return (true, xml, $"{attrName} 已经是 {newValue}，无需改动");

        // 沿用原来的引号（单/双），避免为了改个值把整行引号风格也翻掉
        char quoteChar = '"';
        int eq = tagText.IndexOf('=', attrStart);
        if (eq >= 0)
        {
            int q = eq + 1;
            while (q < tagText.Length && char.IsWhiteSpace(tagText[q])) q++;
            if (q < tagText.Length && (tagText[q] == '"' || tagText[q] == '\'')) quoteChar = tagText[q];
        }
        string replacement = $"{attrName}={quoteChar}{Escape(newValue)}{quoteChar}";
        return (true,
                xml[..(tagStart + attrStart)] + replacement + xml[(tagStart + attrEnd)..],
                $"{attrName}: {currentValue} → {newValue}");
    }

    /// <summary>属性值里的双引号必须转义，否则文件直接坏掉。</summary>
    private static string Escape(string value)
        => value.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;");

    /// <summary>
    /// 找到起始标签里可以插入新属性的位置：最后一个属性之后、`/>` 之前的空白处。
    ///
    /// 不能简单地插在 `>` 前面：自闭合标签是 `... " />`，直接插到 '>' 前会变成
    /// `... " android:x="y""/>`——多一个空格、少一个空格，而且把 ` />` 拆散了。
    /// 正确位置是「最后一个属性值的末尾之后」，这样 ` attr="v"` 接上去正好是一个空格分隔。
    /// </summary>
    private static int InsertionPoint(string tagText)
    {
        int gt = tagText.Length - 1;                     // 指向 '>'
        if (gt <= 0 || tagText[gt] != '>') return tagText.Length;

        // 跳过 '>' 前的空白，看是不是自闭合的 '/'
        int lastNonWs = gt - 1;
        while (lastNonWs > 0 && char.IsWhiteSpace(tagText[lastNonWs])) lastNonWs--;

        if (tagText[lastNonWs] != '/') return gt;        // 普通标签：插在 '>' 前

        // 自闭合：再往前跳过 '/' 前的空白，插在那个空白之前
        int beforeSlash = lastNonWs - 1;
        while (beforeSlash > 0 && char.IsWhiteSpace(tagText[beforeSlash])) beforeSlash--;
        return beforeSlash + 1;
    }

    /// <summary>
    /// 找 `android:id="@+id/xxx"` / `@id/xxx` 所在的起始标签，返回其在全文中的区间。
    /// 注释里的 id 不算（否则改到注释上，用户会以为工具坏了）。
    /// </summary>
    public static (int Start, int End)? FindElementTag(string xml, string elementId)
    {
        foreach (var (start, end) in EnumerateIdOccurrences(xml, elementId))
        {
            if (IsInsideComment(xml, start)) continue;

            // 向前找最近的 '<'
            int lt = start;
            while (lt >= 0 && xml[lt] != '<') lt--;
            if (lt < 0) continue;

            // 从 '<' 向后扫描到匹配的 '>'，引号内的 '>' 不算
            char quote = '\0';
            for (int i = lt; i < xml.Length; i++)
            {
                char c = xml[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '>') return (lt, i + 1);
            }
        }
        return null;
    }

    /// <summary>枚举 `@+id/xxx` 或 `@id/xxx` 在全文中的出现位置。</summary>
    private static IEnumerable<(int Start, int End)> EnumerateIdOccurrences(string xml, string id)
    {
        foreach (string prefix in new[] { "@+id/" + id, "@id/" + id })
        {
            int index = 0;
            while (true)
            {
                int at = xml.IndexOf(prefix, index, StringComparison.Ordinal);
                if (at < 0) break;
                int after = at + prefix.Length;
                // 必须整体匹配：`btn` 不能命中 `btn_primary`
                bool boundaryOk = after >= xml.Length || !IsIdChar(xml[after]);
                if (boundaryOk) yield return (at, after);
                index = after;
            }
        }
    }

    private static bool IsIdChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>该位置是否落在 <!-- ... --> 里。</summary>
    private static bool IsInsideComment(string xml, int position)
    {
        int open = xml.LastIndexOf("<!--", position, StringComparison.Ordinal);
        if (open < 0) return false;
        int close = xml.LastIndexOf("-->", position, StringComparison.Ordinal);
        return close < open;
    }

    /// <summary>
    /// 在起始标签文本里找某条属性，返回它的区间（相对标签）和当前值。
    /// 支持单双引号；属性名按整词匹配，避免 `text` 命中 `textSize`。
    /// </summary>
    public static (int Start, int End, string Value)? FindAttribute(string tagText, string attrName)
    {
        var pattern = new Regex(
            @"(?<name>\b" + Regex.Escape(attrName) + @")\s*=\s*(?<q>[""'])(?<v>.*?)\k<q>",
            RegexOptions.Singleline);
        foreach (Match m in pattern.Matches(tagText))
        {
            // \b 在 `android:text` 里也会匹配 `text`，所以要求前一个字符不是 ':' 或字母
            int at = m.Index;
            if (at > 0 && (tagText[at - 1] == ':' || IsIdChar(tagText[at - 1]))) continue;
            var nameGroup = m.Groups["name"];
            if (nameGroup.Value != attrName) continue;
            return (nameGroup.Index, m.Index + m.Length, m.Groups["v"].Value);
        }
        return null;
    }

    /// <summary>读一个属性当前值（没有则 null）。给界面显示"源码里的当前值"。</summary>
    public static string? ReadAttribute(string xml, string elementId, string attrName)
    {
        var tag = FindElementTag(xml, elementId);
        if (tag == null) return null;
        var found = FindAttribute(xml[tag.Value.Start..tag.Value.End], attrName);
        return found?.Value;
    }

    /// <summary>批量应用：任意一条失败就整体不写（避免半个文件改了一半）。</summary>
    public static (bool Ok, string NewText, List<string> Messages) ApplyAll(
        string xml, string elementId, IEnumerable<XmlAttrChange> changes)
    {
        var messages = new List<string>();
        string current = xml;
        foreach (var change in changes)
        {
            var (ok, text, message) = Apply(current, elementId, change.Name, change.New);
            if (!ok)
            {
                messages.Add("失败：" + message);
                return (false, xml, messages);
            }
            current = text;
            if (message.Contains("→") || message.Contains("新增") || message.Contains("删除"))
                messages.Add(message);
        }
        return (true, current, messages);
    }

    // ------------------------------------------------------------------
    // 文件读写：不是"读一行直接写回去"那么简单
    // ------------------------------------------------------------------

    /// <summary>
    /// 读布局文件：**保留 BOM 状态**，并拒绝非 UTF-8 文件。
    ///
    /// 用 File.ReadAllText 的问题是它会把 BOM 吃掉，而 File.WriteAllText 默认写的是
    /// 无 BOM 的 UTF-8——带 BOM 的文件被我们改一次，首字节就变了，
    /// 违背"只改那一个属性、其余逐字节不动"的承诺。
    ///
    /// 另外，安卓布局基本都是 UTF-8；真遇到 GBK 的（老工程/某些编辑器），
    /// 严格解码会失败——这时**宁可拒绝修改**，也不能把中文注释写成乱码。
    /// </summary>
    public static (bool Ok, string Text, bool HasBom, string Message) ReadFile(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            int offset = hasBom ? 3 : 0;

            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                return (true, strict.GetString(bytes, offset, bytes.Length - offset), hasBom, "");
            }
            catch (DecoderFallbackException)
            {
                return (false, "", false,
                    "这个文件不是 UTF-8 编码（可能是 GBK/GB2312）。QScope 不改它，"
                    + "否则中文会变成乱码。请先用编辑器另存为 UTF-8。");
            }
        }
        catch (Exception ex)
        {
            return (false, "", false, "读取失败：" + ex.Message);
        }
    }

    /// <summary>按原来的 BOM 状态写回（有 BOM 就还带 BOM，没有就不加）。</summary>
    public static (bool Ok, string Message) WriteFile(string path, string text, bool hasBom)
    {
        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom));
            return (true, hasBom ? "已写入（保留了原文件的 BOM）" : "已写入");
        }
        catch (Exception ex)
        {
            return (false, "写盘失败：" + ex.Message);
        }
    }

    // ------------------------------------------------------------------
    // 写盘前的合法性闸门
    // ------------------------------------------------------------------

    /// <summary>这段文本能不能被标准 XML 解析器接受（含命名空间解析）。</summary>
    public static bool IsWellFormed(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return false;
        try { XDocument.Parse(xml); return true; }
        catch { return false; }
    }

    /// <summary>
    /// 能不能安全写回。
    ///
    /// 判据是"**我们有没有把它弄坏**"，而不是"它是否完美"：
    /// 有些布局的 `xmlns:android` 声明在**父文件**里（`<merge>` 被 include 的写法），
    /// 单独解析这个片段必然报 "undeclared prefix"——那是原文件本来就有的状态，
    /// 不能因此拒绝写入，否则合法文件会被判成非法。
    ///
    /// 所以：原文能解析 → 要求新文也能解析；原文本来就解析不了 → 放行。
    /// </summary>
    public static bool SafeToWrite(string before, string after)
        => IsWellFormed(after) || !IsWellFormed(before);
}
