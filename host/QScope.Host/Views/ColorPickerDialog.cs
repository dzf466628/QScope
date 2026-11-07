// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 取色对话框：SV 色盘 + 色相条 + 可编辑 Hex + 40 色相色板 + 我的颜色 + 屏幕吸管。
///
/// 交互与色板移植自 dudu-craft 的 code/app/color_picker.py（PyQt6 控件无法直接复用，
/// 这里按同一套规范用 WPF 重写）。差异：QScope 保留「确定/取消」模态语义，
/// 点色块只改当前色，确认后才返回给调用方。
/// </summary>
public class ColorPickerDialog : Window
{
    private Color _current;
    private bool _syncing;
    private readonly Border _preview;
    private readonly TextBox _hexBox;
    private readonly SvBox _sv;
    private readonly HueBar _hue;
    private readonly WrapPanel _minePanel;
    private ScreenColorPicker? _screenPicker;

    public Color Selected { get; private set; }

    /// <summary>当前颜色（不确认也会随色盘变化）；测试与吸管回写用。</summary>
    public Color CurrentColor => _current;

    public ColorPickerDialog(Color initial)
    {
        _current = initial;
        Selected = initial;

        Title = "选取颜色";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");

        var root = new DockPanel { Margin = new Thickness(16) };
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        DockPanel.SetDock(btnBar, Dock.Bottom);
        var ok = new Button
        {
            Content = "确定", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)Application.Current.FindResource("AccentBtn"), IsDefault = true,
        };
        var cancel = new Button
        {
            Content = "取消", MinWidth = 84, IsCancel = true,
            Style = (Style)Application.Current.FindResource("Btn"),
        };
        ok.Click += (_, _) => { Selected = _current; DialogResult = true; Close(); };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        btnBar.Children.Add(ok);
        btnBar.Children.Add(cancel);
        root.Children.Add(btnBar);

        var body = new StackPanel();

        // ---- 顶部：预览 + Hex 输入 + 吸管 ----
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10),
        };
        _preview = new Border
        {
            Width = 54, Height = 36, CornerRadius = new CornerRadius(4),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(_current),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hexBox = new TextBox
        {
            Width = 128, Height = 30, Margin = new Thickness(10, 0, 10, 0),
            Text = ColorUtil.ToHex(_current), FontFamily = new FontFamily("Consolas"),
            FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            Padding = new Thickness(8, 0, 8, 0),
            ToolTip = "支持 #RGB / #RRGGBB，回车或失焦生效",
        };
        _hexBox.LostFocus += (_, _) => CommitHex();
        _hexBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitHex(); _hexBox.SelectAll(); e.Handled = true; }
        };
        var pickBtn = new Button
        {
            Content = "吸管取色", Height = 30, Padding = new Thickness(12, 0, 12, 0),
            Style = (Style)Application.Current.FindResource("Btn"),
            ToolTip = "从屏幕上任意位置取色（Esc / 右键取消）",
        };
        pickBtn.Click += (_, _) => PickFromScreen();
        top.Children.Add(_preview);
        top.Children.Add(_hexBox);
        top.Children.Add(pickBtn);
        body.Children.Add(top);

        // ---- SV 方块 + 色相条 ----
        body.Children.Add(MakeLabel("饱和度 / 明度"));
        _sv = new SvBox();
        _sv.Changed += (_, _) => SyncFromHsv();
        body.Children.Add(_sv);

        body.Children.Add(MakeLabel("色相"));
        _hue = new HueBar();
        _hue.Changed += (_, _) =>
        {
            _sv.SetHsv(_hue.Hue, _sv.Saturation, _sv.Value);
            SyncFromHsv();
        };
        body.Children.Add(_hue);

        // ---- 预设色板 ----
        body.Children.Add(MakeLabel("预设色板（按色相排列）"));
        var palette = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (string hex in ColorPalette.DefaultColors)
            palette.Children.Add(MakeSwatch(hex));
        body.Children.Add(palette);

        // ---- 我的颜色 ----
        var mineHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4),
        };
        mineHeader.Children.Add(new TextBlock
        {
            Text = "我的颜色", Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xD4)),
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        });
        var addBtn = new Button
        {
            Content = "＋", Width = 26, Height = 22, Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(0), ToolTip = "把当前颜色收藏到「我的颜色」",
        };
        addBtn.Click += (_, _) =>
        {
            ColorPalette.Remember(_current);
            RefreshMine();
        };
        mineHeader.Children.Add(addBtn);
        body.Children.Add(mineHeader);

        _minePanel = new WrapPanel { MinHeight = 26 };
        body.Children.Add(_minePanel);
        body.Children.Add(new TextBlock
        {
            Text = "最多保存 20 个；点击色块直接套用，＋ 收藏当前色",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
            FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap,
        });

        root.Children.Add(body);
        Content = root;

        ApplyColor(initial, updateHsv: true);
        RefreshMine();
    }

    private static TextBlock MakeLabel(string text) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xD4)),
        Margin = new Thickness(0, 4, 0, 6),
        FontSize = 12,
    };

    private Border MakeSwatch(string hex)
    {
        var color = ColorUtil.TryParse(hex, out var c) ? c : Colors.White;
        var border = new Border
        {
            Width = 34, Height = 24, Margin = new Thickness(0, 0, 4, 4),
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(color),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = ColorUtil.ToHex(color),
        };
        border.MouseLeftButtonUp += (_, _) => ApplyColor(color, updateHsv: true);
        return border;
    }

    private void RefreshMine()
    {
        _minePanel.Children.Clear();
        var colors = ColorPalette.LoadUserColors();
        if (colors.Count == 0)
        {
            _minePanel.Children.Add(new TextBlock
            {
                Text = "还没有收藏的颜色", Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6)),
                FontSize = 11, Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }
        foreach (string hex in colors)
            _minePanel.Children.Add(MakeSwatch(hex));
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
        _preview.Background = new SolidColorBrush(color);
        string hex = ColorUtil.ToHex(color);
        if (_hexBox.Text != hex)
        {
            _syncing = true;
            _hexBox.Text = hex;
            _syncing = false;
        }
        if (updateHsv)
        {
            double h = 0, s = 0, v = 0;
            ColorToHsv(color, out h, out s, out v);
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
