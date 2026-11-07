using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace QScope.Sdk;

/// <summary>
/// 「内容型」窗口的公共外壳：深色圆角 + 标题 + 关闭按钮，与 ThemedDialog 同一套配色。
///
/// 为什么抽出来：关于 / MCP / 快捷键三个窗口如果各写一份外壳，改一次配色要改三处，
/// 而且必然漏一处——这个项目里已经吃过"两处维护同一规则"的亏。
/// </summary>
public static class ModalShell
{
    public static Brush Res(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var c = (Color)ColorConverter.ConvertFromString(fallback)!;
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    public static Style? StyleOrNull(string key)
        => Application.Current?.TryFindResource(key) as Style;

    /// <summary>
    /// 窗口右上角的关闭按钮：始终透明底，悬浮只把 ✕ 变红。
    ///
    /// 不用默认 Button 模板：默认模板在悬浮时会铺一层系统浅蓝底（用户截图反馈过），
    /// 和深色窗口完全不搭。这里给一个只有 Border + ContentPresenter 的空模板，
    /// 再用触发器只改 Foreground。
    /// </summary>
    public static Button CloseButton(double width = 30, double height = 26)
    {
        var close = new Button
        {
            Content = "✕",
            Width = width,
            Height = height,
            FontSize = 13,
            Foreground = Res("TextDimBrush", "#C9C9D4"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            FocusVisualStyle = null,
            ToolTip = "关闭（Esc）",
        };

        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.ForegroundProperty, Res("DangerBrush", "#FF5A5A")));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.ForegroundProperty, Res("DangerBrush", "#FF5A5A")));
        template.Triggers.Add(pressed);

        close.Template = template;
        return close;
    }

    /// <summary>创建窗口但不显示——调用方决定 ShowDialog 还是 Show。</summary>
    public static Window Create(Window? owner, string title, double width, FrameworkElement body)
    {
        var bg = Res("BgBrush", "#1B1B1F");
        var border = Res("BorderBrush", "#45454F");
        var text = Res("TextBrush", "#FFFFFF");
        var dim = Res("TextDimBrush", "#C9C9D4");

        var win = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            WindowStartupLocation = owner != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen,
            MaxHeight = Math.Max(420, (owner?.ActualHeight ?? 700) - 80),
        };
        if (owner != null && owner.IsVisible) win.Owner = owner;

        var root = new DockPanel { LastChildFill = true };

        // ---- 标题行 ----
        var head = new DockPanel { Margin = new Thickness(22, 16, 16, 10) };
        // 不套 Btn 样式：Btn 有最小宽/Padding，会把 ✕ 压扁成一个看不出的符号
        //（用户反馈"关闭按钮看不出来"，截图里只剩下一个 ">"）。
        var close = CloseButton();
        close.Click += (_, _) => win.Close();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);

        head.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // ---- 内容（可滚动，内容长的窗口不会撑出屏幕） ----
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(22, 0, 22, 20),
            Content = body,
        };
        root.Children.Add(scroller);

        var frame = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = root,
        };
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { win.DragMove(); } catch { /* 拖动失败无所谓 */ }
            }
        };

        win.Content = frame;
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { win.Close(); e.Handled = true; }
        };
        return win;
    }

    /// <summary>小标题（分组）。</summary>
    public static TextBlock Section(string text) => new()
    {
        Text = text,
        Foreground = Res("TextDimBrush", "#C9C9D4"),
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 14, 0, 6),
    };

    /// <summary>一行「标签 → 值」，标签定宽对齐。</summary>
    public static Grid Row(string label, string value, bool mono = false)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var l = new TextBlock
        {
            Text = label,
            Foreground = Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12,
            Margin = new Thickness(0, 1, 8, 1),
            TextWrapping = TextWrapping.Wrap,
        };
        var v = new TextBlock
        {
            Text = value,
            Foreground = Res("TextBrush", "#FFFFFF"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 1),
        };
        if (mono) v.FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace");
        Grid.SetColumn(l, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        return g;
    }

    public static Border Divider() => new()
    {
        Height = 1,
        Background = Res("BorderBrush", "#45454F"),
        Margin = new Thickness(0, 12, 0, 4),
        Opacity = 0.7,
    };

    /// <summary>等宽只读块（配置示例、路径）。</summary>
    public static Border Mono(string text) => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C)),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 6, 0, 0),
        Child = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Res("TextBrush", "#FFFFFF"),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.NoWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 180,
        },
    };

    /// <summary>底部按钮行（右对齐）。</summary>
    public static StackPanel Buttons(params (string Text, bool Primary, Action OnClick)[] defs)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        foreach (var (text, primary, onClick) in defs)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 88,
                Height = 30,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(14, 4, 14, 4),
                Cursor = Cursors.Hand,
            };
            if (StyleOrNull(primary ? "AccentBtn" : "Btn") is { } st) b.Style = st;
            b.FocusVisualStyle = null;
            b.Click += (_, _) => onClick();
            row.Children.Add(b);
        }
        return row;
    }
}
