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

        int nameIndex = FindNameIndex(text, elementName);
        if (nameIndex < 0) { skip = $"{elementName}：XAML 里找不到 x:Name（可能在模板/子控件里）"; return null; }

        int tagStart = text.LastIndexOf('<', nameIndex);
        int tagEnd = FindTagEnd(text, nameIndex);
        if (tagStart < 0 || tagEnd < 0) { skip = $"{elementName}：标签范围解析失败"; return null; }

        string original = text[tagStart..(tagEnd + 1)];
        string tag = original;
        bool roundButton = cls == "Button" && changes.ContainsKey("radius");
        foreach (var kv in changes)
        {
            if (roundButton && kv.Key == "radius") continue;   // 下面整段生成 Template
            string? attr = AttributeFor(cls, kv.Key);
            if (attr == null) { ignored.Add($"{elementName}.{kv.Key}：XAML 不支持的属性"); continue; }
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

        int line = 1 + text.AsSpan(0, tagStart).Count('\n');

        if (roundButton)
        {
            if (!original.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                skip = $"{elementName}：Button 圆角只支持自闭合标签（有子元素的需要手工加 Template）";
                return null;
            }
            int lineStart0 = text.LastIndexOf('\n', Math.Max(0, tagStart - 1)) + 1;
            string ind = text[lineStart0..tagStart];
            string r = XmlEscape(FormatValue("radius", changes["radius"]));
            string i1 = ind + "    ", i2 = ind + "        ", i3 = ind + "            ", i4 = ind + "                ";
            // 原标签是自闭合，改成成对标签才能放 Button.Template
            string openTag = tag.TrimEnd();
            if (openTag.EndsWith("/>", StringComparison.Ordinal))
                openTag = openTag[..^2].TrimEnd() + ">";
            string body =
                $"{ind}{openTag}\n" +
                $"{i1}<Button.Template>\n" +
                $"{i2}<ControlTemplate TargetType=\"Button\">\n" +
                $"{i3}<Border x:Name=\"bd\" Background=\"{{TemplateBinding Background}}\" BorderBrush=\"{{TemplateBinding BorderBrush}}\" BorderThickness=\"{{TemplateBinding BorderThickness}}\" Padding=\"{{TemplateBinding Padding}}\" CornerRadius=\"{r}\" SnapsToDevicePixels=\"True\">\n" +
                $"{i4}<ContentPresenter HorizontalAlignment=\"{{TemplateBinding HorizontalContentAlignment}}\" VerticalAlignment=\"{{TemplateBinding VerticalContentAlignment}}\" RecognizesAccessKey=\"True\"/>\n" +
                $"{i3}</Border>\n" +
                $"{i3}<ControlTemplate.Triggers>\n" +
                $"{i4}<Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.92\"/></Trigger>\n" +
                $"{i4}<Trigger Property=\"IsPressed\" Value=\"True\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.82\"/></Trigger>\n" +
                $"{i4}<Trigger Property=\"IsEnabled\" Value=\"False\"><Setter TargetName=\"bd\" Property=\"Opacity\" Value=\"0.5\"/></Trigger>\n" +
                $"{i3}</ControlTemplate.Triggers>\n" +
                $"{i2}</ControlTemplate>\n" +
                $"{i1}</Button.Template>\n" +
                $"{ind}</Button>";
            return new Op
            {
                File = file,
                Element = elementName,
                Attribute = "Template",
                OldValue = "",
                NewValue = r,
                Offset = tagStart,
                Length = original.Length,
                OldSnippet = original,
                NewSnippet = $"<Button.Template> 圆角={r}（{elementName}）",
                Replacement = body,
                Line = line,
            };
        }

        bool wrap = changes.ContainsKey("bg") && cls == "TextBlock";
        if (wrap)
        {
            if (!original.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                skip = $"{elementName}：TextBlock 背景只支持自闭合标签（带子元素的需要手工包 Border）";
                return null;
            }
            int lineStart = text.LastIndexOf('\n', Math.Max(0, tagStart - 1)) + 1;
            string indent = text[lineStart..tagStart];
            string inner = indent + "    ";
            string bg = XmlEscape(FormatValue("bg", changes["bg"]));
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
                Replacement = $"<Border Background=\"{bg}\">\n{inner}{tag}\n{indent}</Border>",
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
            Replacement = tag,
            Line = line,
        };
    }

    private static int FindNameIndex(string text, string name)
    {
        foreach (Match m in Regex.Matches(text, @"(?:x:Name|Name)\s*=\s*""(?<n>[^""]+)"""))
        {
            if (string.Equals(m.Groups["n"].Value, name, StringComparison.Ordinal)) return m.Index;
        }
        return -1;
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

    private static string XmlEscape(string s)
        => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
