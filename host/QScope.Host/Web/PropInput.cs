using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace QScope.Host.Web;

/// <summary>系统字体族目录（供「字体」下拉用，类 PS 字体选择器）。</summary>
internal static class FontCatalog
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
/// 数值微调步进语义（网页侧 MakeNum 与 PyQt 侧 MakeNumericEditor 共用一份）。
/// </summary>
internal static class NumericStep
{
    /// <summary>
    /// 是不是「可以拿去做数值」的输入。
    /// .NET Core 3.0+ 的 <see cref="double.TryParse(string?, out double)"/> 会接受
    /// "NaN"/"Infinity"/"-Infinity"：这些值能一路传到探针才被拒，还会把编辑器的
    /// original 污染成 NaN（之后按微调全在 NaN 上算）。所以这里显式排除。
    /// </summary>
    public static bool IsNumber(string? text)
        => double.TryParse(text?.Trim(), out var v) && !double.IsNaN(v) && !double.IsInfinity(v);

    /// <summary>
    /// 当前文本走一步 delta，结果夹取到 [min,max]；结果为整数时去掉小数位。
    /// 无法解析按 0 起算（点微调时相当于回到 0 再走一步）。
    /// </summary>
    public static string Next(string? current, double delta, double min, double max)
    {
        double cur;
        if (!IsNumber(current) || !double.TryParse(current?.Trim(), out cur)) cur = 0;
        double next = Math.Clamp(cur + delta, min, max);
        return next == (int)next
            ? ((int)next).ToString(CultureInfo.InvariantCulture)
            : next.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
