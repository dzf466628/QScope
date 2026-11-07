// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QScope.Host.Views;

/// <summary>
/// 屏幕吸管：跟随光标的放大镜，屏幕保持原样（不铺全屏截图）。
///
/// 交互照搬 dudu-craft 的取色器：25ms 抓光标周围 11×11 像素、8 倍放大，
/// 左键取色、右键/Esc 取消。全局点击靠 WH_MOUSE_LL 低级钩子接管；
/// 钩子回调里只置标志，真正的取样/收尾都放在 DispatcherTimer 里做。
///
/// 依赖：只用 user32/gdi32 的 BitBlt 取像素，不引入 System.Drawing
///（宿主已不依赖它，见 csproj 注释）。
/// </summary>
internal sealed class ScreenColorPicker : Window
{
    private const int ViewPixels = 11;
    private const int Zoom = 10;
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int VkEscape = 0x1B;
    private const int VkSpace = 0x20;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint Srccopy = 0x00CC0020;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;

    private readonly Image _image;
    private readonly Border _chip;
    private readonly TextBlock _hexText;
    private readonly TextBlock _hint;
    private readonly DispatcherTimer _timer;
    private readonly LowLevelMouseProc _proc;
    private IntPtr _hook;
    private bool _leftClick, _rightClick, _finished;
    private string _color = "#FFFFFF";
    private BitmapSource? _sample;

    public event Action<string>? Picked;
    public event Action? Cancelled;

    public ScreenColorPicker()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = ViewPixels * Zoom + 16;
        // 高度按内容算：提示文案在钩子不可用时会换成两行，固定高度会裁掉
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "取色：左键确认，右键 / Esc 取消";

        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7),
        };
        var stack = new StackPanel();
        var canvas = new Canvas { Width = ViewPixels * Zoom, Height = ViewPixels * Zoom };
        _image = new Image { Width = ViewPixels * Zoom, Height = ViewPixels * Zoom, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        canvas.Children.Add(_image);
        // 网格 + 中心格白框：中心这一格才是取到的像素
        var gridBrush = new SolidColorBrush(Color.FromArgb(28, 0, 0, 0));
        for (int i = 1; i < ViewPixels; i++)
        {
            canvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = i * Zoom, Y1 = 0, X2 = i * Zoom, Y2 = ViewPixels * Zoom,
                Stroke = gridBrush, StrokeThickness = 1,
            });
            canvas.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, Y1 = i * Zoom, X2 = ViewPixels * Zoom, Y2 = i * Zoom,
                Stroke = gridBrush, StrokeThickness = 1,
            });
        }
        int half = ViewPixels / 2;
        canvas.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Width = Zoom, Height = Zoom,
            Stroke = Brushes.White, StrokeThickness = 2,
            Margin = new Thickness(0),
            RenderTransform = new TranslateTransform(half * Zoom, half * Zoom),
        });
        stack.Children.Add(canvas);

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 2, 0) };
        _chip = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hexText = new TextBlock
        {
            Text = "#FFFFFF", Foreground = Brushes.White, FontFamily = new FontFamily("Consolas"),
            FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        bar.Children.Add(_chip);
        bar.Children.Add(_hexText);
        stack.Children.Add(bar);
        // 与截图一致：默认不占一行提示；只有钩子装不上时才显示兜底说明
        _hint = new TextBlock
        {
            Text = "", Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
            FontSize = 10, Margin = new Thickness(2, 4, 2, 0), TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        stack.Children.Add(_hint);
        root.Child = stack;
        Content = root;

        _proc = HookCallback;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(25) };
        _timer.Tick += (_, _) => Tick();
        KeyDown += OnKeyDown;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try { _hook = SetWindowsHookEx(WhMouseLl, _proc, GetModuleHandle(null), 0); }
        catch { _hook = IntPtr.Zero; }
        if (_hook == IntPtr.Zero)
        {
            _hint.Text = "全局取色不可用：光标放到目标上按空格取色；Esc 取消";
            _hint.Visibility = Visibility.Visible;
        }
    }

    public void Start()
    {
        Show();
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        if (_finished) return;
        if ((GetAsyncKeyState(VkEscape) & 0x8000) != 0) { Cancel(); return; }
        if (_leftClick) { _leftClick = false; Accept(); return; }
        if (_rightClick) { _rightClick = false; Cancel(); return; }
        if (!GetCursorPos(out var pt)) return;

        // 钩子装不上时的兜底：光标不在放大镜上时按下左键，按取色处理
        if (_hook == IntPtr.Zero && (GetAsyncKeyState(0x01) & 0x8000) != 0 && !IsCursorOverSelf(pt))
        {
            Accept();
            return;
        }

        _sample = Capture(pt.X - ViewPixels / 2, pt.Y - ViewPixels / 2, ViewPixels, ViewPixels);
        if (_sample != null)
        {
            _image.Source = _sample;
            int mid = ViewPixels / 2;
            byte[] pixels = new byte[ViewPixels * ViewPixels * 4];
            _sample.CopyPixels(pixels, ViewPixels * 4, 0);
            int idx = (mid * ViewPixels + mid) * 4;
            var c = Color.FromRgb(pixels[idx + 2], pixels[idx + 1], pixels[idx]);
            _color = Services.ColorUtil.ToHex(c);
            _chip.Background = new SolidColorBrush(c);
            _hexText.Text = _color;
        }
        PositionNear(pt);
    }

    private bool IsCursorOverSelf(POINT pt)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
        return pt.X >= r.Left && pt.X <= r.Right && pt.Y >= r.Top && pt.Y <= r.Bottom;
    }

    private void PositionNear(POINT pt)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!GetWindowRect(hwnd, out var rect)) return;
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        int left = pt.X + 18, top = pt.Y + 18;
        int vx = GetSystemMetrics(SmXVirtualScreen), vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = GetSystemMetrics(SmCxVirtualScreen), vh = GetSystemMetrics(SmCyVirtualScreen);
        if (left + w > vx + vw) left = pt.X - 18 - w;
        if (top + h > vy + vh) top = pt.Y - 18 - h;
        SetWindowPos(hwnd, HwndTopmost, left, top, 0, 0, SwpNoSize | SwpNoActivate);
    }

    private void Accept()
    {
        if (_finished) return;
        // 定时器 25ms 一次：鼠标可能在这 25ms 内移到别处，确认时再抓一次当前像素
        if (GetCursorPos(out var pt))
        {
            var shot = Capture(pt.X - ViewPixels / 2, pt.Y - ViewPixels / 2, ViewPixels, ViewPixels);
            if (shot != null)
            {
                byte[] pixels = new byte[ViewPixels * ViewPixels * 4];
                shot.CopyPixels(pixels, ViewPixels * 4, 0);
                int mid = ViewPixels / 2;
                int idx = (mid * ViewPixels + mid) * 4;
                _color = Services.ColorUtil.ToHex(Color.FromRgb(pixels[idx + 2], pixels[idx + 1], pixels[idx]));
            }
        }
        _finished = true;
        Cleanup();
        Picked?.Invoke(_color);
        Close();
    }

    private void Cancel()
    {
        if (_finished) return;
        _finished = true;
        Cleanup();
        Cancelled?.Invoke();
        Close();
    }

    private void Cleanup()
    {
        _timer.Stop();
        if (_hook != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_hook); } catch { }
            _hook = IntPtr.Zero;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Cleanup();
        base.OnClosed(e);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancel();
        else if (e.Key == Key.Space) Accept();
        else if (e.Key == Key.Enter) Accept();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == WmLButtonDown) { _leftClick = true; return new IntPtr(1); }
            if (msg == WmRButtonDown) { _rightClick = true; return new IntPtr(1); }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>用 BitBlt 抓屏幕一小块，返回 Bgra32；失败返回 null。</summary>
    private static BitmapSource? Capture(int x, int y, int w, int h)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = IntPtr.Zero, bmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            if (screenDc == IntPtr.Zero) return null;
            memDc = CreateCompatibleDC(screenDc);
            bmp = CreateCompatibleBitmap(screenDc, w, h);
            if (memDc == IntPtr.Zero || bmp == IntPtr.Zero) return null;
            old = SelectObject(memDc, bmp);
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, x, y, Srccopy)) return null;

            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32,
                    Compression = 0, SizeImage = w * h * 4,
                },
            };
            byte[] data = new byte[w * h * 4];
            if (GetDIBits(memDc, bmp, 0, (uint)h, data, ref info, 0) == 0) return null;
            var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, data, w * 4);
            source.Freeze();
            return source;
        }
        catch { return null; }
        finally
        {
            if (old != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, old);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ---------------- Win32 ----------------
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public int Colors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h,
        IntPtr hdcSrc, int srcX, int srcY, uint rop);
    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines,
        byte[] bits, ref BitmapInfo info, uint usage);
}
