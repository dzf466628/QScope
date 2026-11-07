// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Globalization;
using System.Windows.Media;

namespace QScope.Host.Services;

/// <summary>
/// 颜色文本与 Color 的单一转换入口。
///
/// 这个仓库里原来的颜色解析散在属性面板、工程卡片、架构对话框、取色器等多处，
/// 各自处理 #RGB / #RRGGBB / 非法值的回退，容易改一处漏一处。新增代码统一用这里；
/// 老代码在下次改动时顺手替换即可（行为保持：输出一律大写 #RRGGBB，Alpha 不参与）。
/// </summary>
public static class ColorUtil
{
    /// <summary>解析 #RGB / #RRGGBB / #AARRGGBB（也接受不带 # 的写法）。失败返回 false。</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        if (s.Length == 4)   // #RGB → #RRGGBB
        {
            s = $"#{s[1]}{s[1]}{s[2]}{s[2]}{s[3]}{s[3]}";
        }
        if (s.Length != 7 && s.Length != 9) return false;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(s);
            return true;
        }
        catch (FormatException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    /// <summary>统一输出大写 #RRGGBB（忽略 Alpha，与探针/网页侧的 6 位约定一致）。</summary>
    public static string ToHex(Color color)
        => string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);

    /// <summary>归一化：解析成功返回大写 #RRGGBB，否则返回 fallback（同样归一化）。</summary>
    public static string Normalize(string? text, string fallback = "#FFFFFF")
    {
        if (TryParse(text, out var c)) return ToHex(c);
        return TryParse(fallback, out var f) ? ToHex(f) : "#FFFFFF";
    }
}
