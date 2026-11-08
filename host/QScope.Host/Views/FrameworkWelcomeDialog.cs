// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 启动后弹一次的「现在支持哪些框架」欢迎窗，720×430，横向四卡。
///
/// 版式：顶部标题 + 一行说明；中间四张等宽卡片（卡片顶一条 3px 类型色条，
/// 名称/版本/状态竖排）；底部勾选与主按钮。
/// 未安装的卡片带「下载」按钮——点了就下载并安装，完成就地变「已安装」，
/// 和「支持的架构」窗口走同一套 PackUpdates + ArchitectureInstaller 流程。
///
/// 四张卡是固定骨架（Web/PyQt/WPF/Android），按安装状态填内容：
/// 布局不随网络/安装状态抖动，用户每次看到的都是同样的四格。
/// </summary>
public static class FrameworkWelcomeDialog
{
    private sealed record Framework(string Id, string Name, string Accent, string Desc);

    private static readonly Framework[] Frameworks =
    {
        new("qscope.arch.html", "Web", "#5AC8FA", "HTML / CSS 页面"),
        new("qscope.arch.pyqt", "PyQt", "#3DD68C", "Python + Qt 窗口"),
        new("qscope.arch.wpf", "WPF", "#B9A6FF", "C# + XAML 桌面"),
        new("qscope.arch.android", "Android", "#7ED321", "真机布局 XML"),
    };

    public static void Show(Window? owner, AppSettings settings)
    {
        // ---- 顶部标题区 ----
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, Design.SpaceXl) };
        header.Children.Add(new TextBlock
        {
            Text = "现在支持 4 种框架",
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 20,
            FontWeight = FontWeights.Bold,
        });
        header.Children.Add(new TextBlock
        {
            Text = "装好的立刻能用；没装的一点就下，重启后在「支持的架构」里可见。",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontBody,
            Margin = new Thickness(0, Design.SpaceXs, 0, 0),
        });

        // ---- 四卡区（固定骨架，四列等宽） ----
        var cards = new Grid();
        for (int i = 0; i < Frameworks.Length; i++)
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cardRefs = new Dictionary<string, (Button? Download, TextBlock Status)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Frameworks.Length; i++)
        {
            var fw = Frameworks[i];
            var card = FrameworkCard(fw, out var download, out var status);
            Grid.SetColumn(card, i);
            cards.Children.Add(card);
            cardRefs[fw.Id] = (download, status);
        }

        // ---- footer ----
        var footer = new Grid { Margin = new Thickness(0, Design.SpaceXl, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dontAsk = new CheckBox
        {
            Content = "下次不再弹出",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dontAsk, 0);
        footer.Children.Add(dontAsk);

        Window? self = null;
        var buttons = ModalShell.Buttons(("知道了", true, () => self?.Close()));
        buttons.Margin = new Thickness(0);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new Grid { Margin = new Thickness(0, 0, Design.SpaceL, 0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        root.Children.Add(header);
        Grid.SetRow(cards, 1);
        root.Children.Add(cards);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 720, root);
        self = win;
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 430;

        win.Loaded += async (_, _) => await FillAsync(cardRefs);
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>一张框架卡：顶部类型色条 + 名称/版本 + 状态区（已安装文字或下载按钮）。</summary>
    private static Border FrameworkCard(Framework fw, out Button? download, out TextBlock status)
    {
        // 名称/版本贴顶，状态与下载按钮贴底——卡片中间留白，视觉更稳
        var inner = new DockPanel { LastChildFill = false };
        var top = new StackPanel();
        var bottom = new StackPanel();

        top.Children.Add(new TextBlock
        {
            Text = fw.Name,
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 15,
            FontWeight = FontWeights.Bold,
        });
        var versionText = new TextBlock
        {
            Text = "—",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Margin = new Thickness(0, 2, 0, 0),
        };
        top.Children.Add(versionText);
        top.Children.Add(new TextBlock
        {
            Text = fw.Desc,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, Design.SpaceS, 0, 0),
        });
        DockPanel.SetDock(top, Dock.Top);
        inner.Children.Add(top);

        // 状态区：已安装 → 绿色小字；未安装 → 描边下载按钮。用名字把引用带出去
        status = new TextBlock
        {
            Text = "",
            Foreground = Design.Res("OkBrush", Design.FallbackOk),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, Design.SpaceL, 0, 0),
        };
        bottom.Children.Add(status);

        download = new Button
        {
            Content = "下载",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, Design.SpaceL, 0, 0),
            Padding = new Thickness(Design.SpaceL, 4, Design.SpaceL, 4),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x6E)),
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x3D, 0x6E)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Tag = versionText,
        };
        bottom.Children.Add(download);
        DockPanel.SetDock(bottom, Dock.Bottom);
        inner.Children.Add(bottom);

        // 卡片：面板底 + 顶部 3px 类型色条（叠层实现，比整体描边更利落）
        var accentBar = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(Design.RadiusL, Design.RadiusL, 0, 0),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fw.Accent)),
            VerticalAlignment = VerticalAlignment.Top,
        };

        var panel = new Border
        {
            CornerRadius = new CornerRadius(Design.RadiusL),
            Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceL, Design.SpaceL + 3, Design.SpaceL, Design.SpaceL),
            Child = inner,
        };

        var layered = new Grid();
        layered.Children.Add(panel);
        layered.Children.Add(accentBar);
        return new Border { Child = layered, Margin = new Thickness(Design.SpaceXs, 0, Design.SpaceXs, 0) };
    }

    /// <summary>
    /// 拉取安装状态与远端列表，填四张卡。
    /// 已装的显示版本 + 「✓ 已安装」；没装的如果远端有就显示下载按钮（点了就地安装）。
    /// </summary>
    private static async Task FillAsync(Dictionary<string, (Button? Download, TextBlock Status)> refs)
    {
        var installed = ArchitectureRegistry.Entries
            .ToDictionary(e => e.Descriptor.Manifest.Id, e => e.Descriptor.Manifest, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端拿不到不影响本地信息 */ }

        foreach (var fw in Frameworks)
        {
            if (!refs.TryGetValue(fw.Id, out var ui)) continue;
            var (download, status) = ui;
            var versionLabel = download?.Tag as TextBlock;

            if (installed.TryGetValue(fw.Id, out var manifest))
            {
                if (versionLabel != null) versionLabel.Text = manifest.Version;
                status.Text = "✓ 已安装";
                status.Foreground = Design.Res("OkBrush", Design.FallbackOk);
                status.Visibility = Visibility.Visible;
                if (download != null) download.Visibility = Visibility.Collapsed;
                continue;
            }

            var pack = remote.FirstOrDefault(r => string.Equals(r.Id, fw.Id, StringComparison.OrdinalIgnoreCase));
            if (pack == null)
            {
                status.Text = "未安装";
                status.Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim);
                status.Visibility = Visibility.Visible;
                continue;
            }

            if (versionLabel != null) versionLabel.Text = pack.Version;
            status.Visibility = Visibility.Collapsed;
            if (download == null) continue;

            download.Visibility = Visibility.Visible;
            var target = download;
            var statusText = status;
            var verLabel = versionLabel;
            target.Click += async (_, _) =>
            {
                target.IsEnabled = false;
                target.Content = "下载中…";
                try
                {
                    string path = await PackUpdates.DownloadAsync(pack);
                    target.Content = "安装中…";
                    var r = ArchitectureInstaller.Install(
                        path,
                        ArchitecturePackageScanner.DefaultPluginsRoot,
                        ArchitectureApi.Version,
                        ArchitectureRegistry.ShellVersion);
                    if (!r.Ok)
                    {
                        target.Content = "重试";
                        target.IsEnabled = true;
                        statusText.Text = r.Message;
                        statusText.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                        statusText.Visibility = Visibility.Visible;
                        return;
                    }
                    ArchitectureRegistry.Reload();
                    target.Visibility = Visibility.Collapsed;
                    statusText.Text = "✓ 已安装（重启后生效）";
                    statusText.Foreground = Design.Res("OkBrush", Design.FallbackOk);
                    statusText.Visibility = Visibility.Visible;
                    if (verLabel != null) verLabel.Text = pack.Version;
                }
                catch (Exception ex)
                {
                    target.Content = "重试";
                    target.IsEnabled = true;
                    statusText.Text = "下载失败：" + ex.Message;
                    statusText.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                    statusText.Visibility = Visibility.Visible;
                }
            };
        }
    }
}
