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
/// 启动后（更新检测完成）弹一次的「现在支持哪些框架、还能下载哪些」欢迎窗，固定 560×350。
///
/// 版式：整窗铺一张深色渐变背景图，左侧放 logo 与标语，右侧竖排列出各框架与状态标签。
/// 背景图上层压一层半透明黑——图右上角本身就偏亮，不压的话白字会糊在光晕上。
///
/// 为什么不设成首启专有：真正的信息增量发生在**加了新框架之后**——用户升级完最想知道
/// 的是「这次多了什么」。所以判据不是"第一次运行"，而是"没勾过不再提示"。
///
/// 远端列表异步拉：网络慢/不通时窗口先出来，本地几个框架立刻可见，
/// 拉不到就只在列表尾巴留一句提示，不弹错误框、不阻塞启动。
/// </summary>
public static class FrameworkWelcomeDialog
{
    public static void Show(Window? owner, AppSettings settings)
    {
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左：logo + 名称 + 一句定位语
        var brand = BrandPanel();
        Grid.SetColumn(brand, 0);
        body.Children.Add(brand);

        // 右：框架竖排列表
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // 右边留 8：Auto 滚动条出现时会占约 17px，不留的话卡片会被挤到窗口边上
            Margin = new Thickness(6, 0, 16, 0),
        };
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);

        // 底部：勾选框 + 按钮，跨两列
        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dontAsk = new CheckBox
        {
            Content = "下次不再弹出",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dontAsk, 0);
        footer.Children.Add(dontAsk);

        // 按钮顺序：次要动作在左、主按钮在右（与其它弹窗一致）。
        // 用闭包持有本窗引用，而不是按「当前活动窗口」去关——焦点若被主窗抢走，
        // 那样会把用户的主界面关掉。
        Window? self = null;
        var buttons = ModalShell.Buttons(
            ("打开支持的架构", false, () =>
            {
                self?.Close();
                try
                {
                    Telemetry.Track("欢迎窗打开架构窗口");
                    ArchitecturesDialog.Show(owner);
                }
                catch (Exception ex) { AppLog.WarnOnce("welcome-arch", ex.Message); }
            }),
            ("知道了", true, () => self?.Close()));
        buttons.Margin = new Thickness(0);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        // 右留 20：ModalShell 的滚动条会吃掉约 17px，而 body 是按扣除前的宽度测量的，
        // 不补这一下卡片会顶到窗口右边（截图里贴边就是这个原因）。
        var root = new Grid { Margin = new Thickness(0, 0, 20, 0) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(body, 0);
        root.Children.Add(body);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 560, root);
        self = win;

        // ModalShell 默认按内容定高；这个窗要固定 560×350，所以改成手动尺寸。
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
    /// 把 ModalShell 的外框背景换成背景图，并在图与内容之间压一层半透明黑。
    ///
    /// 图在 Resources 里；取不到（比如没进打包）就保持原样 —— 深色底本来就够用，
    /// 绝不能因为一张背景图让欢迎窗打不开。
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

            // 圆角要跟着外框走，否则遮罩会画出方角、压在圆角外面
            var veil = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)),
            };

            var layer = new Grid();
            layer.Children.Add(veil);
            layer.Children.Add(inner);

            frame.Child = null;
            frame.Child = layer;
        }
        catch (Exception ex)
        {
            AppLog.WarnOnce("welcome-bg", "欢迎窗背景图没加载上（保持纯色底）：" + ex.Message);
        }
    }

    private static UIElement BrandPanel()
    {
        var panel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };

        try
        {
            panel.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/QScope.png", UriKind.Absolute)),
                Width = 76,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 12),
                Clip = new RectangleGeometry(new Rect(0, 0, 76, 76), 16, 16),
            });
        }
        catch { /* 没有 logo 不影响窗口可用性 */ }

        panel.Children.Add(new TextBlock
        {
            Text = "QScope",
            Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 21,
            FontWeight = FontWeights.Bold,
        });

        panel.Children.Add(new TextBlock
        {
            Text = "指哪，修哪。",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 10),
        });

        panel.Children.Add(new TextBlock
        {
            Text = "每个框架是独立功能包\n装好就能直接打开对应工程",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 10.5,
            LineHeight = 16,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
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
        Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.85,
        Margin = new Thickness(2, 6, 0, 5),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.65,
        Margin = new Thickness(2, 0, 0, 2),
    };

    /// <summary>一行框架：名称 + 版本 + 状态标签。竖排展示，一行一个。</summary>
    private static Border Row(string name, string version, bool installed)
    {
        var line = new DockPanel { LastChildFill = true };

        var tag = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = installed
                ? ModalShell.Res("OkBrush", "#4ADE80")
                : ModalShell.Res("BorderBrush", "#45454F"),
        };
        tag.Child = new TextBlock
        {
            Text = installed ? "已安装" : "可下载",
            // 绿底用深字、灰底用浅字——统一白字会在浅绿上糊掉
            Foreground = installed ? Brushes.Black : ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
        };
        DockPanel.SetDock(tag, Dock.Right);
        line.Children.Add(tag);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 12.5,
        });
        text.Children.Add(new TextBlock
        {
            Text = version,
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 10,
            Opacity = 0.7,
        });
        line.Children.Add(text);

        return new Border
        {
            // 半透明白：压在背景图上能看出边界，又不至于糊成一块
            Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 0, 0, 5),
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
