// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Media;

namespace QScope.Sdk;

/// <summary>
/// QScope 设计令牌（Design Tokens）——所有界面数值的**唯一出处**。
///
/// 规则：
/// · 间距只用 4 的倍数（4/8/12/16/24/32），禁止 6、10、14 这类奇数刻度；
/// · 圆角四档：S=6（小控件）M=10（卡片/弹窗）L=16（大容器）Xl=22（图标裁切）；
/// · 字号五档：Caption 11 / Body 12.5 / Subtitle 14 / Title 17 / Display 22，
///   界面上不允许出现刻度之外的字号；
/// · 颜色一律走 <see cref="Res(string, string)"/> 取主题资源，兜底色也写在这里，
///   保证任何窗口在拿不到 App.xaml 资源时（设计器/单元测试）仍是同一套色。
///
/// 文档：docs/design-system.md（含用法示例与「什么时候允许破例」）。
/// </summary>
public static class Design
{
    // ---- 间距（4pt 网格） ----
    public const double SpaceXs = 4;    // 图标与文字、标签内边距
    public const double SpaceS = 8;     // 相关元素之间
    public const double SpaceM = 12;    // 分组内条目间距
    public const double SpaceL = 16;    // 分组之间、内容与边缘
    public const double SpaceXl = 24;   // 大分区之间
    public const double SpaceXxl = 32;  // 页面级留白

    // ---- 圆角 ----
    public const double RadiusS = 6;    // 按钮、标签、小徽标
    public const double RadiusM = 10;   // 卡片、弹窗外框
    public const double RadiusL = 16;   // 大容器（如欢迎窗列表容器）
    public const double RadiusXl = 22;  // 图标/头像裁切

    // ---- 字号 ----
    public const double FontCaption = 11;    // 辅助说明、徽标
    public const double FontBody = 12.5;     // 正文、列表项
    public const double FontSubtitle = 14;   // 小节标题、弹窗标题
    public const double FontTitle = 17;      // 窗口标题、页面标题
    public const double FontDisplay = 22;    // 品牌名、大数字

    // ---- 行高（与字号配套，纯倍数） ----
    public const double LineCaption = 15;
    public const double LineBody = 18;
    public const double LineSubtitle = 20;
    public const double LineTitle = 24;
    public const double LineDisplay = 28;

    // ---- 状态色兜底（取不到主题资源时用；正式色以 App.xaml 为准） ----
    public const string FallbackText = "#FFFFFF";
    public const string FallbackTextDim = "#C9C9D4";
    public const string FallbackBg = "#1B1B1F";
    public const string FallbackPanel = "#26262C";
    public const string FallbackBorder = "#45454F";
    public const string FallbackAccent = "#EE335E";
    public const string FallbackOk = "#4ADE80";
    public const string FallbackWarn = "#F5B94A";
    public const string FallbackDanger = "#F87171";

    /// <summary>取主题资源；拿不到就用这里的兜底色。所有窗口统一走这一个入口。</summary>
    public static Brush Res(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var bc = (Color)ColorConverter.ConvertFromString(fallback);
        var brush = new SolidColorBrush(bc);
        brush.Freeze();
        return brush;
    }
}
