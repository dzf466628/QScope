// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.RegularExpressions;

namespace QScope.Arch.Wpf;

/// <summary>
/// XAML 文本补丁器（M3 v1）：只改直接写在 XAML 里的命名元素。
///
/// 为什么不用 XDocument 重写：会丢掉注释、空白与属性顺序，用户看到的 diff 会变成整文件重排。
/// 这里按起始标签做文本级替换，保留原排版；定位锚点优先 x:Name（用户明确命名过的元素）。
/// </summary>
public static class XamlPatcher
{
    public sealed class Op
    {
        public string File { get; init; } = "";
        public string Element { get; init; } = "";
        public string Attribute { get; init; } = "";
        public string OldValue { get; init; } = "";
        public string NewValue { get; init; } = "";
        public int Offset { get; init; }
        public int Length { get; init; }
        public string OldSnippet { get; init; } = "";
        public string NewSnippet { get; init; } = "";
        public int Line { get; init; }
        /// <summary>结构性补丁（例如给 TextBlock 包 Border）用它替换整段，而不是只替换属性值。</summary>
        public string? Replacement { get; init; }
    }

    /// <summary>属性名 → XAML 属性名；控制不了的属性返回 null（调用方记为 skipped）。</summary>
    public static string? AttributeFor(string cls, string prop) => prop switch
    {
        "text" => cls switch
        {
            "Window" => "Title",
            "TextBlock" => "Text",
            "TextBox" => "Text",
            "PasswordBox" => "Password",
            "Button" or "CheckBox" or "RadioButton" or "Label" or "ContentControl" => "Content",
            _ => null,
        },
        "windowTitle" => "Title",
        "toolTip" => "ToolTip",
        "opacity" => "Opacity",
        "visible" => "Visibility",
        "enabled" => "IsEnabled",
        "fontSize" => "FontSize",
        "fontFamily" => "FontFamily",
        "bold" => "FontWeight",
        "italic" => "FontStyle",
        // 只有 TextBlock 有 TextDecorations；Button 等控件运行时是包了 TextBlock，
        // 直接给 Button 写 TextDecorations 会生成非法 XAML，所以这里明确拒绝。
        "underline" => cls == "TextBlock" ? "TextDecorations" : null,
        "strikeout" => cls == "TextBlock" ? "TextDecorations" : null,
        "value" => "Value",
        "width" => "Width",
        "height" => "Height",
        "minWidth" => "MinWidth",
        "minHeight" => "MinHeight",
        "maxWidth" => "MaxWidth",
        "maxHeight" => "MaxHeight",
        // 本轮补齐的热改属性，同样要能写回 XAML
        "fg" => "Foreground",
        "bg" => "Background",
        "checked" => "IsChecked",
        "windowOpacity" => "Opacity",
        "x" => "Left",
        "y" => "Top",
        "w" => "Width",
        "h" => "Height",
        "radius" => cls == "Border" ? "CornerRadius" : null,   // Button 圆角走 Template，不是属性
        "padding" => "Padding",
        "borderBrush" => "BorderBrush",
        "borderThickness" => "BorderThickness",
        _ => null,
    };

    public static string FormatValue(string prop, string value) => prop switch
    {
        "visible" => value is "1" or "true" ? "Visible" : "Collapsed",
        "enabled" => value is "1" or "true" ? "True" : "False",
        "bold" => value is "1" or "true" ? "Bold" : "Normal",
        "italic" => value is "1" or "true" ? "Italic" : "Normal",
        "underline" => value is "1" or "true" ? "Underline" : "None",
        "strikeout" => value is "1" or "true" ? "Strikethrough" : "None",
        "checked" => value is "1" or "true" ? "True" : "False",
        _ => value,
    };

    /// <summary>
    /// 把一个控件的所有属性改动合并成“一个最终标签”，整段替换。
    /// 不再为每个属性单独生成偏移补丁——多属性同时插入时偏移会互相覆盖，导致 XAML 被拼坏。
    /// </summary>
    public static Op? BuildMerged(string file, string elementName, string cls,
        IReadOnlyDictionary<string, string> changes, out string skip, out List<string> ignored)
    {
        skip = "";
        ignored = new List<string>();
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception ex) { skip = $"{elementName}：读不到 {Path.GetFileName(file)}（{ex.Message}）"; return null; }

        // 生成的结构补丁必须沿用文件本身的换行（Windows 工程多为 CRLF，混 LF 会污染 diff）
        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        // 同名 x:Name 在 XAML 里合法（不同 namescope：页面与 ControlTemplate/DataTemplate
        // 各有一份）。只按「第一个匹配」改，实测会改到模板里的那个，页面元素纹丝不动。
        // 与 DesignerPatcher 同口径：唯一命中才写，多命中明确跳过。
        var names = FindNameMatches(text, elementName);
        if (names.Count == 0) { skip = $"{elementName}：XAML 里找不到 x:Name（可能在模板/子控件里）"; return null; }
        if (names.Count > 1)
        {
            skip = $"{elementName}：XAML 里有 {names.Count} 处同名 x:Name（可能在 ControlTemplate / DataTemplate 里），"
                 + "无法确定改哪一个；请先给目标元素换一个唯一名字";
            return null;
        }
        int nameIndex = names[0];

        int tagStart = text.LastIndexOf('<', nameIndex);
        int tagEnd = FindTagEnd(text, nameIndex);
        if (tagStart < 0 || tagEnd < 0) { skip = $"{elementName}：标签范围解析失败"; return null; }

        string original = text[tagStart..(tagEnd + 1)];
        string tag = original;
        bool roundButton = cls == "Button" && changes.ContainsKey("radius");

        // 下划线与删除线共用 TextDecorations：必须合并成最终值，不能一个覆盖另一个
        bool wantsUnderline = false, wantsStrike = false;
        if (cls == "TextBlock" && (changes.ContainsKey("underline") || changes.ContainsKey("strikeout")))
        {
            var existingDeco = Regex.Match(tag, @"\bTextDecorations\s*=\s*""([^""]*)""");
            string curDeco = existingDeco.Success ? existingDeco.Groups[1].Value : "";
            wantsUnderline = curDeco.Contains("Underline", StringComparison.OrdinalIgnoreCase);
            wantsStrike = curDeco.Contains("Strikethrough", StringComparison.OrdinalIgnoreCase);
            if (changes.TryGetValue("underline", out var uv2)) wantsUnderline = uv2 is "1" or "true";
            if (changes.TryGetValue("strikeout", out var sv3)) wantsStrike = sv3 is "1" or "true";
        }

        foreach (var kv in changes)
        {
            if (kv.Key is "underline" or "strikeout" && cls == "TextBlock") continue;  // 下面统一写
            if (roundButton && kv.Key == "radius") continue;   // 下面整段生成 Template
            if (kv.Key is "shadow" or "shadowColor" or "shadowBlur" or "shadowDepth") continue;  // Effect 属性元素
            string? attr = AttributeFor(cls, kv.Key);
            if (attr == null)
            {
                ignored.Add(kv.Key is "hoverFg" or "hoverBg"
                    ? $"{elementName}.{kv.Key}：悬浮态是运行时效果，源码回写需 Style.Triggers（暂不支持）"
                    : $"{elementName}.{kv.Key}：XAML 不支持的属性");
                continue;
            }
            string v = XmlEscape(FormatValue(kv.Key, kv.Value));
            var hit = Regex.Match(tag, @"\b" + Regex.Escape(attr) + @"\s*=\s*""[^""]*""");
            if (hit.Success)
                tag = tag.Remove(hit.Index, hit.Length).Insert(hit.Index, attr + "=\"" + v + "\"");
            else
            {
                int at = tag.EndsWith("/>", StringComparison.Ordinal) ? tag.Length - 2 : tag.Length - 1;
                tag = tag.Insert(at, " " + attr + "=\"" + v + "\"");
            }
        }

        if (cls == "TextBlock" && (changes.ContainsKey("underline") || changes.ContainsKey("strikeout")))
        {
            string deco = wantsUnderline && wantsStrike ? "Underline, Strikethrough"
                : wantsUnderline ? "Underline"
                : wantsStrike ? "Strikethrough"
                : "None";
            var hit = Regex.Match(tag, @"\bTextDecorations\s*=\s*""[^""]*""");
            if (hit.Success)
                tag = tag.Remove(hit.Index, hit.Length).Insert(hit.Index, $"TextDecorations=\"{deco}\"");
            else
            {
                int at = tag.EndsWith("/>", StringComparison.Ordinal) ? tag.Length - 2 : tag.Length - 1;
                tag = tag.Insert(at, $" TextDecorations=\"{deco}\"");
            }
        }

        int line = 1 + text.AsSpan(0, tagStart).Count('\n');

        bool shadowOn =
            (changes.TryGetValue("shadow", out var sv) && sv is "1" or "true")
            || changes.ContainsKey("shadowColor")
            || changes.ContainsKey("shadowBlur")
            || changes.ContainsKey("shadowDepth");
        if (changes.ContainsKey("shadow") && !shadowOn)
            ignored.Add($"{elementName}.shadow：关闭阴影暂不回写（需要删除已有 Effect）");

        bool wrap = changes.ContainsKey("bg") && cls == "TextBlock";

        // 属性元素必须用 XAML 里的真实标签名（自定义控件是 local:Xxx，不能写 <Xxx.Effect>）
        string tagName = original.TrimStart('<');
        int nameEnd = tagName.IndexOfAny(new[] { ' ', '/', '>', '\n', '\r', '\t' });
        if (nameEnd >= 0) tagName = tagName[..nameEnd];
        if ((roundButton || shadowOn || wrap) && tagName != cls)
        {
            skip = $"{elementName}：自定义控件（{tagName}）的圆角/阴影/背景需要手工改 XAML";
            return null;
        }

        if (roundButton || shadowOn)
        {
            if (!original.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                skip = $"{elementName}：圆角/阴影只支持自闭合标签（有子元素的需要手工加模板/Effect）";
                return null;
            }
            int lineStart0 = text.LastIndexOf('\n', Math.Max(0, tagStart - 1)) + 1;
            string ind = text[lineStart0..tagStart];
            string i1 = ind + "    ", i2 = ind + "        ", i3 = ind + "            ", i4 = ind + "                ";

            string openTag = tag.TrimEnd();
            if (openTag.EndsWith("/>", StringComparison.Ordinal))
                openTag = openTag[..^2].TrimEnd() + ">";   // 自闭合改成成对标签

            // TextBlock 背景 + 阴影同时改：Border 包住 TextBlock，Effect 挂在 TextBlock 上
            if (wrap)
            {
                string bg = XmlEscape(FormatValue("bg", changes["bg"]));
                string color0 = XmlEscape(changes.TryGetValue("shadowColor", out var c0) ? c0 : "#80000000");
                string blur0 = XmlEscape(changes.TryGetValue("shadowBlur", out var b0) ? b0 : "10");
                string depth0 = XmlEscape(changes.TryGetValue("shadowDepth", out var d0) ? d0 : "4");
                var wb = new System.Text.StringBuilder();
                wb.Append(ind).Append($"<Border Background=\"{bg}\">\n")
                  .Append(i1).Append(openTag).Append('\n')
                  .Append($"{i2}<TextBlock.Effect>\n")
                  .Append($"{i3}<DropShadowEffect Color=\"{color0}\" BlurRadius=\"{blur0}\" ShadowDepth=\"{depth0}\" Direction=\"270\"/>\n")
                  .Append($"{i2}</TextBlock.Effect>\n")
                  .Append(i1).Append("</TextBlock>\n")
                  .Append(ind).Append("</Border>");
                return new Op
                {
                    File = file,
                    Element = elementName,
                    Attribute = "Background+Effect",
                    OldValue = "",
                    NewValue = "",
                    Offset = tagStart,
                    Length = original.Length,
                    OldSnippet = original,
                    NewSnippet = $"<Border Background=\"{bg}\"> + <TextBlock.Effect>（{elementName}）",
                    Replacement = WithNewline(wb.ToString(), nl),
                    Line = line,
                };
            }

            var body = new System.Text.StringBuilder();
            body.Append(ind).Append(openTag).Append('\n');

            if (roundButton)
            {
                string r = XmlEscape(FormatValue("radius", changes["radius"]));
                body.Append($"{i1}<Button.Template>\n")
                    .Append($"{i2}<ControlTemplate TargetType=\"Button\">\n")
                    .Append($"{i3}<Border x:Name=\"bd\" Background=\"{{TemplateBinding Background}}\" BorderBrush=\"{{TemplateBinding BorderBrush}}\" BorderThickness=\"{{TemplateBinding BorderThickness}}\" Padding=\"{{TemplateBinding Padding}}\" CornerRadius=\"{r}\" SnapsToDevicePixels=\"True\">\n")
                    .Append($"{i4}<ContentPresenter HorizontalAlignment=\"{{TemplateBinding HorizontalContentAlignment}}\" VerticalAlignment=\"{{TemplateBinding VerticalContentAlignment}}\" RecognizesAccessKey=\"True\"/>\n")
                    .Append($"{i3}</Border>\n")
                    .Append($"{i3}<ControlTemplate.Triggers>\n")
                    .Append($"{i4}<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.92\"/></Trigger>\n")
                    .Append($"{i4}<Trigger Property=\"IsPressed\" Value=\"True\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.82\"/></Trigger>\n")
                    .Append($"{i4}<Trigger Property=\"IsEnabled\" Value=\"False\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.5\"/></Trigger>\n")
                    .Append($"{i3}</ControlTemplate.Triggers>\n")
                    .Append($"{i2}</ControlTemplate>\n")
                    .Append($"{i1}</Button.Template>\n");
            }

            if (shadowOn)
            {
                string color = XmlEscape(changes.TryGetValue("shadowColor", out var sc) ? sc : "#80000000");
                string blur = XmlEscape(changes.TryGetValue("shadowBlur", out var sb) ? sb : "10");
                string depth = XmlEscape(changes.TryGetValue("shadowDepth", out var sd) ? sd : "4");
                body.Append($"{i1}<{cls}.Effect>\n")
                    .Append($"{i2}<DropShadowEffect Color=\"{color}\" BlurRadius=\"{blur}\" ShadowDepth=\"{depth}\" Direction=\"270\"/>\n")
                    .Append($"{i1}</{cls}.Effect>\n");
            }

            body.Append(ind).Append("</").Append(cls).Append('>');
            return new Op
            {
                File = file,
                Element = elementName,
                Attribute = roundButton ? "Template" : "Effect",
                OldValue = "",
                NewValue = "",
                Offset = tagStart,
                Length = original.Length,
                OldSnippet = original,
                NewSnippet = roundButton && shadowOn
                    ? $"<{cls}.Template> 圆角 + <{cls}.Effect> 阴影（{elementName}）"
                    : roundButton
                        ? $"<{cls}.Template> 圆角（{elementName}）"
                        : $"<{cls}.Effect> 阴影（{elementName}）",
                Replacement = WithNewline(body.ToString(), nl),
                Line = line,
            };
        }

        if (wrap)
        {
            if (!original.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                skip = $"{elementName}：TextBlock 背景只支持自闭合标签（带子元素的需要手工包 Border）";
                return null;
            }
            string bg = XmlEscape(FormatValue("bg", changes["bg"]));

            // 已经包在 Border 里（例如上次保存过）：更新父 Border 的背景，不要重复包裹
            if (TryFindParentBorder(text, tagStart, tagEnd, out int bs, out int be, out int ce))
            {
                string borderTag = text[bs..(be + 1)];
                string newBorderTag = UpsertAttribute(borderTag, "Background", bg);
                string innerTag = original;
                foreach (var kv in changes)
                {
                    if (kv.Key == "bg") continue;
                    string? attr = AttributeFor(cls, kv.Key);
                    if (attr == null) { ignored.Add($"{elementName}.{kv.Key}：XAML 不支持的属性"); continue; }
                    innerTag = UpsertAttribute(innerTag, attr, XmlEscape(FormatValue(kv.Key, kv.Value)));
                }
                int bLineStart = text.LastIndexOf('\n', Math.Max(0, bs - 1)) + 1;
                string bIndent = text[bLineStart..bs];
                int iLineStart = text.LastIndexOf('\n', Math.Max(0, tagStart - 1)) + 1;
                string iIndent = text[iLineStart..tagStart];
                string block = newBorderTag + nl + iIndent + innerTag + nl + bIndent + "</Border>";
                return new Op
                {
                    File = file,
                    Element = elementName,
                    Attribute = "Background",
                    OldValue = "",
                    NewValue = bg,
                    Offset = bs,
                    Length = ce - bs,
                    OldSnippet = text[bs..ce],
                    NewSnippet = $"更新父 Border 背景（{elementName}）",
                    Replacement = block,
                    Line = 1 + text.AsSpan(0, bs).Count('\n'),
                };
            }

            int lineStart = text.LastIndexOf('\n', Math.Max(0, tagStart - 1)) + 1;
            string indent = text[lineStart..tagStart];
            string inner = indent + "    ";
            return new Op
            {
                File = file,
                Element = elementName,
                Attribute = "Background",
                OldValue = "",
                NewValue = bg,
                Offset = tagStart,
                Length = original.Length,
                OldSnippet = original,
                NewSnippet = $"<Border Background=\"{bg}\"> … </Border>（包裹 {elementName}）",
                Replacement = WithNewline($"<Border Background=\"{bg}\">\n{inner}{tag}\n{indent}</Border>", nl),
                Line = line,
            };
        }

        return new Op
        {
            File = file,
            Element = elementName,
            Attribute = string.Join(",", changes.Keys),
            OldValue = "",
            NewValue = "",
            Offset = tagStart,
            Length = original.Length,
            OldSnippet = original,
            NewSnippet = tag,
            Replacement = WithNewline(tag, nl),
            Line = line,
        };
    }

    private static List<int> FindNameMatches(string text, string name)
    {
        var hits = new List<int>();
        foreach (Match m in Regex.Matches(text, @"(?:x:Name|Name)\s*=\s*""(?<n>[^""]+)"""))
            if (string.Equals(m.Groups["n"].Value, name, StringComparison.Ordinal)) hits.Add(m.Index);
        return hits;
    }

    /// <summary>从 name 位置向后找标签结束的 '>'（跳过引号内的 '>'）。</summary>
    private static int FindTagEnd(string text, int from)
    {
        bool inQuote = false;
        for (int i = from; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') inQuote = !inQuote;
            else if (c == '>' && !inQuote) return i;
        }
        return -1;
    }

    private static string UpsertAttribute(string tag, string attr, string value)
    {
        var hit = Regex.Match(tag, @"\b" + Regex.Escape(attr) + @"\s*=\s*""[^""]*""");
        if (hit.Success)
            return tag.Remove(hit.Index, hit.Length).Insert(hit.Index, attr + "=\"" + value + "\"");
        int at = tag.EndsWith("/>", StringComparison.Ordinal) ? tag.Length - 2 : tag.Length - 1;
        return tag.Insert(at, " " + attr + "=\"" + value + "\"");
    }

    /// <summary>TextBlock 是否正好是某个 Border 的唯一子元素（用于避免重复包裹）。</summary>
    private static bool TryFindParentBorder(string text, int tagStart, int tagEnd, out int borderStart, out int borderEnd, out int borderCloseEnd)
    {
        borderStart = borderEnd = borderCloseEnd = -1;
        int i = tagStart - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i])) i--;
        if (i < 0 || text[i] != '>') return false;
        int gt = i;
        int lt = text.LastIndexOf('<', gt);
        if (lt < 0) return false;
        string ptag = text[lt..(gt + 1)];
        if (!ptag.TrimStart().StartsWith("<Border", StringComparison.Ordinal)) return false;
        if (text[(gt + 1)..tagStart].Trim().Length != 0) return false;   // Border 里还有别的子元素

        int close = text.IndexOf("</Border>", tagEnd, StringComparison.Ordinal);
        if (close < 0) return false;
        borderStart = lt;
        borderEnd = gt;
        borderCloseEnd = close + "</Border>".Length;
        return true;
    }

    private static string WithNewline(string s, string nl)
        => s.Replace("\r\n", "\n").Replace("\n", nl);

    /// <summary>
    /// XML 属性值转义。换行/制表符必须写成字符引用（&#10; / &#9;）：
    /// XML 规范会把属性值里的裸换行**规范化成空格**，多行 Text 一旦这样写回，
    /// 换行就永久丢了（实测 "第一行\n第二行" 读回来是 "第一行 第二行"）。
    /// 字符引用不受这条规范化影响。
    /// </summary>
    private static string XmlEscape(string s)
        => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;")
            .Replace("\r\n", "&#10;").Replace("\r", "&#13;").Replace("\n", "&#10;").Replace("\t", "&#9;");
}
