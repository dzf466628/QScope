// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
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
        new("qscope.arch.html", "Web", "#C2410C", "HTML / CSS 页面"),
        new("qscope.arch.pyqt", "PyQt", "#3776AB", "Python + Qt 窗口"),
        new("qscope.arch.wpf", "WPF", "#512BD4", "C# + XAML 桌面"),
        new("qscope.arch.android", "Android", "#2E7D32", "真机布局 XML"),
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
        var cardRefs = new Dictionary<string, (Border? Download, TextBlock? Label, TextBlock Version, TextBlock Status)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Frameworks.Length; i++)
        {
            var fw = Frameworks[i];
            var card = FrameworkCard(fw, out var download, out var downloadLabel, out var versionLabel, out var status);
            Grid.SetColumn(card, i);
            cards.Children.Add(card);
            cardRefs[fw.Id] = (download, downloadLabel, versionLabel, status);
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
    private static Border FrameworkCard(Framework fw, out Border? download, out TextBlock? downloadLabel, out TextBlock versionLabel, out TextBlock status)
    {
        // 名称/版本贴顶，状态与下载按钮贴底——卡片中间留白，视觉更稳
        var inner = new DockPanel { LastChildFill = false };
        var top = new StackPanel();
        var bottom = new StackPanel();

        var accent = (Color)ColorConverter.ConvertFromString(fw.Accent);
        var accentBright = Color.FromRgb(
            (byte)Math.Min(255, accent.R * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.G * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.B * 0.55 + 255 * 0.45));
        // 名称行：品牌色圆点做标记，文字用标准白色——彩底染色的问题就是从这里消失的
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(accentBright),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, Design.SpaceS, 0),
        });
        nameLine.Children.Add(new TextBlock
        {
            Text = fw.Name,
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        top.Children.Add(nameLine);
        var versionText = new TextBlock
        {
            Text = "—",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Margin = new Thickness(0, 2, 0, 0),
        };
        versionLabel = versionText;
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
            Foreground = new SolidColorBrush(accentBright),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, Design.SpaceL, 0, 0),
        };
        bottom.Children.Add(status);

        // 自绘按钮：Button 会被 App 级样式接管（默认 chrome 就是那坨浅蓝），
        // Border + 文字自己画，悬停变实底，外观完全可控
        var accentColor = accentBright;
        downloadLabel = new TextBlock
        {
            Text = "下载",
            Foreground = new SolidColorBrush(accentColor),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
        };
        download = new Border
        {
            Child = downloadLabel,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, Design.SpaceL, 0, 0),
            Padding = new Thickness(Design.SpaceL, 5, Design.SpaceL, 5),
            CornerRadius = new CornerRadius(Design.RadiusS),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(accentColor),
            Background = new SolidColorBrush(Color.FromArgb(32, accentColor.R, accentColor.G, accentColor.B)),
            Cursor = System.Windows.Input.Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        // out 参数不能进 lambda，先落到局部变量
        var buttonRef = download;
        var normalBg = buttonRef.Background;
        var hoverBg = new SolidColorBrush(Color.FromArgb(70, accentColor.R, accentColor.G, accentColor.B));
        buttonRef.MouseEnter += (_, _) => buttonRef.Background = hoverBg;
        buttonRef.MouseLeave += (_, _) => buttonRef.Background = normalBg;
        bottom.Children.Add(download);
        DockPanel.SetDock(bottom, Dock.Bottom);
        inner.Children.Add(bottom);

        // 卡片底色回到深色面板，框架色改由「圆点 + 边框 + 按钮」表达——
        // 文字在深色底上才是干净的白，不会被彩底染色
        var panel = new Border
        {
            CornerRadius = new CornerRadius(Design.RadiusL),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceL),
            Child = inner,
        };
        // ---- hover 动效：上浮 3px + 边框/底色变亮 + 品牌色微光晕（160ms 缓动） ----
        var rise = new TranslateTransform(0, 0);
        panel.RenderTransform = rise;
        var borderNormal = panel.BorderBrush;
        var borderHover = new SolidColorBrush(Color.FromArgb(215, accent.R, accent.G, accent.B));
        var bgNormal = panel.Background;
        var bgHover = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
        var glow = new DropShadowEffect { Color = accent, BlurRadius = 24, ShadowDepth = 0, Opacity = 0 };
        panel.Effect = glow;

        void AnimateHover(double y, double glowOpacity, Brush border, Brush bg)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            rise.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(y, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            glow.BeginAnimation(DropShadowEffect.OpacityProperty,
                new DoubleAnimation(glowOpacity, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            panel.BorderBrush = border;
            panel.Background = bg;
        }

        panel.MouseEnter += (_, _) => AnimateHover(-3, 0.38, borderHover, bgHover);
        panel.MouseLeave += (_, _) => AnimateHover(0, 0, borderNormal, bgNormal);

        return new Border { Child = panel, Margin = new Thickness(Design.SpaceXs, 0, Design.SpaceXs, 0) };
    }

    /// <summary>
    /// 拉取安装状态与远端列表，填四张卡。
    /// 已装的显示版本 + 「✓ 已安装」；没装的如果远端有就显示下载按钮（点了就地安装）。
    /// </summary>
    private static async Task FillAsync(Dictionary<string, (Border? Download, TextBlock? Label, TextBlock Version, TextBlock Status)> refs)
    {
        var installed = ArchitectureRegistry.Entries
            .ToDictionary(e => e.Descriptor.Manifest.Id, e => e.Descriptor.Manifest, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端拿不到不影响本地信息 */ }

        foreach (var fw in Frameworks)
        {
            if (!refs.TryGetValue(fw.Id, out var ui)) continue;
            var (download, downloadLabel, versionLabel, status) = ui;

            if (installed.TryGetValue(fw.Id, out var manifest))
            {
                if (versionLabel != null) versionLabel.Text = manifest.Version;
                status.Text = "✓ 已安装";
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
            if (download == null || downloadLabel == null) continue;

            download.Visibility = Visibility.Visible;
            var target = download;
            var label = downloadLabel;
            var statusText = status;
            var verLabel = versionLabel;
            bool busy = false;
            void SetBusyState(bool value)
            {
                busy = value;
                target.Cursor = value ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Hand;
                target.Opacity = value ? 0.6 : 1.0;
            }
            target.MouseLeftButtonUp += async (_, _) =>
            {
                if (busy) return;
                SetBusyState(true);
                label.Text = "下载中…";
                try
                {
                    string path = await PackUpdates.DownloadAsync(pack);
                    label.Text = "安装中…";
                    var r = ArchitectureInstaller.Install(
                        path,
                        ArchitecturePackageScanner.DefaultPluginsRoot,
                        ArchitectureApi.Version,
                        ArchitectureRegistry.ShellVersion);
                    if (!r.Ok)
                    {
                        label.Text = "重试";
                        SetBusyState(false);
                        statusText.Text = r.Message;
                        statusText.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                        statusText.Visibility = Visibility.Visible;
                        return;
                    }
                    ArchitectureRegistry.Reload();
                    target.Visibility = Visibility.Collapsed;
                    statusText.Text = "✓ 已安装（重启后生效）";
                    statusText.Visibility = Visibility.Visible;
                    if (verLabel != null) verLabel.Text = pack.Version;
                }
                catch (Exception ex)
                {
                    label.Text = "重试";
                    SetBusyState(false);
                    statusText.Text = "下载失败：" + ex.Message;
                    statusText.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                    statusText.Visibility = Visibility.Visible;
                }
            };
        }
    }
}
