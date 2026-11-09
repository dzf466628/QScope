// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace QScope.Sdk;

/// <summary>系统字体族目录（供「字体」下拉用，类 PS 字体选择器）。</summary>
public static class FontCatalog
{
    private static List<string>? _cache;

    /// <summary>
    /// 系统已安装字体族名（FamilySource），忽略大小写排序。
    /// Fonts.SystemFontFamilies 首次枚举有几十毫秒开销，故缓存一份。
    /// </summary>
    public static IReadOnlyList<string> SystemFamilies()
    {
        return _cache ??= Fonts.SystemFontFamilies
            .Select(f => f.Source)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 输入即时过滤：空/空白文本返回全量；否则忽略大小写的子串匹配。
    /// </summary>
    public static IReadOnlyList<string> Filter(IReadOnlyList<string> all, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return all;
        return all.Where(f => f.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Whether a ComboBox.SelectionChanged event represents an explicit new choice.
    /// Filtering the ItemsSource itself can raise SelectionChanged; that event must not
    /// apply the first visible candidate to the page while the user is still typing.
    /// </summary>
    public static bool ShouldCommitSelection(bool filtering, string? selected, string? lastApplied)
        => !filtering && !string.IsNullOrWhiteSpace(selected)
           && !string.Equals(selected.Trim(), lastApplied?.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 属性编辑器「焦点归属键」的构造规则（网页与 PyQt 两侧共用）。
///
/// 属性面板每次编辑提交后会整块重建，重建后要靠这把键把焦点/光标迁回原处。
/// 富文本片段用同一批属性名（字号/字体/颜色）编辑多个片段，只用 prop 做键会撞车：
/// 重建后焦点会跳到第一个片段去（曾真实发生）。带 segmentIndex 时键才唯一。
/// </summary>
public static class EditorKeys
{
    public static string Of(string prop, int? segmentIndex = null)
        => segmentIndex is { } i ? $"seg{i}:{prop}" : prop;
}

/// <summary>
/// 文字对齐的四档映射（网页侧对齐下拉用；PyQt 侧本来就有 alignment 下拉）。
///
/// computed text-align 的值比四档多：默认是 <c>start</c>（LTR 下即左），
/// 显式写 <c>end</c> 则是右。面板只暴露四档，所以这里做一次归一：
/// 下拉选哪一档 → 写哪条 CSS；computed 值 → 下拉回显哪一档。
/// </summary>
public static class TextAlign
{
    /// <summary>下拉项文案（索引即档位）。</summary>
    public static readonly string[] Labels = { "左", "居中", "右", "两端" };

    /// <summary>档位 → 写进页面的 CSS 值。</summary>
    public static string ToCss(int index) => index switch
    {
        1 => "center",
        2 => "right",
        3 => "justify",
        _ => "left",
    };

    /// <summary>computed text-align → 下拉档位（未知/空按「左」，与浏览器默认一致）。</summary>
    public static int IndexFromComputed(string? computed) => (computed ?? "").Trim().ToLowerInvariant() switch
    {
        "center" => 1,
        "right" or "end" => 2,
        "justify" => 3,
        _ => 0,   // left / start / 空 / 其它
    };
}

/// <summary>
/// 数值微调步进语义（网页侧 MakeNum 与 PyQt 侧 MakeNumericEditor 共用一份）。
/// </summary>
public static class NumericStep
{
    /// <summary>
    /// 是不是「可以拿去做数值」的输入。
    /// .NET Core 3.0+ 的 <see cref="double.TryParse(string?, out double)"/> 会接受
    /// "NaN"/"Infinity"/"-Infinity"：这些值能一路传到探针才被拒，还会把编辑器的
    /// original 污染成 NaN（之后按微调全在 NaN 上算）。所以这里显式排除。
    /// </summary>
    public static bool IsNumber(string? text)
        => double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
           && !double.IsNaN(v) && !double.IsInfinity(v);

    /// <summary>
    /// 当前文本走一步 delta，结果夹取到 [min,max]；结果为整数时去掉小数位。
    /// 无法解析按 0 起算（点微调时相当于回到 0 再走一步）。
    /// </summary>
    public static string Next(string? current, double delta, double min, double max)
    {
        double cur;
        if (!IsNumber(current) || !double.TryParse(current?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out cur)) cur = 0;
        double next = Math.Clamp(cur + delta, min, max);
        return next == (int)next
            ? ((int)next).ToString(CultureInfo.InvariantCulture)
            : next.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
