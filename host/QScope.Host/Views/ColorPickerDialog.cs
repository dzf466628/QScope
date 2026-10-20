// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// 深色风格取色弹窗：预设色板 + R/G/B 滑杆 + 实时预览。
/// </summary>
public class ColorPickerDialog : Window
{
    private Color _current;
    private readonly Border _preview;
    private readonly TextBlock _hexText;
    private readonly Slider _rBar, _gBar, _bBar;
    private bool _syncing;

    private static readonly string[] Presets =
    {
        "#1B1B1F", "#26262C", "#33333D", "#45454F", "#666670", "#9AA0A6", "#C9C9D4", "#FFFFFF",
        "#EE335E", "#FF7A9A", "#C22573", "#AF52DE", "#7B61FF", "#3B82F6", "#34C759", "#FFB020",
        "#FF453A", "#FF6B6B", "#FF9F43", "#F7DC6F", "#2ECC71", "#1ABC9C", "#48DBFB", "#54A0FF",
        "#0F0F12", "#18181C", "#222228", "#2D2D35", "#3D2A35", "#5B5F6B", "#718096", "#E8ECF2",
        "#1A3A5F", "#14452F", "#4A1F2D", "#3A1F4A", "#1F3A3A", "#4A3A1F", "#2A2A35", "#121214",
    };

    public Color Selected { get; private set; }

    public ColorPickerDialog(Color initial)
    {
        _current = initial;
        Selected = initial;

        Title = "选取颜色";
        Width = 420;
        Height = 480;
        Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        Foreground = Brushes.White;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        ShowInTaskbar = false;

        var root = new DockPanel { Margin = new Thickness(14) };

        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        DockPanel.SetDock(btnBar, Dock.Bottom);
        var btnStyle = (Style)Application.Current.FindResource("Btn");
        var ok = new Button { Content = "确定", MinWidth = 80, Margin = new Thickness(0, 0, 8, 0), Style = btnStyle };
        var cancel = new Button { Content = "取消", MinWidth = 80, Style = btnStyle };
        ok.Click += (_, _) => { Selected = _current; DialogResult = true; Close(); };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        btnBar.Children.Add(ok);
        btnBar.Children.Add(cancel);
        root.Children.Add(btnBar);

        var body = new StackPanel();

        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        _preview = new Border
        {
            Width = 56, Height = 36, CornerRadius = new CornerRadius(4),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(_current),
        };
        _hexText = new TextBlock
        {
            Text = $"#{_current.R:X2}{_current.G:X2}{_current.B:X2}",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14,
        };
        topRow.Children.Add(_preview);
        topRow.Children.Add(_hexText);
        body.Children.Add(topRow);

        body.Children.Add(MakeLabel("预设色板"));
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var hex in Presets)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var cc = c;
            var sw = new Border
            {
                Width = 36, Height = 26, Margin = new Thickness(0, 0, 4, 4),
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(c),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = hex,
            };
            sw.MouseLeftButtonUp += (_, _) => SetColor(cc);
            wrap.Children.Add(sw);
        }
        body.Children.Add(wrap);

        body.Children.Add(MakeLabel("RGB"));
        _rBar = MakeChannelRow(body, "R");
        _gBar = MakeChannelRow(body, "G");
        _bBar = MakeChannelRow(body, "B");

        // 构造末尾统一设初值，避免 ValueChanged 时 _gBar/_bBar 还是 null
        _syncing = true;
        _rBar.Value = initial.R;
        _gBar.Value = initial.G;
        _bBar.Value = initial.B;
        _syncing = false;

        root.Children.Add(body);
        Content = root;
    }

    private static TextBlock MakeLabel(string t) => new()
    {
        Text = t,
        Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xD4)),
        Margin = new Thickness(0, 4, 0, 4),
    };

    private Slider MakeChannelRow(StackPanel body, string name)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        row.Children.Add(new TextBlock
        {
            Text = name, Width = 20, VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xC9, 0xD4)),
        });
        var sl = new Slider
        {
            Minimum = 0, Maximum = 255, Width = 300,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sl.ValueChanged += OnChannelChanged;
        row.Children.Add(sl);
        body.Children.Add(row);
        return sl;
    }

    private void OnChannelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        _current = Color.FromRgb(
            (byte)_rBar.Value,
            (byte)_gBar.Value,
            (byte)_bBar.Value);
        UpdatePreview();
    }

    private void SetColor(Color c)
    {
        _current = c;
        _syncing = true;
        _rBar.Value = c.R;
        _gBar.Value = c.G;
        _bBar.Value = c.B;
        _syncing = false;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        _preview.Background = new SolidColorBrush(_current);
        _hexText.Text = $"#{_current.R:X2}{_current.G:X2}{_current.B:X2}";
    }
}
