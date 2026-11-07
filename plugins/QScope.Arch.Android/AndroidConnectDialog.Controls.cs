// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QScope.Arch.Android;

// AndroidConnectDialog 的控件工厂：按钮 / 输入框 / 带标签的输入框 / 可折叠分区。
//
// 拆出来的理由：主文件已经 900+ 行，而这几块是"纯样式构造"，和连接、抓取、
// 改属性的逻辑没有关系——放在一起时每次改逻辑都要从上千米的 Build 里找位置。
// 用 partial 而不是另起一个类：它们要读 ModalShell.Res 的主题资源，
// 也需要和主文件共享同一套视觉约定，分成两个类反而要把这些东西再传一遍。
public static partial class AndroidConnectDialog
{
    private static Button SmallButton(string text) => new()
    {
        Content = text,
        MinWidth = 76,
        Height = 28,
        Margin = new Thickness(0, 0, 8, 0),
        Padding = new Thickness(12, 3, 12, 3),
        Cursor = System.Windows.Input.Cursors.Hand,
        Style = Application.Current?.TryFindResource("Btn") as Style,
    };

    private static TextBox InputBox(string hint) => new()
    {
        MinWidth = 80,
        Height = 28,
        Padding = new Thickness(6, 3, 6, 3),
        // 输入框比面板再亮一档、边框也更明确：只靠 #26262C 在深色窗口里几乎看不出边界，
        // 用户会以为那里是空白区域而不是一个可以点进去的框。
        Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x38)),
        Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x66)),
        BorderThickness = new Thickness(1),
        ToolTip = hint,
        FontSize = 12,
    };

    private static FrameworkElement Labeled(string label, TextBox box, double width)
    {
        box.Width = width;
        var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            Margin = new Thickness(0, 0, 0, 3),
        });
        panel.Children.Add(box);
        return panel;
    }

    /// <summary>
    /// 可折叠分区：标题行点一下展开/收起，返回内容面板，往里加子元素即可。
    ///
    /// 为什么不用 WPF 自带的 Expander：默认模板是浅色 chrome，套在深色主题里
    /// 会露出一块白，还得去改 ControlTemplate。这个窗口本来就有 1200+ px 高，
    /// 折叠是为了让它短一点，不该为此再引入一个样式坑。
    /// 用 TextBlock 而不是 Button 做标题：没有按钮 chrome、不吃焦点、颜色直接可控。
    /// </summary>
    private static StackPanel Fold(StackPanel parent, string title, bool expanded)
    {
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var content = new StackPanel
        {
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 2),
        };
        var head = new TextBlock
        {
            Text = (expanded ? "▾  " : "▸  ") + title,
            Foreground = dim,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 12, 0, 4),
        };
        head.MouseLeftButtonUp += (_, _) =>
        {
            bool open = content.Visibility != Visibility.Visible;
            content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            head.Text = (open ? "▾  " : "▸  ") + title;
        };
        parent.Children.Add(head);
        parent.Children.Add(content);
        return content;
    }
}
