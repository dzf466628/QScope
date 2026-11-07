// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>HSV 取色用的自绘控件（饱和度/明度方块、色相条）。</summary>
internal static class HsvColor
{
    public static Color ToColor(double h, double s, double v)
    {
        h = Math.Clamp(h, 0, 0.999999);
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        int i = (int)(h * 6);
        double f = h * 6 - i;
        double p = v * (1 - s);
        double q = v * (1 - f * s);
        double t = v * (1 - (1 - f) * s);
        (double r, double g, double b) = (i % 6) switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }
}

/// <summary>饱和度/明度方块：横轴 S、纵轴 V，底色跟当前色相走。</summary>
internal sealed class SvBox : FrameworkElement
{
    private double _h, _s = 1, _v = 1;

    public double Hue => _h;
    public double Saturation => _s;
    public double Value => _v;

    public event EventHandler? Changed;

    public SvBox()
    {
        Height = 168;
        MinHeight = 120;
        Cursor = Cursors.Cross;
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    public void SetHsv(double h, double s, double v, bool raise = false)
    {
        _h = Math.Clamp(h, 0, 0.999999);
        _s = Math.Clamp(s, 0, 1);
        _v = Math.Clamp(v, 0, 1);
        InvalidateVisual();
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateFrom(Point p)
    {
        _s = Math.Clamp(p.X / Math.Max(ActualWidth - 1, 1), 0, 1);
        _v = 1 - Math.Clamp(p.Y / Math.Max(ActualHeight - 1, 1), 0, 1);
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        UpdateFrom(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            UpdateFrom(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        var rect = new Rect(0.5, 0.5, w - 1, h - 1);
        dc.PushClip(new RectangleGeometry(rect, 6, 6));
        dc.DrawRectangle(new SolidColorBrush(HsvColor.ToColor(_h, 1, 1)), null, rect);
        dc.DrawRectangle(new LinearGradientBrush(
            Color.FromArgb(255, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0), null, rect);
        dc.DrawRectangle(new LinearGradientBrush(
            Color.FromArgb(0, 0, 0, 0), Colors.Black, 90), null, rect);
        dc.Pop();

        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)), 1), rect, 6, 6);

        var center = new Point(_s * (w - 1), (1 - _v) * (h - 1));
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 3), center, 6, 6);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1.6), center, 6, 6);
    }
}

/// <summary>色相条：横向 0~360，带一个圆形滑块。</summary>
internal sealed class HueBar : FrameworkElement
{
    private double _h;

    public double Hue => _h;
    public event EventHandler? Changed;

    public HueBar()
    {
        Height = 20;
        Cursor = Cursors.Hand;
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    public void SetHue(double h, bool raise = false)
    {
        _h = Math.Clamp(h, 0, 0.999999);
        InvalidateVisual();
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateFrom(Point p)
    {
        double left = 8, width = Math.Max(ActualWidth - 16, 1);
        _h = Math.Clamp((p.X - left) / width, 0, 0.999999);
        InvalidateVisual();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        UpdateFrom(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            UpdateFrom(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20) return;
        double left = 8, width = Math.Max(w - 16, 1), barH = 12;
        var bar = new Rect(left, (h - barH) / 2, width, barH);
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++)
            gradient.GradientStops.Add(new GradientStop(HsvColor.ToColor(i / 6.0, 1, 1), i / 6.0));
        dc.DrawRoundedRectangle(gradient, null, bar, barH / 2, barH / 2);

        var center = new Point(left + _h * width, h / 2);
        dc.DrawEllipse(new SolidColorBrush(HsvColor.ToColor(_h, 1, 1)), new Pen(Brushes.White, 2.4), center, 7, 7);
    }
}
