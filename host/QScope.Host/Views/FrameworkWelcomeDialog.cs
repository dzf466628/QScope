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
/// 启动后（更新检测完成）弹一次的「现在支持哪些框架、还能下载哪些」欢迎窗，固定 560×350。
///
/// 为什么不做成首启专有：真正的信息增量发生在**加了新框架之后**——用户升级完最想知道
/// 的是「这次多了什么」。所以判据不是"第一次运行"，而是"没勾过不再提示"。
///
/// 远端列表异步拉：网络慢/不通时窗口先出来，本地几个框架立刻可见，
/// 拉不到就只在列表尾巴留一句提示，不弹错误框、不阻塞启动。
/// </summary>
public static class FrameworkWelcomeDialog
{
    public static void Show(Window? owner, AppSettings settings)
    {
        var list = new StackPanel();

        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 2, 0, 8),
        };

        var body = new Grid();
        for (int i = 0; i < 4; i++)
            body.RowDefinitions.Add(new RowDefinition
            {
                Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
            });

        var intro = new TextBlock
        {
            Text = "每个框架是一个独立功能包，装好就能直接在首页添加对应工程。",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        Grid.SetRow(intro, 0);
        body.Children.Add(intro);

        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);

        var dontAsk = new CheckBox
        {
            Content = "下次不再弹出",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
            IsChecked = false,
        };
        Grid.SetRow(dontAsk, 2);
        body.Children.Add(dontAsk);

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
        Grid.SetRow(buttons, 3);
        body.Children.Add(buttons);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 560, body);
        self = win;

        // ModalShell 默认按内容定高；这个窗要固定 560×350，所以改成手动尺寸。
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 350;

        win.Loaded += async (_, _) => await FillAsync(list);
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>先列本地已装，再异步补远端可下载。任何失败都降级成一行提示。</summary>
    private static async Task FillAsync(StackPanel list)
    {
        list.Children.Clear();

        var installed = ArchitectureRegistry.Entries;
        list.Children.Add(Section("已安装"));
        if (installed.Count == 0)
            list.Children.Add(Hint("还没有安装任何功能包，可点下方「打开支持的架构」安装。"));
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
                ? "网络不可用，暂时拿不到可下载列表。"
                : "没有新的框架可下载。"));
        foreach (var p in downloadable)
            list.Children.Add(Row(ShortName(p.Id), p.Version, false));
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 8, 0, 4),
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.75,
        Margin = new Thickness(0, 0, 0, 2),
    };

    private static Border Row(string name, string version, bool installed)
    {
        var line = new DockPanel { LastChildFill = true };

        var state = new TextBlock
        {
            Text = installed ? "已安装" : "可下载",
            Foreground = installed
                ? ModalShell.Res("OkBrush", "#4ADE80")
                : ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        DockPanel.SetDock(state, Dock.Right);
        line.Children.Add(state);

        var title = new TextBlock
        {
            Text = $"{name}  {version}",
            Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        line.Children.Add(title);

        return new Border
        {
            Background = ModalShell.Res("PanelBrush", "#26262C"),
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 7, 10, 7),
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
