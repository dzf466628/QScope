// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>弹窗语义：决定标题色点，也决定默认按钮文案。</summary>
public enum DialogKind { Info, Warn, Error, Question }

/// <summary>用户的选择。Yes/No 只给三态确认用（网页刷新那种"保留/丢弃/取消"）。</summary>
public enum DialogChoice { Ok, Cancel, Yes, No }

/// <summary>
/// 软件自己的弹窗（替代系统 MessageBox）。
///
/// 为什么必须换掉系统弹窗：
/// · 系统框是白色直角，与本项目深色主题完全割裂，出现在玫红主色的界面里像外挂；
/// · 系统框没有"详情折叠"，要么一句话说不清，要么把一整屏堆栈砸到用户脸上；
/// · 崩溃兜底里连弹一屏堆栈既看不懂也没法带走，真正有用的信息（日志路径）反而被挤掉。
///
/// 设计约束：
/// · **绝不回退到 MessageBox**。自绘失败时只写日志、静默放弃 —— 规则就是不许出现系统框。
/// · 只用代码构建（不新增 XAML 文件），样式取自 App.xaml 的现有令牌（BgBrush / AccentBtn…），
///   拿不到资源时用内置同色兜底，保证设计器里也能正常显示。
/// · 尺寸自适应内容，长文本换行，详情放进可滚动只读框（可选中复制）。
/// </summary>
public static class ThemedDialog
{
    public static void Info(Window? owner, string title, string message, string? detail = null)
        => Show(owner, title, message, DialogKind.Info, detail, ("知道了", DialogChoice.Ok, true));

    public static void Warn(Window? owner, string title, string message, string? detail = null)
        => Show(owner, title, message, DialogKind.Warn, detail, ("知道了", DialogChoice.Ok, true));

    public static void Error(Window? owner, string title, string message, string? detail = null)
        => Show(owner, title, message, DialogKind.Error, detail, ("知道了", DialogChoice.Ok, true));

    /// <summary>确认框：返回 true 表示用户选了「确定/继续」。</summary>
    public static bool Confirm(Window? owner, string title, string message, string? detail = null,
        string okText = "确定", string cancelText = "取消", bool danger = false)
    {
        var r = Show(owner, title, message, danger ? DialogKind.Warn : DialogKind.Question, detail,
            (cancelText, DialogChoice.Cancel, false), (okText, DialogChoice.Ok, true));
        return r == DialogChoice.Ok;
    }

    /// <summary>
    /// 三态或多按钮询问（如「保留改动 / 丢弃改动 / 取消」）。
    /// 按钮顺序即显示顺序；<c>Primary=true</c> 的那个用主色按钮并接管回车。
    /// </summary>
    public static DialogChoice Ask(Window? owner, string title, string message, DialogKind kind,
        string? detail, params (string Text, DialogChoice Result, bool Primary)[] buttons)
        => Show(owner, title, message, kind, detail, buttons);

    private static DialogChoice Show(Window? owner, string title, string message, DialogKind kind,
        string? detail, params (string Text, DialogChoice Result, bool Primary)[] buttons)
    {
        try
        {
            var dlg = new ThemedDialogWindow(owner, title, message, kind, detail, buttons);
            dlg.ShowDialog();
            return dlg.Result;
        }
        catch (Exception ex)
        {
            // 规则不允许回退到系统弹窗：写日志，静默放弃这次提示。
            AppLog.Write($"[dialog] 自绘弹窗展示失败：{ex}");
            return DialogChoice.Cancel;
        }
    }
}

/// <summary>代码构建的深色弹窗窗口（由 ThemedDialog 统一创建）。</summary>
public sealed class ThemedDialogWindow : Window
{
    public DialogChoice Result { get; private set; } = DialogChoice.Cancel;

    /// <summary>资源缺失时的兜底色，与 App.xaml 的令牌同值。</summary>
    private static Brush Res(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var c = (Color)ColorConverter.ConvertFromString(fallback)!;
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static Style? StyleOrNull(string key)
        => Application.Current?.TryFindResource(key) as Style;

    public ThemedDialogWindow(Window? owner, string title, string message, DialogKind kind,
        string? detail, IReadOnlyList<(string Text, DialogChoice Result, bool Primary)> buttons)
    {
        var bg = Res("BgBrush", "#1B1B1F");
        var panel2 = Res("Panel2Brush", "#33333D");
        var border = Res("BorderBrush", "#45454F");
        var text = Res("TextBrush", "#FFFFFF");
        var dim = Res("TextDimBrush", "#C9C9D4");
        var accent = Res("AccentBrush", "#EE335E");
        var accentLight = Res("AccentLightBrush", "#FF7A9A");
        var accentDark = Res("AccentDarkBrush", "#C22573");
        var warn = Res("WarnBrush", "#FFB020");

        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 660;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        if (owner != null && owner.IsLoaded) Owner = owner;

        var dotColor = kind switch
        {
            DialogKind.Warn => warn,
            DialogKind.Error => accent,
            DialogKind.Question => accentLight,
            _ => accent,
        };

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

        // ---- 标题行：色点 + 标题 + 关闭 ----
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Width = 8, Height = 8, Fill = dotColor,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 9, 0),
        };
        Grid.SetColumn(dot, 0);
        head.Children.Add(dot);

        var titleText = new TextBlock
        {
            Text = title, Foreground = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(titleText, 1);
        head.Children.Add(titleText);

        var close = new Button
        {
            Content = "✕", Width = 26, Height = 22, Margin = new Thickness(10, 0, 0, 0),
            Foreground = dim, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand, Focusable = false, ToolTip = "关闭（Esc）",
        };
        close.Click += (_, _) => { Result = DialogChoice.Cancel; Close(); };
        Grid.SetColumn(close, 2);
        head.Children.Add(close);

        root.Children.Add(head);

        // ---- 正文 ----
        root.Children.Add(new TextBlock
        {
            Text = message, Foreground = dim, FontSize = 13, LineHeight = 21,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 580, Margin = new Thickness(0, 12, 0, 0),
        });

        // ---- 详情（默认收起，可选中复制）----
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var detailHost = new Border
            {
                Background = panel2, CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 12, 0, 0),
                Visibility = Visibility.Collapsed,
            };
            detailHost.Child = new TextBox
            {
                Text = detail, IsReadOnly = true, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, Foreground = dim, FontSize = 11.5,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                MaxHeight = 240, MaxWidth = 560, TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            };

            var toggle = new ToggleButton
            {
                Content = "显示详情 ▾", Foreground = accentLight, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Cursor = Cursors.Hand, FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(0), Focusable = false,
            };
            toggle.Checked += (_, _) => { detailHost.Visibility = Visibility.Visible; toggle.Content = "收起详情 ▴"; };
            toggle.Unchecked += (_, _) => { detailHost.Visibility = Visibility.Collapsed; toggle.Content = "显示详情 ▾"; };
            root.Children.Add(toggle);
            root.Children.Add(detailHost);
        }

        // ---- 按钮行（右对齐）----
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };

        Button? primary = null;
        foreach (var (label, choice, isPrimary) in buttons)
        {
            var style = StyleOrNull(isPrimary ? "AccentBtn" : "Btn");
            var btn = new Button
            {
                Content = label, MinWidth = 88, Height = 30, Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(14, 4, 14, 4), Cursor = Cursors.Hand,
            };
            if (style != null) btn.Style = style;
            else
            {
                btn.Foreground = text;
                btn.Background = isPrimary ? accentDark : panel2;
            }
            var captured = choice;
            btn.Click += (_, _) => { Result = captured; Close(); };
            if (isPrimary) { btn.IsDefault = true; primary = btn; }
            row.Children.Add(btn);
        }
        root.Children.Add(row);

        var frame = new Border
        {
            Background = bg, BorderBrush = border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Child = root,
        };
        // 无边框窗口靠拖内容区移动
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* 拖动失败无所谓 */ }
            }
        };

        Content = frame;

        // Esc 一律按"取消/关闭"处理；回车交给主按钮（IsDefault）
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Result = DialogChoice.Cancel;
                Close();
                e.Handled = true;
            }
        };

        // 键盘可达：默认焦点给主按钮（没有就第一个）
        Loaded += (_, _) =>
        {
            (primary ?? (row.Children.Count > 0 ? row.Children[0] as Button : null))?.Focus();
        };
    }
}
