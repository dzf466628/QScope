// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 启动后弹一次的「现在支持哪些框架」欢迎窗，720×430，卡片横向排布。
///
/// 卡片集合动态生成：本地已安装 ∪ 远端可下载，新增框架包无需改这里；
/// 超过窗口宽度的部分靠**6px 极窄横向滚动条**或**按住卡片区拖动**平移（纵向禁滚）。
/// 状态每次打开自动检测：已装显示版本 + ✓，可下载给下载按钮（点了就地安装）。
///
/// 版式：顶部标题 + 一行说明；中间横排卡片（深色面板底 + 品牌色圆点/边框/按钮，
/// 文字标准白色）；底部勾选与主按钮。品牌色取自内置表，未登记的框架回落中性色。
/// </summary>
public static class FrameworkWelcomeDialog
{
    /// <summary>内置框架的展示信息：顺序、品牌色（与包清单 badgeColor 一致）、一句话描述。</summary>
    private sealed record Known(string Id, string Name, string Accent, string Desc, bool Builtin);

    private static readonly Known[] KnownFrameworks =
    {
        // Web 卡不放 desc：分支框架列表（HTML/React/Vue）就是它的技术栈说明，
        // 再编一句描述反而与其他卡的 desc 不对等。
        new("qscope.arch.html", "Web", "#C2410C", "", false),
        new("qscope.arch.pyqt", "PyQt", "#3776AB", "", false),
        new("qscope.arch.wpf", "WPF", "#512BD4", "C# + XAML 桌面", false),
        new("qscope.arch.android", "Android", "#2E7D32", "真机布局 XML", false),
        // 宿主内置框架：无独立包，识别/打开在 ShellFrameworks；BranchFrameworks 给分支
        new("qscope.arch.electron", "Electron", "#47848F", "JS/TS + Chromium", false),
        new("qscope.arch.tauri", "Tauri", "#FFC131", "Rust + 前端", false),
        new("qscope.arch.winforms", "WinForms", "#0078D4", "C# 经典窗体", false),
        new("qscope.arch.winui", "WinUI 3", "#5C2D91", "Windows App SDK（UIA 通道开发中）", false),
        new("qscope.arch.maui", ".NET MAUI", "#512BD4", "微软跨平台（UIA 通道开发中）", false),
    };

    /// <summary>未登记框架的回落色（中性灰紫）。</summary>
    private const string FallbackAccent = "#8E8EA0";

    /// <summary>拖拽卡片期间置位——下载按钮据此忽略同一次鼠标松开。</summary>
    private static bool DragMoved;

    public static void Show(Window? owner, AppSettings settings)
    {
        // ---- 顶部标题区 ----
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, Design.SpaceXl) };
        header.Children.Add(new TextBlock
        {
            Text = "现在支持的框架",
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

        // ---- 卡片区：分页视口（每页 4 张）+ 广告图式圆点指示 ----
        const int perPage = 4;
        var cardsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var slide = new TranslateTransform(0, 0);
        cardsPanel.RenderTransform = slide;
        var viewport = new Grid { ClipToBounds = true };
        viewport.Children.Add(cardsPanel);

        var dots = new List<Border>();
        var dotsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, Design.SpaceS, 0, 0),
        };
        int page = 0;
        int pageCount = 1;
        double pageWidthCache = 648;

        void GoPage(int target)
        {
            pageCount = Math.Max(1, Math.Min(3, (cardsPanel.Children.Count + perPage - 1) / perPage));
            page = Math.Clamp(target, 0, pageCount - 1);
            double pageWidth = pageWidthCache;
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(-page * pageWidth, TimeSpan.FromMilliseconds(280))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            // 只有一页就没必要显示点
            dotsRow.Visibility = pageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < dots.Count; i++)
            {
                dots[i].Visibility = i < pageCount ? Visibility.Visible : Visibility.Collapsed;
                dots[i].Background = new SolidColorBrush(
                    i == page ? Color.FromArgb(235, 255, 255, 255) : Color.FromArgb(70, 255, 255, 255));
                dots[i].Width = i == page ? 14 : 6;   // 当前页拉长成小胶囊，广告图常见
            }
        }

        // 三个点固定建好，页数不够时隐藏多余的
        for (int i = 0; i < 3; i++)
        {
            int index = i;
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                Margin = new Thickness(3, 0, 3, 0),
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
            };
            dot.MouseLeftButtonUp += (_, e) => { GoPage(index); e.Handled = true; };
            dots.Add(dot);
            dotsRow.Children.Add(dot);
        }

        // 卡宽按视口自适应：每页正好 4 张铺满（外层 Border 左右各 4px margin）
        void RelayoutCards()
        {
            double w = viewport.ActualWidth;
            if (w <= 0) return;
            double cardW = Math.Max(120, Math.Floor(w / perPage) - 8);
            foreach (var item in cardsPanel.Children)
                if (item is Border { Child: Border panel }) panel.Width = cardW;
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = -page * w;
            pageWidthCache = w;
        }

        viewport.SizeChanged += (_, _) => RelayoutCards();

        // ---- 滚轮切页 ----
        viewport.PreviewMouseWheel += (_, e) =>
        {
            if (pageCount <= 1) return;
            GoPage(e.Delta > 0 ? page - 1 : page + 1);
            e.Handled = true;
        };

        // ---- 按住拖动翻页：跟手移动，松手按位移决定翻页或回弹 ----
        Point? dragStart = null;
        double dragStartX = 0;
        bool dragging = false;
        viewport.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragStart = e.GetPosition(viewport);
            dragStartX = slide.X;
            dragging = false;
        };
        viewport.PreviewMouseMove += (_, e) =>
        {
            if (dragStart == null) return;
            double dx = e.GetPosition(viewport).X - dragStart.Value.X;
            if (!dragging && Math.Abs(dx) > 8)
            {
                dragging = true;
                DragMoved = true;
                viewport.Cursor = Cursors.SizeWE;
            }
            if (!dragging) return;
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = dragStartX + dx;
        };
        viewport.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (dragStart == null) return;
            double dx = e.GetPosition(viewport).X - dragStart.Value.X;
            dragStart = null;
            viewport.Cursor = Cursors.Arrow;
            if (!dragging)
            {
                DragMoved = false;
                return;
            }
            dragging = false;
            if (dx < -60) GoPage(page + 1);
            else if (dx > 60) GoPage(page - 1);
            else GoPage(page);   // 位移不够，弹回原页
            _ = viewport.Dispatcher.BeginInvoke(() => DragMoved = false);
        };

        var cardsArea = new Grid();
        cardsArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cardsArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(viewport, 0);
        cardsArea.Children.Add(viewport);
        Grid.SetRow(dotsRow, 1);
        cardsArea.Children.Add(dotsRow);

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
        Grid.SetRow(cardsArea, 1);
        root.Children.Add(cardsArea);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 720, root);
        self = win;
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 430;

        win.Loaded += async (_, _) =>
        {
            await FillAsync(cardsPanel);
            RelayoutCards();
            GoPage(0);
        };
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>
    /// 主框架卡下的分支/变体（竖排一行一个，含支持的版本号）。
    /// 版本范围与实现对应：React 18（_debugSource）/ 19（owner stack 反解）；
    /// Nuxt 3 底层即 Vite + Vue 3（同一 __vue_app__ 定位链路）；WPF 探针是
    /// net6.0-windows（目标须 .NET 6+）；安卓模式走 adb（真机与模拟器同通道）。
    /// </summary>
    private static readonly Dictionary<string, string[]> BranchFrameworks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["qscope.arch.html"] = new[] { "HTML 5", "React 18 / 19", "Vue 3", "Nuxt 3", "Vue 2" },
        ["qscope.arch.pyqt"] = new[] { "PyQt6", "PySide6" },
        ["qscope.arch.wpf"] = new[] { ".NET 6+" },
        ["qscope.arch.android"] = new[] { "adb 真机" },
        ["qscope.arch.electron"] = new[] { "Electron 20+", "Node 16+", "Chromium 渲染层" },
        ["qscope.arch.tauri"] = new[] { "Tauri 2", "WebView2", "Rust 1.77+" },
        ["qscope.arch.winforms"] = new[] { ".NET 6+", "Designer.cs 回写" },
        ["qscope.arch.winui"] = new[] { "WindowsAppSDK 1.4+", "UIA 通道开发中" },
        ["qscope.arch.maui"] = new[] { ".NET 8+ MAUI", "UIA 通道开发中" },
    };

    /// <summary>
    /// 自动检测：本地已安装 ∪ 远端可下载 → 动态生成卡片。
    /// 顺序：内置框架按登记顺序在前，其他按发现顺序排后面。
    /// </summary>
    private static async Task FillAsync(StackPanel cardsPanel)
    {
        var installed = ArchitectureRegistry.Entries
            .ToDictionary(e => e.Descriptor.Manifest.Id, e => e.Descriptor.Manifest, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端拿不到不影响本地信息 */ }

        var remoteById = remote
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var ids = new List<string>();
        foreach (var k in KnownFrameworks)
            if (k.Builtin || installed.ContainsKey(k.Id) || remoteById.ContainsKey(k.Id))
                ids.Add(k.Id);   // 内置框架常驻展示；包框架按安装/可下载出现
        foreach (var id in installed.Keys.Concat(remoteById.Keys))
            if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                ids.Add(id);

        // 演示开关：QSCOPE_WELCOME_DEMO=1 时追加两张假卡（验证滚动条/拖动样式用）
        if (Environment.GetEnvironmentVariable("QSCOPE_WELCOME_DEMO") == "1")
            for (int i = 1; i <= 8; i++) ids.Add("qscope.arch.demo" + i);

        cardsPanel.Children.Clear();
        foreach (var id in ids)
        {
            var known = Array.Find(KnownFrameworks, k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
            string name = known?.Name ?? (installed.TryGetValue(id, out var m) ? m.Name : ShortName(id));
            string accent = known?.Accent ?? FallbackAccent;
            string desc = known?.Desc ?? "扩展框架";
            bool isInstalled = installed.TryGetValue(id, out var manifest);
            remoteById.TryGetValue(id, out var pack);

            cardsPanel.Children.Add(Card(
                name,
                isInstalled ? manifest!.Version : pack?.Version ?? "",
                accent,
                desc,
                isInstalled,
                isInstalled ? null : pack,
                BranchFrameworks.TryGetValue(id, out var branches) ? branches : Array.Empty<string>()));
        }
    }

    /// <summary>一张框架卡：品牌色圆点 + 名称/版本/描述（白字），主框架下竖排分支框架名，底部状态或下载按钮。</summary>
    private static Border Card(string name, string version, string accentHex, string desc,
        bool installed, RemotePack? pack, string[] branches)
    {
        var accent = (Color)ColorConverter.ConvertFromString(accentHex);
        var accentBright = Color.FromRgb(
            (byte)Math.Min(255, accent.R * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.G * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.B * 0.55 + 255 * 0.45));

        // 名称行：品牌色圆点 + 白色名称（文字不压在彩色底上）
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
            Text = name,
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var status = new TextBlock
        {
            Foreground = new SolidColorBrush(accentBright),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        // 自绘下载按钮（Button 会被 App 级样式接管，自绘完全可控）
        var label = new TextBlock
        {
            Text = "下载",
            Foreground = new SolidColorBrush(accentBright),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
        };
        var button = new Border
        {
            Child = label,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(Design.SpaceL, 5, Design.SpaceL, 5),
            CornerRadius = new CornerRadius(Design.RadiusS),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(accent),
            Background = new SolidColorBrush(Color.FromArgb(32, accent.R, accent.G, accent.B)),
            Cursor = System.Windows.Input.Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        var normalBg = button.Background;
        var hoverBg = new SolidColorBrush(Color.FromArgb(70, accent.R, accent.G, accent.B));
        button.MouseEnter += (_, _) => button.Background = hoverBg;
        button.MouseLeave += (_, _) => button.Background = normalBg;

        if (installed)
        {
            status.Text = "✓ 已安装";
            status.Visibility = Visibility.Visible;
        }
        else if (pack != null)
        {
            button.Visibility = Visibility.Visible;
            WireDownload(button, label, status, pack);
        }
        else
        {
            status.Text = "未安装";
            status.Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim);
            status.Visibility = Visibility.Visible;
        }

        var top = new StackPanel();
        top.Children.Add(nameLine);
        top.Children.Add(new TextBlock
        {
            Text = version,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            Margin = new Thickness(0, 2, 0, 0),
        });
        // desc 可空：Web 卡的说明由分支框架列表承担（空串时跳过，不留空行）
        if (desc.Length > 0)
        {
            top.Children.Add(new TextBlock
            {
                Text = desc,
                Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
                FontSize = Design.FontCaption,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, Design.SpaceS, 0, 0),
            });
        }

        // 分支框架/变体：主框架之下竖排一行一个，样式与 desc 一致（灰色小字）；
        // 第一行与上面的版本号拉开距离（10px），行间 4px
        for (int bi = 0; bi < branches.Length; bi++)
        {
            top.Children.Add(new TextBlock
            {
                Text = branches[bi],
                Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
                FontSize = Design.FontCaption,
                Opacity = 0.75,
                Margin = new Thickness(1, bi == 0 ? 10 : 4, 0, 0),
            });
        }

        // 顶部信息贴顶、状态/按钮贴底——卡片中间留白，视觉更稳
        var bottom = new StackPanel();
        bottom.Children.Add(status);
        bottom.Children.Add(button);

        var inner = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(top, Dock.Top);
        inner.Children.Add(top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        inner.Children.Add(bottom);

        // 卡片：深色面板底 + 品牌色边框，固定尺寸（横向滚动的前提）
        var panel = new Border
        {
            Width = 148,
            Height = 208,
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
        var glowEffect = new DropShadowEffect { Color = accent, BlurRadius = 24, ShadowDepth = 0, Opacity = 0 };
        panel.Effect = glowEffect;

        void AnimateHover(double y, double glowOpacity, Brush border, Brush bg)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            rise.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(y, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            glowEffect.BeginAnimation(DropShadowEffect.OpacityProperty,
                new DoubleAnimation(glowOpacity, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            panel.BorderBrush = border;
            panel.Background = bg;
        }

        panel.MouseEnter += (_, _) => AnimateHover(-3, 0.38, borderHover, bgHover);
        panel.MouseLeave += (_, _) => AnimateHover(0, 0, borderNormal, bgNormal);

        return new Border
        {
            Child = panel,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(Design.SpaceXs),
        };
    }

    /// <summary>下载按钮接线：下载 → 安装 → 就地变「已安装（重启后生效）」。</summary>
    private static void WireDownload(Border target, TextBlock label, TextBlock status, RemotePack pack)
    {
        bool busy = false;
        void SetBusy(bool value)
        {
            busy = value;
            target.Cursor = value ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Hand;
            target.Opacity = value ? 0.6 : 1.0;
        }

        target.MouseLeftButtonUp += async (_, _) =>
        {
            if (busy || DragMoved) return;   // 拖拽收尾的误触不下载
            SetBusy(true);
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
                    SetBusy(false);
                    status.Text = r.Message;
                    status.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                    status.Visibility = Visibility.Visible;
                    return;
                }
                ArchitectureRegistry.Reload();
                target.Visibility = Visibility.Collapsed;
                status.Text = "✓ 已安装（重启后生效）";
                status.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                label.Text = "重试";
                SetBusy(false);
                status.Text = "下载失败：" + ex.Message;
                status.Foreground = Design.Res("TextDangerBrush", "#FF5A6E");
                status.Visibility = Visibility.Visible;
            }
        };
    }


    /// <summary>未知框架 id 的显示短名（qscope.arch.xxx → Xxx）。</summary>
    private static string ShortName(string id)
    {
        string tail = id.StartsWith("qscope.arch.", StringComparison.OrdinalIgnoreCase)
            ? id["qscope.arch.".Length..]
            : id;
        return tail.Length == 0 ? id : char.ToUpperInvariant(tail[0]) + tail[1..];
    }

}
