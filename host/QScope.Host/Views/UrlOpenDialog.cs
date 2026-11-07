// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// 「按网址打开」输入窗：让用户填一个 dev server / 页面的 http(s) 地址。
///
/// 用自绘弹窗而不是系统输入框，理由与全项目一致：深色界面里弹一个白色系统框
/// 既突兀，也没法写清楚"这是只读会话"这件事。地址这里只做最低限度的校验
/// （协议必须是 http/https），剩下交给 WebView2——它会给出真实的加载错误，
/// 比我们在输入框上瞎猜有用。
/// </summary>
internal static class UrlOpenDialog
{
    /// <summary>
    /// 返回 (地址, 本地源码目录)。取消返回 null。
    /// 目录是**可选**的映射目录：填了就升级为"映射会话"——改动回写到该目录
    /// （OPT-052）；留空保持只读会话。
    /// </summary>
    public static (string Url, string? LocalDir)? Show(Window? owner)
    {
        var dim = (Brush)Application.Current.FindResource("TextDimBrush");
        var text = (Brush)Application.Current.FindResource("TextBrush");

        var body = new StackPanel { Width = 480 };
        body.Children.Add(new TextBlock
        {
            Text = "填 dev server 或任意页面的地址（http / https）。打开后控件树、属性面板、"
                 + "实时改、拾取都和目录工程一样。"
                 + "如果页面对应的源码就在本地（静态站 / 传统多页工程），"
                 + "填上下方目录即可启用源码回写；留空则是只读会话。",
            Foreground = dim,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });

        body.Children.Add(ModalShell.Section("地址"));
        var input = new TextBox
        {
            Text = "http://localhost:5173",
            Padding = new Thickness(7, 5, 7, 5),
            FontSize = 13,
            Foreground = text,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
        };
        body.Children.Add(input);

        body.Children.Add(ModalShell.Section("本地源码目录（可选，启用源码回写）"));
        var dirRow = new System.Windows.Controls.Grid();
        dirRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
        var dirInput = new TextBox
        {
            Padding = new Thickness(7, 5, 7, 5),
            FontSize = 12.5,
            Foreground = text,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
        };
        System.Windows.Controls.Grid.SetColumn(dirInput, 0);
        dirRow.Children.Add(dirInput);
        // 与窗口其它按钮同一套深色 Btn 样式：默认 WPF 按钮在深色弹窗里是突兀的浅灰块
        var browse = new System.Windows.Controls.Button
        {
            Content = "浏览…",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 72,
            FocusVisualStyle = null,
        };
        if (ModalShell.StyleOrNull("Btn") is { } btnStyle)
        {
            browse.Style = btnStyle;
            browse.Foreground = ModalShell.Res("TextBrush", "#FFFFFF");
        }
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择本地源码目录" };
            if (dlg.ShowDialog(owner) == true)
                dirInput.Text = dlg.FolderName;
        };
        System.Windows.Controls.Grid.SetColumn(browse, 1);
        dirRow.Children.Add(browse);
        body.Children.Add(dirRow);

        var hint = new TextBlock
        {
            Text = "常见：Vite 5173 / Next 3000 / Vue CLI 8080 / 静态服务 8000",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        body.Children.Add(hint);

        string? result = null;
        string? localDir = null;
        var panel = new StackPanel();

        void Accept()
        {
            var url = (input.Text ?? "").Trim();
            if (url.Length == 0) return;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = "http://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != "https"))
            {
                hint.Text = "地址看起来不对：需要 http:// 或 https:// 开头的完整地址。";
                hint.Foreground = (Brush)Application.Current.FindResource("WarnBrush");
                return;
            }
            result = url;
            localDir = (dirInput.Text ?? "").Trim();
            Close(panel);
        }

        panel.Children.Add(body);
        panel.Children.Add(ModalShell.Buttons(
            ("打开", true, Accept),
            ("取消", false, () => Close(panel))));

        // 回车直接开：地址输入框里回车＝提交，是所有人都有的肌肉记忆
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
        };

        var win = ModalShell.Create(owner, "按网址打开", 520, panel);
        input.Focus();
        input.SelectAll();
        win.ShowDialog();
        return result == null ? null : (result, localDir);
    }

    private static void Close(DependencyObject node)
    {
        if (Window.GetWindow(node) is { } w) w.Close();
    }
}
