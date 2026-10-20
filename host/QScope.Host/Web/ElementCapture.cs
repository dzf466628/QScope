// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;

namespace QScope.Host.Web;

/// <summary>
/// 元素预览的 CDP 截取计划（纯逻辑，由 WebSmoke 直接链接测试）。
/// 对视口内/部分可见元素，从当前视口合成表面截取可见交集，使用视口坐标，
/// 并关闭 captureBeyondViewport；这样无需为一张小图请求整页视口外栅格化。
/// 只有元素完全不在可见视口时，才用文档坐标 + captureBeyondViewport。
/// </summary>
internal static class ElementCapturePolicy
{
    /// <summary>文档坐标系下的矩形。</summary>
    public readonly record struct Rect(double X, double Y, double W, double H);

    /// <summary>一次截图的执行计划。</summary>
    /// <param name="Clip">CDP clip（CSS 像素；fromSurface 时为视口坐标，越界时为文档坐标）。</param>
    /// <param name="FromSurface">是否从当前合成表面截取。</param>
    /// <param name="CaptureBeyondViewport">是否允许截取视口外内容。</param>
    public readonly record struct Plan(Rect Clip, bool FromSurface, bool CaptureBeyondViewport);

    public const double MinSize = 2;

    /// <summary>为文档坐标矩形计算最合适的截图路径。</summary>
    public static Plan BuildPlan(Rect docRect, double scrollX, double scrollY,
                                 double viewW, double viewH)
    {
        bool viewportKnown = viewW > 0 && viewH > 0;
        if (!viewportKnown)
            return new Plan(docRect, FromSurface: true, CaptureBeyondViewport: true);

        double ix0 = Math.Max(docRect.X, scrollX);
        double iy0 = Math.Max(docRect.Y, scrollY);
        double ix1 = Math.Min(docRect.X + docRect.W, scrollX + viewW);
        double iy1 = Math.Min(docRect.Y + docRect.H, scrollY + viewH);
        double iw = ix1 - ix0, ih = iy1 - iy0;

        if (iw < MinSize || ih < MinSize)
        {
            // 完全在视口外：为了保持选中元素预览可用，退回文档坐标全范围截取。
            return new Plan(docRect, FromSurface: true, CaptureBeyondViewport: true);
        }

        // fromSurface=true 且 captureBeyondViewport=false 时 clip 使用视口坐标；
        // 只截当前画面中确实可见的那一部分。
        return new Plan(
            new Rect(ix0 - scrollX, iy0 - scrollY, iw, ih),
            FromSurface: true,
            CaptureBeyondViewport: false);
    }
}
