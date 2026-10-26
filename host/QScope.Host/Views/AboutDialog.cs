using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QScope.Host.Views;

/// <summary>
/// 关于窗口。结构照 dudu-craft 的 about_dialog 口径来：
/// 图标 + 名称 + 版本胶囊 → 一句话说清这软件干什么 → 许可 → 运行环境/第三方组件 → 联系方式。
///
/// 版本号从程序集读，不在这里写死：写死的那一刻就开始和 csproj 的 &lt;Version&gt; 分叉了。
/// </summary>
public static class AboutDialog
{
    public static void Show(Window? owner) => Build(owner).ShowDialog();

    /// <summary>
    /// 只构建窗口、不显示：给离屏渲染验证用（ui-smoke 会把每个窗口
    /// 渲成图片自查，避免又出现"看着没问题其实排版崩了"）。
    /// </summary>
    public static Window Build(Window? owner)
    {
        var body = new StackPanel { Width = 460 };

        body.Children.Add(Header());
        body.Children.Add(new TextBlock
        {
            Text = "看得见、改得动、能回写源码的界面探测器。",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12.5,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });

        body.Children.Add(ModalShell.Divider());

        body.Children.Add(ModalShell.Row("许可证", "GNU General Public License v3.0 or later"));
        body.Children.Add(ModalShell.Row("运行环境", ".NET 8 Desktop Runtime"));
        body.Children.Add(ModalShell.Row("被探测端", "Python 3.10+ 与 PyQt6（装在目标工程里，不需要装进本工具）"));
        body.Children.Add(ModalShell.Row("网页模式", "Microsoft Edge WebView2 Runtime（Win10/11 通常已自带）"));

        body.Children.Add(ModalShell.Section("第三方组件"));
        // 照 skill 的 about 口径：• 名称 — 许可证 — 作者
        var dimBrush = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var textBrush = ModalShell.Res("TextBrush", "#FFFFFF");
        foreach (var (name, lic, author) in new[]
        {
            ("WebView2", "Edge WebView2 SDK", "Microsoft"),
            (".NET 8 / WPF", "MIT License", ".NET Foundation"),
            ("探针", "纯 Python 标准库", "无第三方依赖"),
        })
        {
            body.Children.Add(new TextBlock
            {
                Margin = new Thickness(12, 0, 0, 2),
                TextWrapping = TextWrapping.Wrap,
                Inlines =
                {
                    new Run("• ") { Foreground = dimBrush },
                    new Run(name) { FontWeight = FontWeights.SemiBold, Foreground = textBrush },
                    new Run(" — " + lic + " — " + author) { Foreground = dimBrush },
                },
            });
        }

        body.Children.Add(ModalShell.Section("联系"));
        var links = new TextBlock { FontSize = 12 };
        links.Inlines.Add(new Run("官网 "));
        var link = new System.Windows.Documents.Hyperlink(new Run("duadu.cc"))
        {
            Foreground = ModalShell.Res("AccentLightBrush", "#FF7A9A"),
            NavigateUri = new Uri("https://duadu.cc"),
        };
        link.RequestNavigate += (_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.ToString()) { UseShellExecute = true }); }
            catch { /* 打不开就静默，别为官网链接崩了界面 */ }
        };
        links.Inlines.Add(link);
        links.Inlines.Add(new Run("  ·  版权所有 (C) 2026 dudu") { Foreground = dimBrush });
        body.Children.Add(links);

        body.Children.Add(ModalShell.Buttons(("关闭", true, () => CloseCurrent(body))));

        var win = ModalShell.Create(owner, "关于 QScope", 520, body);
        return win;
    }

    /// <summary>图标 + 名称 + 版本胶囊。</summary>
    private static FrameworkElement Header()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };

        var icon = TryLoadIcon();
        if (icon != null)
        {
            row.Children.Add(new Image
            {
                Source = icon,
                Width = 40,
                Height = 40,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock
        {
            Text = "QScope",
            Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        nameRow.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xEE, 0x33, 0x5E)),
            BorderBrush = ModalShell.Res("AccentBrush", "#EE335E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1, 7, 1),
            Margin = new Thickness(9, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "v" + VersionText(),
                Foreground = ModalShell.Res("AccentLightBrush", "#FF7A9A"),
                FontSize = 10.5,
            },
        });
        textCol.Children.Add(nameRow);
        textCol.Children.Add(new TextBlock
        {
            Text = "桌面程序 / 网页工程的界面探测器",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 11.5,
            Margin = new Thickness(0, 3, 0, 0),
        });
        row.Children.Add(textCol);
        return row;
    }

    /// <summary>版本号唯一来源：csproj 的 &lt;Version&gt;（编进程序集）。</summary>
    private static string VersionText()
    {
        try
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            if (v == null) return "0.0.0";
            // 统一显示三段（1.0.0），别让 Build=0 时退化成 "1.0"——版本号是用户报障时唯一的核对依据
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch { return "0.0.0"; }
    }

    private static ImageSource? TryLoadIcon()
    {
        try
        {
            return new BitmapImage(new Uri("pack://application:,,,/Assets/QScope.png", UriKind.Absolute));
        }
        catch { return null; }
    }

    private static void CloseCurrent(DependencyObject node)
    {
        if (Window.GetWindow(node) is { } w) w.Close();
    }
}
