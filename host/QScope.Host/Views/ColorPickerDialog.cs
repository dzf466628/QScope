// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 取色对话框：SV 色盘 + 色相条 + 吸管 + Hex + 10 列色板。
///
/// 版式照搬 dudu-craft 的 code/app/color_picker.py：252 宽紧凑弹层、
/// SV 236×148、吸管与色相条同一行、19px 色块、单一「我的颜色」网格。
/// 配色仍用 QScope 的暗色令牌（用户要的是版式，不是明暗主题）。
/// QScope 的调用方依赖模态结果，所以底部保留一行很小的确定/取消。
/// </summary>
public class ColorPickerDialog : Window
{
    private const double PopupWidth = 252;
    private const double SvWidth = 236;
    private const double SvHeight = 148;
    private const double SwatchSize = 19;
    private const double SwatchGap = 4;

    private readonly Brush _panelBrush = Res("PanelBrush", "#26262C");
    private readonly Brush _elevBrush = Res("Panel2Brush", "#33333D");
    private readonly Brush _lineBrush = Res("BorderBrush", "#45454F");
    private readonly Brush _textBrush = Res("TextBrush", "#FFFFFF");
    private readonly Brush _subBrush = Res("TextDimBrush", "#C9C9D4");

    private Color _current;
    private bool _syncing;
    private readonly TextBox _hexBox;
    private readonly SvBox _sv;
    private readonly HueBar _hue;
    private readonly WrapPanel _grid;
    private ScreenColorPicker? _screenPicker;

    public Color Selected { get; private set; }

    /// <summary>当前颜色（不确认也会随色盘变化）；测试与吸管回写用。</summary>
    public Color CurrentColor => _current;

    public ColorPickerDialog(Color initial)
    {
        _current = initial;
        Selected = initial;

        Title = "选取颜色";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Width = PopupWidth + 16;   // 左右各 8px 留给投影

        var outer = new Grid { Margin = new Thickness(8) };
        var panel = new Border
        {
            Width = PopupWidth,
            Background = _panelBrush,
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Effect = new DropShadowEffect
            {
                BlurRadius = 18, ShadowDepth = 2, Direction = 270,
                Opacity = 0.45, Color = Colors.Black,
            },
        };
        panel.MouseLeftButtonDown += (_, e) =>
        {
            // 只在面板空白/标题处拖动；点色块、色盘、输入框不触发窗口拖动
            if (e.OriginalSource is Border b && b == panel || e.OriginalSource is TextBlock)
            {
                try { DragMove(); } catch { }
            }
        };

        var body = new StackPanel();

        // ---- SV 色盘 ----
        _sv = new SvBox { Height = SvHeight, Width = SvWidth };
        _sv.Changed += (_, _) => SyncFromHsv();
        body.Children.Add(_sv);

        // ---- 吸管 + 色相条：同一行 ----
        var hueRow = new Grid { Margin = new Thickness(0, 8, 0, 0), Width = SvWidth };
        hueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        hueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        hueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pickBtn = new Button
        {
            Width = 26, Height = 26, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = _elevBrush, BorderBrush = _lineBrush, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, ToolTip = "从屏幕上吸色（Esc / 右键取消）",
            Content = PipetteIcon(),
            // 不用全局 Btn 样式：它自带 MinWidth/Padding，会把 26px 图标按钮撑出格子，
            // 右边被色相条盖住（用户看到的“按钮没显示全”）
            Template = IconButtonTemplate(),
        };
        pickBtn.Click += (_, _) => PickFromScreen();
        Grid.SetColumn(pickBtn, 0);
        hueRow.Children.Add(pickBtn);

        _hue = new HueBar { Height = 26, VerticalAlignment = VerticalAlignment.Center };
        _hue.Changed += (_, _) =>
        {
            _sv.SetHsv(_hue.Hue, _sv.Saturation, _sv.Value);
            SyncFromHsv();
        };
        Grid.SetColumn(_hue, 2);
        hueRow.Children.Add(_hue);
        body.Children.Add(hueRow);

        // ---- Hex 行 ----
        var hexRow = new Grid { Margin = new Thickness(0, 8, 0, 0), Width = SvWidth };
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        hexRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hexTag = new Border
        {
            Background = _elevBrush, BorderBrush = _lineBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = new TextBlock
            {
                Text = "Hex", FontSize = 12, Foreground = _subBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(hexTag, 0);
        hexRow.Children.Add(hexTag);

        _hexBox = new TextBox
        {
            Height = 26, Text = ColorUtil.ToHex(_current),
            FontFamily = new FontFamily("Consolas"), FontSize = 12,
            Foreground = _textBrush, Background = _elevBrush,
            BorderBrush = _lineBrush, BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "支持 #RGB / #RRGGBB，回车或失焦生效",
        };
        _hexBox.LostFocus += (_, _) => CommitHex();
        _hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitHex(); _hexBox.SelectAll(); e.Handled = true; }
        };
        Grid.SetColumn(_hexBox, 2);
        hexRow.Children.Add(_hexBox);
        body.Children.Add(hexRow);

        // ---- 我的颜色（默认色板 + 收藏色统一一张 10 列网格）----
        body.Children.Add(new TextBlock
        {
            Text = "我的颜色", FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = _subBrush, Margin = new Thickness(2, 10, 0, 6),
        });
        _grid = new WrapPanel { Width = SvWidth };
        body.Children.Add(_grid);

        // ---- 底部：模态确认（QScope 调用方依赖确定/取消）----
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var cancel = new Button
        {
            Content = "取消", Width = 64, Height = 26, IsCancel = true,
            Style = (Style)Application.Current.FindResource("Btn"),
        };
        var ok = new Button
        {
            Content = "确定", Width = 64, Height = 26, Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true, Style = (Style)Application.Current.FindResource("AccentBtn"),
        };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        ok.Click += (_, _) => { Selected = _current; DialogResult = true; Close(); };
        footer.Children.Add(cancel);
        footer.Children.Add(ok);
        body.Children.Add(footer);

        panel.Child = body;
        outer.Children.Add(panel);
        Content = outer;

        ApplyColor(initial, updateHsv: true);
        RebuildPalette();
    }

    private static Brush Res(string key, string fallback)
    {
        try
        {
            if (Application.Current?.TryFindResource(key) is Brush b) return b;
        }
        catch { }
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
    }

    private FrameworkElement PipetteIcon()
    {
        // Lucide pipette（ISC），与 dudu-craft 的 pipette.svg 同一套 24×24 几何。
        // 先放进固定 24×24 的 Canvas 再整体缩到 16px：不要让 Path 自己 Stretch，
        // 否则描边会被路径边界裁掉（上一版右上角缺一块就是这个原因）。
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(
                "M12 9 L3.586 17.414 A2 2 0 0 0 3 18.828 V20.172 "
                + "A2 2 0 0 1 2.414 21.586 A2 2 0 0 1 3.828 21 H5.172 "
                + "A2 2 0 0 0 6.586 20.414 L15 12 "
                + "M18 9 L18.4 9.4 A1 1 0 1 1 15.4 12.4 L11.6 8.6 "
                + "A1 1 0 1 1 14.6 5.6 L15 6 L18.4 2.6 A1 1 0 1 1 21.4 5.6 Z "
                + "M2 22 L2.414 21.586"),
            Stroke = _textBrush,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        });
        return new Viewbox { Width = 18, Height = 18, Stretch = Stretch.Uniform, Child = canvas };
    }

    private static ControlTemplate IconButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(Control.Background)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty,
            new System.Windows.Data.Binding(nameof(Control.BorderBrush)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty,
            new System.Windows.Data.Binding(nameof(Control.BorderThickness)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0x3D, 0x3D, 0x47))) { TargetName = "Bd" });
        template.Triggers.Add(hover);
        return template;
    }

    private Border MakeSwatch(string hex)
    {
        var color = ColorUtil.TryParse(hex, out var c) ? c : Colors.White;
        var normalBorder = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
        var hoverBorder = Res("AccentBrush", "#EE335E");
        var border = new Border
        {
            Width = SwatchSize, Height = SwatchSize,
            Margin = new Thickness(0, 0, SwatchGap, SwatchGap),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(color),
            BorderBrush = normalBorder,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = ColorUtil.ToHex(color),
        };
        // 与 dudu-craft 的 ColorSwatch 一致：色卡悬停用强调色描边（不做缩放，19px 放大易糊）
        border.MouseEnter += (_, _) => border.BorderBrush = hoverBorder;
        border.MouseLeave += (_, _) => border.BorderBrush = normalBorder;
        border.MouseLeftButtonUp += (_, _) => ApplyColor(color, updateHsv: true);
        return border;
    }

    private void RebuildPalette()
    {
        _grid.Children.Clear();
        var colors = ColorPalette.DefaultColors
            .Concat(ColorPalette.LoadUserColors().Where(c => !ColorPalette.DefaultColors.Contains(c)))
            .Take(60)   // 6 行；40 默认色 + 最多 20 收藏色
            .ToList();
        foreach (string hex in colors) _grid.Children.Add(MakeSwatch(hex));

        var add = new Button
        {
            Content = "＋", Width = SwatchSize, Height = SwatchSize,
            Margin = new Thickness(0, 0, SwatchGap, SwatchGap),
            FontSize = 13, Padding = new Thickness(0),
            Background = _elevBrush, Foreground = _textBrush,
            BorderBrush = _lineBrush, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, ToolTip = "把当前颜色存进「我的颜色」",
            Style = (Style)Application.Current.FindResource("Btn"),
        };
        add.Click += (_, _) =>
        {
            ColorPalette.Remember(_current);
            RebuildPalette();
        };
        _grid.Children.Add(add);
    }

    private void CommitHex()
    {
        string text = _hexBox.Text?.Trim() ?? "";
        if (ColorUtil.TryParse(text, out var color))
            ApplyColor(color, updateHsv: true);
        else
            _hexBox.Text = ColorUtil.ToHex(_current);   // 非法输入回退，不弹窗打断调色
    }

    private void SyncFromHsv()
    {
        if (_syncing) return;
        ApplyColor(HsvColor.ToColor(_hue.Hue, _sv.Saturation, _sv.Value), updateHsv: false);
    }

    private void ApplyColor(Color color, bool updateHsv)
    {
        _current = color;
        string hex = ColorUtil.ToHex(color);
        if (_hexBox.Text != hex)
        {
            _syncing = true;
            _hexBox.Text = hex;
            _syncing = false;
        }
        if (updateHsv)
        {
            ColorToHsv(color, out double h, out double s, out double v);
            _hue.SetHue(h);
            _sv.SetHsv(h, s, v);
        }
    }

    private void PickFromScreen()
    {
        if (_screenPicker != null) { _screenPicker.Activate(); return; }
        var picker = new ScreenColorPicker();
        _screenPicker = picker;
        picker.Picked += hex =>
        {
            if (ColorUtil.TryParse(hex, out var c)) ApplyColor(c, updateHsv: true);
            Activate();
        };
        picker.Cancelled += () => Activate();
        picker.Closed += (_, _) =>
        {
            if (ReferenceEquals(_screenPicker, picker)) _screenPicker = null;
            Activate();
        };
        picker.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        // 对话框被外部关掉时，吸管的全局钩子必须一起卸，否则会吞掉全系统点击
        try { _screenPicker?.Close(); } catch { }
        _screenPicker = null;
        base.OnClosed(e);
    }

    private static void ColorToHsv(Color color, out double h, out double s, out double v)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        v = max;
        s = max <= 0 ? 0 : delta / max;
        if (delta <= 0) { h = 0; return; }
        if (max == r) h = ((g - b) / delta) / 6;
        else if (max == g) h = (2 + (b - r) / delta) / 6;
        else h = (4 + (r - g) / delta) / 6;
        if (h < 0) h += 1;
    }
}
