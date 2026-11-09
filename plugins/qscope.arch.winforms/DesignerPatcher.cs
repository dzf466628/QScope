// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace QScope.Arch.Winforms;

/// <summary>
/// Designer.cs 文本补丁：把面板上的属性改动映射成 Designer 源码里的赋值行替换。
/// 形态：<c>this.btnClick.Text = "点我";</c> / <c>this.panelCard.BackColor = System.Drawing.Color.White;</c>
///
/// 安全边界（与 XamlPatcher 同口径）：赋值行**唯一命中**才替换——零命中（属性未在
/// Designer 声明，例如运行时创建的控件）或多命中一律跳过；不追加新赋值行（插错
/// InitializeComponent 的位置会破坏构造顺序）。
/// </summary>
public static class DesignerPatcher
{
    public sealed class Op
    {
        public string File = "";
        public int Line;              // 1-based（宿主差异预览用）
        public int Offset;            // 全文偏移（落盘用）
        public int Length;
        public string Replacement = "";
        public string OldSnippet = "";
        public string NewSnippet = "";
        public string Note = "";
        public List<(int Offset, int Length, string Replacement)> Edits = new();
    }

    private static readonly Dictionary<string, string> PropNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["text"] = "Text",
            ["backcolor"] = "BackColor",
            ["forecolor"] = "ForeColor",
            ["enabled"] = "Enabled",
            ["visible"] = "Visible",
        };

    /// <summary>把一批属性改动合成一个 Designer 补丁。返回 null 表示整体不可写（why 说明原因）。</summary>
    public static Op? BuildMerged(string file, string objectName,
        Dictionary<string, string> changes, out string why, out List<string> ignored)
    {
        why = "";
        ignored = new List<string>();
        if (string.IsNullOrWhiteSpace(objectName))
        {
            why = "未命名控件不支持回写";
            return null;
        }
        if (changes.Count == 0)
        {
            why = "没有可回写的改动";
            return null;
        }

        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception ex) { why = "Designer.cs 读取失败：" + ex.Message; return null; }

        // 每个属性独立定位赋值行；命中数 != 1 的跳过
        var edits = new List<(int Offset, int Length, string Replacement, string OldVal, string Prop, int Line)>();
        foreach (var (prop, value) in changes)
        {
            if (!PropNames.TryGetValue(prop, out var designerProp))
            {
                ignored.Add($"{objectName}.{prop}：不支持的属性（支持 Text/BackColor/ForeColor/Enabled/Visible）");
                continue;
            }
            var rx = new Regex(
                @"(?<prefix>\b(?:this\.)?" + Regex.Escape(objectName) + @"\." + designerProp + @"\s*=\s*)(?<value>[^;\r\n]+);",
                RegexOptions.IgnoreCase);
            var hits = rx.Matches(text).ToList();
            if (hits.Count == 0)
            {
                ignored.Add($"{objectName}.{designerProp}：Designer 里没有这个属性的赋值行（运行时创建的控件不支持回写）");
                continue;
            }
            if (hits.Count > 1)
            {
                ignored.Add($"{objectName}.{designerProp}：Designer 里有 {hits.Count} 处赋值，歧义跳过");
                continue;
            }
            var m = hits[0];
            string oldVal = m.Groups["value"].Value.Trim();
            string newVal = CSharpValue(designerProp, value);
            if (string.Equals(oldVal, newVal, StringComparison.Ordinal))
                continue;   // 值没变，不生成编辑
            edits.Add((m.Groups["value"].Index, m.Groups["value"].Length, newVal, oldVal, designerProp, LineOf(text, m.Groups["value"].Index)));
        }

        if (edits.Count == 0)
        {
            why = ignored.Count > 0 ? "" : "没有实际值变化";
            if (why.Length == 0 && ignored.Count > 0) why = "（全部被跳过）";
            if (ignored.Count == 0 && edits.Count == 0) why = "没有实际值变化";
            return null;
        }

        var op = new Op
        {
            File = file,
            OldSnippet = string.Join("\n", edits.Select(e => $"{objectName}.{e.Prop} = {e.OldVal};")),
            NewSnippet = string.Join("\n", edits.Select(e => $"{objectName}.{e.Prop} = {e.Replacement};")),
            Note = "Designer 回写",
        };
        // 同一文件的多个赋值点：按偏移从后往前应用，避免偏移漂移
        foreach (var e in edits.OrderByDescending(e => e.Offset))
        {
            op.Edits.Add((e.Offset, e.Length, e.Replacement));
        }
        // 行号取第一处（预览展示）
        op.Line = edits[0].Line;
        op.Offset = edits[0].Offset;
        op.Length = edits[0].Length;
        op.Replacement = edits[0].Replacement;
        return op;
    }

    /// <summary>探针值 → Designer 的 C# 字面量。</summary>
    public static string CSharpValue(string designerProp, string value)
        => designerProp switch
        {
            // 换行/制表符必须转义：多行 Text 直接塞进字符串字面量会变成跨行代码，
            // 编译不过（且写入前没有 C# 语法闸门，属于会把工程写坏的一类）。
            "Text" => "\"" + EscapeString(value) + "\"",
            "BackColor" or "ForeColor" => ColorLiteral(value),
            "Enabled" or "Visible" => value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false",
            _ => value,
        };

    private static string EscapeString(string value)
        => value.Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t")
                .Replace("\0", "\\0");

    /// <summary>#RRGGBB → System.Drawing.Color.FromArgb(r, g, b)；命名色保留 Designer 风格。</summary>
    public static string ColorLiteral(string value)
    {
        var v = value.Trim();
        if (v.StartsWith("#") && v.Length == 7)
        {
            try
            {
                int r = Convert.ToInt32(v.Substring(1, 2), 16);
                int g = Convert.ToInt32(v.Substring(3, 2), 16);
                int b = Convert.ToInt32(v.Substring(5, 2), 16);
                return $"System.Drawing.Color.FromArgb({r}, {g}, {b})";
            }
            catch { }
        }
        // 只放行纯字母的已知命名色；其它值一律走 FromName("...")，
        // 避免把任意字符串当代码拼进 Designer（例如 `Red; throw ...`）。
        if (v.Length > 0 && v.All(char.IsLetter))
            return "System.Drawing.Color." + v;
        return "System.Drawing.Color.FromName(\"" + EscapeString(v) + "\")";
    }

    /// <summary>
    /// 把同一文件的全部编辑一次性应用。
    ///
    /// 调用方必须先把**同一文件**的所有 Op 合并进来：每个 Op 的 Offset 都是相对原始
    /// 文本算的，逐个 Op 读盘-写盘会让后面的偏移被前面的写入顶偏（曾把
    /// <c>this.btnB.Text</c> 改成 <c>this.btnB."B"</c>）。这里按偏移倒序应用，
    /// 后面的替换不会影响前面的坐标。
    /// </summary>
    public static string ApplyEdits(string text,
        IEnumerable<(int Offset, int Length, string Replacement)> edits)
    {
        var seen = new HashSet<(int, int)>();
        foreach (var e in edits.OrderByDescending(x => x.Offset))
        {
            if (e.Offset < 0 || e.Length < 0 || e.Offset + e.Length > text.Length)
                throw new ArgumentOutOfRangeException(nameof(edits), "编辑偏移越界");
            if (!seen.Add((e.Offset, e.Length))) continue;   // 同区间重复编辑只留一条
            text = text.Remove(e.Offset, e.Length).Insert(e.Offset, e.Replacement);
        }
        return text;
    }

    private static int LineOf(string text, int offset)
    {
        int line = 1;
        for (int i = 0; i < offset && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

}
