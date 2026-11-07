using System;
// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 网页预览的视口缩放与设备模拟。
///
/// 抽成独立类是为了**能被测试直接调用**：这段逻辑以前只活在 MainWindow 里，
/// 对错只能靠肉眼在界面上看，于是"比例不对"改了两轮还是不对。
/// 现在测试可以拿真实的预览区宽度算出缩放，套到真实浏览器上量结果。
/// </summary>
public static class WebViewport
{
    public const double MinZoom = 0.1;
    public const double MaxZoom = 5.0;

    /// <summary>窄于此宽度按移动端模拟（触屏 / 无悬停）。</summary>
    public const double MobileMaxWidth = 500;

    /// <summary>预览区里滚动条/边框占掉的补偿量。</summary>
    public const double PanePadding = 2;

    /// <summary>
    /// 缩放 = 预览区宽 ÷ 预设宽，**但不超过 1**。
    ///
    /// 上限 1 是实测逼出来的：WebView2 在移动端模拟（mobile=true）下把
    /// devicePixelRatio 钉在 1，**放大不生效**。曾经允许放大到 1.49（手机预设 @ 宽预览区），
    /// 结果是缩放没起作用、页面按预览区宽度排版 → 内容横向溢出 → 又变成"右边显示不全"。
    /// 所以预设比预览区小的时候保持 1:1 真实尺寸（右侧留白，但不裁内容）。
    ///
    /// presetWidth &lt;= 0 表示「自适应列宽」，此时不缩放，交给页面自己排。
    /// </summary>
    public static double ComputeZoom(double paneWidth, double presetWidth)
    {
        if (presetWidth <= 0) return 1.0;
        double avail = paneWidth - PanePadding;
        if (avail <= 1) return 1.0;   // 还没布局出来（首次 ApplyViewport 可能早于布局），别乱缩
        return Math.Clamp(avail / presetWidth, MinZoom, 1.0);
    }

    /// <summary>
    /// 预览区宽度不够放下整个视口时的提示（首页/状态栏用）。
    /// 缩放会被 MinZoom 夹住，此时内容一定看不全，得让用户知道。
    /// </summary>
    public static bool ZoomClampedLow(double paneWidth, double presetWidth)
        => presetWidth > 0 && paneWidth - PanePadding > 1
           && (paneWidth - PanePadding) / presetWidth < MinZoom;

    /// <summary>
    /// CDP 设备模拟参数。
    ///
    /// ⚠ 这里写的是**模拟视口在屏幕上占多大**（= 预设 × 缩放），**不是预设本身**。
    /// 这一点实测踩过两次（tests/ViewportSmoke 量 innerWidth 与缩放的关系）：
    ///
    ///  浏览器缩放 z 的语义是「布局视口 = 屏幕上的 CSS 宽度 ÷ z」。
    ///  · 只写预设宽（width=1280）+ 缩放 0.33 → 布局视口 = 1280/0.33 = 3919，
    ///    预设完全失效，而画出来的东西又比预览区大 → 横版"右边显示不全"。
    ///  · 写 预设×缩放（width=420）+ 缩放 0.33 → 布局视口 = 420/0.33 = 1280 ✓，
    ///    正好等于预设，且整幅视口刚好铺满预览区。
    ///
    /// 另外两个坑（同样是实测结论，别再改回去）：
    ///  · ZoomFactor 与 CDP 的 width **会叠加**，两个都按预设写就是上面第一种错误；
    ///  · CDP 的 `scale` / `deviceScaleFactor` 在 WebView2 里对我们的场景无效
    ///   （devicePixelRatio 始终报 1），所以缩放只能靠 ZoomFactor。
    /// </summary>
    /// <param name="displayScale">显示缩放 = 预览区宽 ÷ 预设宽；&lt;=0 表示自适应（不模拟）</param>
    public static string BuildDeviceMetricsJson(double presetWidth, double presetHeight,
                                               double displayScale = 0)
    {
        if (presetWidth <= 0)
            return "{\"width\":0,\"height\":0,\"deviceScaleFactor\":0,\"mobile\":false}";

        double s = displayScale > 0 ? displayScale : 1.0;
        int w = Math.Max(1, (int)Math.Round(presetWidth * s));
        int h = Math.Max(1, (int)Math.Round(presetHeight * s));
        bool mobile = presetWidth <= MobileMaxWidth;
        return $"{{\"width\":{w},\"height\":{h}," +
               $"\"deviceScaleFactor\":0,\"mobile\":{(mobile ? "true" : "false")}}}";
    }
}
