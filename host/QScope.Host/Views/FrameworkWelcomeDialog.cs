// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 启动后弹一次的「现在支持哪些框架、还能下载哪些」欢迎窗，固定 620×470。
///
/// 版式（数值全部出自 <see cref="Design"/>）：
/// 纯深色底（不再用背景图——噪点质感在深色 UI 里显脏，且与主题色打架）；
/// 左栏品牌（logo 88 + Display 20 字号名），右栏带分组标题的框架清单，
/// 状态用「描边小标签」而不是实色块——实色绿底在深色界面里像警示牌，太跳。
///
/// 列表只在容器内部滚，footer 永远独立可见；四个方面板最多十来行，实际不滚。
/// 远端列表异步拉：网络慢/不通时窗口先出来，本地几个框架立刻可见，拉不到就留一句提示。
/// </summary>
public static class FrameworkWelcomeDialog
{
    public static void Show(Window? owner, AppSettings settings)
    {
        // ---- 左右两栏 ----
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brand = BrandPanel();
        Grid.SetColumn(brand, 0);
        body.Children.Add(brand);

        // 右栏：说明行 + 圆角容器（容器内滚，footer 永远独立可见）
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var listHost = new Border
        {
            Child = scroll,
            CornerRadius = new CornerRadius(Design.RadiusL),
            Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceL),
            Margin = new Thickness(Design.SpaceL, 0, 0, 0),
            // 上限 = 470 - 标题区 42 - footer 约 58 - 上下留白 36，再留余量
            MaxHeight = 330,
        };
        Grid.SetColumn(listHost, 1);
        body.Children.Add(listHost);

        // ---- footer：勾选框 + 主按钮，跨两栏 ----
        var footer = new Grid { Margin = new Thickness(0, Design.SpaceL, 0, 0) };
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

        // 闭包持本窗引用：按钮在窗口创建前就要定义，按「活动窗口」关会误关主窗
        Window? self = null;
        var buttons = ModalShell.Buttons(("知道了", true, () => self?.Close()));
        buttons.Margin = new Thickness(0);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new Grid
        {
            // ModalShell 的滚动条约占 17px，而内容按扣除前的宽度测量——不补会顶到窗边
            Margin = new Thickness(0, 0, Design.SpaceL, 0),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 0);
        root.Children.Add(body);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 620, root);
        self = win;

        // 固定尺寸（不再是 560×350 的小窗：四个框架 + 两个分组塞不下，会被裁）
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 470;

        win.Loaded += async (_, _) => await FillAsync(list);
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>左栏品牌区：logo + 名字，整体居中。不放文案——左右分栏要一眼分工明确。</summary>
    private static UIElement BrandPanel()
    {
        var panel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        try
        {
            panel.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/QScope.png", UriKind.Absolute)),
                Width = 88,
                Height = 88,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, Design.SpaceM),
                Clip = new RectangleGeometry(new Rect(0, 0, 88, 88), Design.RadiusXl, Design.RadiusXl),
            });
        }
        catch { /* 没有 logo 不影响窗口可用性 */ }

        panel.Children.Add(new TextBlock
        {
            Text = "QScope",
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        return panel;
    }

    /// <summary>先列本地已装，再异步补远端可下载。任何失败都降级成一行提示。</summary>
    private static async Task FillAsync(StackPanel list)
    {
        list.Children.Clear();

        var installed = ArchitectureRegistry.Entries;
        list.Children.Add(Section("已安装", first: true));
        if (installed.Count == 0)
            list.Children.Add(Hint("还没有安装任何功能包"));
        foreach (var e in installed)
            list.Children.Add(Row(e.Descriptor.Manifest.Name, e.Descriptor.Manifest.Version, true));

        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端拿不到不影响本地信息 */ }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in installed) seen.Add(e.Descriptor.Manifest.Id);
        var downloadable = remote.Where(r => !seen.Contains(r.Id)).ToList();

        // 演示开关：QSCOPE_WELCOME_DEMO=1 时伪造两条可下载，用来看「可下载」标签的排版
        if (Environment.GetEnvironmentVariable("QSCOPE_WELCOME_DEMO") == "1")
        {
            downloadable = downloadable
                .Append(new RemotePack("qscope.arch.macos", "1.0.0", "qscope.arch.macos-1.0.0.qs", "demo"))
                .Append(new RemotePack("qscope.arch.linux", "1.0.2", "qscope.arch.linux-1.0.2.qs", "demo"))
                .Where(r => !seen.Contains(r.Id))
                .ToList();
        }

        list.Children.Add(Section("还能下载", first: downloadable.Count == 0));
        if (downloadable.Count == 0)
            list.Children.Add(Hint(remote.Count == 0
                ? "网络不可用，暂无法获取可下载列表"
                : "没有新的框架可下载"));
        foreach (var p in downloadable)
            list.Children.Add(Row(ShortName(p.Id), p.Version, false));
    }

    /// <summary>分组标题。非首个分组上方留 24px：分组靠间距分隔，不靠横线。</summary>
    private static TextBlock Section(string text, bool first) => new()
    {
        Text = text,
        Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
        FontSize = Design.FontCaption,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.8,
        Margin = new Thickness(Design.SpaceXs, first ? 0 : Design.SpaceXl, 0, Design.SpaceS),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
        FontSize = Design.FontCaption,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.6,
        Margin = new Thickness(Design.SpaceXs, 0, 0, Design.SpaceS),
    };

    /// <summary>
    /// 一行框架：左侧名称 + 版本，右侧描边标签。
    /// 行间不加分隔线——深色界面里十几条横线会碎成一片；行高与间距本身就分组。
    /// </summary>
    private static Border Row(string name, string version, bool installed)
    {
        var line = new DockPanel { LastChildFill = true };

        // 描边标签：深色界面上比实色块克制（实色绿底像警示牌）
        var tag = new Border
        {
            CornerRadius = new CornerRadius(Design.RadiusS),
            Padding = new Thickness(Design.SpaceS, 2, Design.SpaceS, 2),
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            BorderBrush = installed
                ? Design.Res("OkBrush", Design.FallbackOk)
                : Design.Res("AccentBrush", "#FF3D6E"),
            Background = Brushes.Transparent,
        };
        tag.Child = new TextBlock
        {
            Text = installed ? "已安装" : "可下载",
            Foreground = installed
                ? Design.Res("OkBrush", Design.FallbackOk)
                : Design.Res("AccentBrush", "#FF3D6E"),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
        };
        DockPanel.SetDock(tag, Dock.Right);
        line.Children.Add(tag);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = Design.FontBody,
            FontWeight = FontWeights.SemiBold,
        });
        text.Children.Add(new TextBlock
        {
            Text = version,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Opacity = 0.6,
        });
        line.Children.Add(text);

        return new Border
        {
            Padding = new Thickness(Design.SpaceXs, Design.SpaceM - 2, Design.SpaceXs, Design.SpaceM - 2),
            Child = line,
        };
    }

    /// <summary>从包 id 取显示短名；与「支持的架构」窗口保持同一套叫法。</summary>
    private static string ShortName(string id)
    {
        string tail = id.StartsWith("qscope.arch.", StringComparison.OrdinalIgnoreCase)
            ? id["qscope.arch.".Length..]
            : id;
        return tail.ToLowerInvariant() switch
        {
            "html" => "Web",
            "pyqt" => "PyQt",
            "wpf" => "WPF",
            "android" => "Android",
            _ => char.ToUpperInvariant(tail.FirstOrDefault()) + tail[1..],
        };
    }
}
