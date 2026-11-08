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
/// 启动后弹一次的「现在支持哪些框架、还能下载哪些」欢迎窗，固定 560×350。
///
/// 版式（全部数值出自 <see cref="Design"/>，规范见 docs/design-system.md）：
/// 背景图 + 黑色遮罩压底；左栏品牌（logo 96 + Display 字号名），右栏圆角容器（RadiusL）
/// 内竖排列出各框架与状态标签；footer 独立一行，列表只在容器内部滚，永不遮挡按钮。
///
/// 远端列表异步拉：网络慢/不通时窗口先出来，本地几个框架立刻可见，
/// 拉不到就只在列表尾留一句提示，不弹错误框、不阻塞启动。
/// </summary>
public static class FrameworkWelcomeDialog
{
    public static void Show(Window? owner, AppSettings settings)
    {
        // ---- 左右两栏 ----
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(192) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brand = BrandPanel();
        Grid.SetColumn(brand, 0);
        body.Children.Add(brand);

        // 右栏：圆角容器包住列表。超出只在容器内部滚，footer 永远独立可见。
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
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(Design.SpaceM),
            Margin = new Thickness(Design.SpaceL, 0, 0, 0),
            // 必须给上限：外层是 ScrollViewer，会给内容「无限高」，Star 行等于失效——
            // 列表一长就把 footer 顶出视口（第一版实测如此）。上限 = 350 - 标题区 42
            // - 底部留白 20 - footer 约 54，再留点余量。
            MaxHeight = 226,
        };
        Grid.SetColumn(listHost, 1);
        body.Children.Add(listHost);

        // ---- footer：勾选框 + 主按钮，跨两栏 ----
        var footer = new Grid { Margin = new Thickness(0, Design.SpaceM, 0, 0) };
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

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 560, root);
        self = win;

        // ModalShell 默认按内容定高；这个窗固定 560×350（用户指定），所以改手动尺寸
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 350;

        ApplyBackdrop(win);

        win.Loaded += async (_, _) => await FillAsync(list);
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>
    /// 背景图铺满外框 + 半透明黑遮罩。图右上角偏亮，不压遮罩白字会糊在光晕上。
    /// 图片加载失败就保持纯色底并记日志——一张背景图不能影响窗口可用性。
    /// </summary>
    private static void ApplyBackdrop(Window win)
    {
        try
        {
            if (win.Content is not Border frame) return;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/welcome-bg.jpg", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            frame.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };

            if (frame.Child is not UIElement inner) return;

            // 顺序有讲究：先把 inner 从 frame 断开，再往新层里 Add——
            // 带着旧逻辑父级 Add 会抛「已经是另一个元素的逻辑子元素」，
            // 表现就是背景图悄悄降级成纯色底（crash.log 里查到过）。
            frame.Child = null;

            // 圆角与外框一致，否则遮罩会画出方角
            var veil = new Border
            {
                CornerRadius = new CornerRadius(Design.RadiusM),
                Background = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)),
            };

            var layer = new Grid();
            layer.Children.Add(veil);
            layer.Children.Add(inner);
            frame.Child = layer;
        }
        catch (Exception ex)
        {
            AppLog.WarnOnce("welcome-bg", "欢迎窗背景图没加载上（保持纯色底）：" + ex.Message);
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
                Width = 96,
                Height = 96,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, Design.SpaceM),
                Clip = new RectangleGeometry(new Rect(0, 0, 96, 96), Design.RadiusXl, Design.RadiusXl),
            });
        }
        catch { /* 没有 logo 不影响窗口可用性 */ }

        panel.Children.Add(new TextBlock
        {
            Text = "QScope",
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = Design.FontDisplay,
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
        list.Children.Add(Section("已安装"));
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

        list.Children.Add(Section("还能下载"));
        if (downloadable.Count == 0)
            list.Children.Add(Hint(remote.Count == 0
                ? "网络不可用，暂无法获取可下载列表"
                : "没有新的框架可下载"));
        foreach (var p in downloadable)
            list.Children.Add(Row(ShortName(p.Id), p.Version, false));
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
        FontSize = Design.FontCaption,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.85,
        Margin = new Thickness(Design.SpaceXs, 0, 0, Design.SpaceS),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
        FontSize = Design.FontCaption,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.65,
        Margin = new Thickness(Design.SpaceXs, 0, 0, Design.SpaceS),
    };

    /// <summary>一行框架：名称 Body + 版本 Caption，右侧状态标签。分隔线由容器统一压底色。</summary>
    private static Border Row(string name, string version, bool installed)
    {
        var line = new DockPanel { LastChildFill = true };

        var tag = new Border
        {
            CornerRadius = new CornerRadius(Design.RadiusS),
            Padding = new Thickness(Design.SpaceS, 1, Design.SpaceS, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = installed
                ? Design.Res("OkBrush", Design.FallbackOk)
                : Design.Res("BorderBrush", Design.FallbackBorder),
        };
        tag.Child = new TextBlock
        {
            Text = installed ? "已安装" : "可下载",
            // 绿底用深字、灰底用浅字——统一白字会在浅绿上糊掉
            Foreground = installed ? Brushes.Black : Design.Res("TextBrush", Design.FallbackText),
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
        });
        text.Children.Add(new TextBlock
        {
            Text = version,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Opacity = 0.7,
        });
        line.Children.Add(text);

        return new Border
        {
            // 容器负责边界与底色，行自己只留一条淡淡的分隔线
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(Design.SpaceXs, Design.SpaceS, Design.SpaceXs, Design.SpaceS),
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
            _ => char.ToUpperInvariant(tail.FirstOrDefault()) + tail[1..],
        };
    }
}
