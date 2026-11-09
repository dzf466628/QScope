// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Controls.Primitives;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 欢迎窗：三个平台分组（网页 / 桌面 / 移动），每行一个架构包。
/// 行结构：品牌色圆点 + 框架名 + 版本（左）；子分支小字（第二行）；状态/下载按钮（右）。
/// 颜色区分：每行圆点/按钮描边用该包 badgeColor 的品牌色。
/// 状态与按钮全部由包机制驱动（installed / remote），不发明额外状态词。
/// </summary>
public static class FrameworkWelcomeDialog
{
    /// <summary>展示信息：id、名称、品牌色（与包清单 badgeColor 一致）、一句话描述。</summary>
    private sealed record Known(string Id, string Name, string Accent, string Desc);

    private static readonly Known[] KnownFrameworks =
    {
        new("qscope.arch.html", "Web", "#C2410C", "HTML / React / Vue / Nuxt / Vue 2"),
        new("qscope.arch.electron", "Electron", "#47848F", "JS/TS + Chromium 套壳"),
        new("qscope.arch.tauri", "Tauri", "#FFC131", "Rust + 前端套壳"),
        new("qscope.arch.pyqt", "PyQt", "#3776AB", "PyQt6 / PySide6"),
        new("qscope.arch.wpf", "WPF", "#512BD4", "C# / XAML"),
        new("qscope.arch.winforms", "WinForms", "#0078D4", "C# 经典窗体"),
        new("qscope.arch.winui", "WinUI 3", "#5C2D91", "Windows App SDK"),
        new("qscope.arch.maui", ".NET MAUI", "#512BD4", "微软跨平台"),
        new("qscope.arch.android", "Android", "#2E7D32", "adb 真机"),
    };

    /// <summary>
    /// 三个平台分组（大框架）：组 → 包 id 列表。每组一节，节内一行一个包。
    /// 顺序即展示顺序：网页、桌面、移动。
    /// </summary>
    private static readonly (string Title, string Icon, string[] PackIds)[] Groups =
    {
        ("网页程序", "◧", new[] { "qscope.arch.html", "qscope.arch.electron", "qscope.arch.tauri" }),
        ("桌面程序", "◨", new[] { "qscope.arch.pyqt", "qscope.arch.wpf", "qscope.arch.winforms", "qscope.arch.winui", "qscope.arch.maui" }),
        ("手机程序", "◳", new[] { "qscope.arch.android" }),
    };

    /// <summary>未知框架的回落色（中性灰紫）。</summary>
    private const string FallbackAccent = "#8E8EA0";

    /// <summary>选中行的框架说明（行点击时更新到底部说明区）。</summary>
    private static TextBlock? _detailText;

    public static void Show(Window? owner, AppSettings settings)
    {
        // ---- 顶部标题区 ----
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, Design.SpaceL) };
        header.Children.Add(new TextBlock
        {
            Text = "现在支持的框架",
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 20,
            FontWeight = FontWeights.Bold,
        });
        header.Children.Add(new TextBlock
        {
            Text = "按平台分组：网页 / 桌面 / 手机。装好的立刻能用；没装的一点就下，重启后在「支持的架构」里可见。",
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontBody,
            Margin = new Thickness(0, Design.SpaceXs, 0, 0),
        });

        // ---- 三列分组面板：每组一个品牌色面板，内部竖排框架行；一页显示完，无滚动 ----
        var groupsRow = new Grid();
        groupsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        groupsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        groupsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ---- 底部：选中框架的说明区 + footer ----
        _detailText = new TextBlock
        {
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = Design.FontCaption,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var detailBox = new Border
        {
            Child = _detailText,
            Padding = new Thickness(Design.SpaceL, Design.SpaceS, Design.SpaceL, Design.SpaceS),
            CornerRadius = new CornerRadius(Design.RadiusS),
            Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
            Margin = new Thickness(0, Design.SpaceS, 0, 0),
            Visibility = Visibility.Collapsed,
        };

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

        Window? self = null;
        var buttons = ModalShell.Buttons(("知道了", true, () => self?.Close()));
        buttons.Margin = new Thickness(0);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new Grid { Margin = new Thickness(0, 0, Design.SpaceL, 0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        root.Children.Add(header);
        Grid.SetRow(groupsRow, 1);
        root.Children.Add(groupsRow);
        Grid.SetRow(detailBox, 2);
        root.Children.Add(detailBox);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        var win = ModalShell.Create(owner, "QScope · 现在支持的框架", 700, root);
        self = win;
        win.SizeToContent = SizeToContent.Manual;
        win.Height = 460;

        win.Loaded += async (_, _) => await FillAsync(groupsRow, detailBox);
        win.ShowDialog();

        if (dontAsk.IsChecked == true)
        {
            settings.FrameworkWelcomeDismissed = true;
            settings.Save();
        }
    }

    /// <summary>
    /// 自动检测：本地已安装 ∪ 远端可下载 → 按分组生成行。
    /// 组内顺序按 Groups 定义；组里出现但不在 Known 的包按发现顺序排组尾。
    /// </summary>
    private static async Task FillAsync(Grid groupsRow, Border detailBox)
    {
        var installed = ArchitectureRegistry.Entries
            .ToDictionary(e => e.Descriptor.Manifest.Id, e => e.Descriptor.Manifest, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端拿不到不影响本地信息 */ }

        var remoteById = remote
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        groupsRow.Children.Clear();

        for (int gi = 0; gi < Groups.Length; gi++)
        {
            var (title, icon, packIds) = Groups[gi];
            var groupPanel = new StackPanel();
            var titleAccent = GroupAccent(gi);
            groupPanel.Children.Add(new TextBlock
            {
                Text = icon + "  " + title,
                Foreground = new SolidColorBrush(Color.FromRgb(
                    (byte)Math.Min(255, titleAccent.R * 0.55 + 255 * 0.45),
                    (byte)Math.Min(255, titleAccent.G * 0.55 + 255 * 0.45),
                    (byte)Math.Min(255, titleAccent.B * 0.55 + 255 * 0.45))),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, Design.SpaceS),
            });

            var ordered = new List<string>();
            foreach (var id in packIds) ordered.Add(id);
            // 组外新增的包只排进**本组**（之前误用 Groups.Any 判断"属于任一组"，每组都收了全量包）
            foreach (var extra in installed.Keys.Concat(remoteById.Keys))
                if (!ordered.Contains(extra, StringComparer.OrdinalIgnoreCase)
                    && packIds.Contains(extra, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(extra);

            foreach (var id in ordered)
            {
                var known = Array.Find(KnownFrameworks, k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
                string name = known?.Name ?? (installed.TryGetValue(id, out var m) ? m.Name : ShortName(id));
                string accent = known?.Accent ?? FallbackAccent;
                string desc = known?.Desc ?? "扩展框架";
                bool isInstalled = installed.TryGetValue(id, out var manifest);
                remoteById.TryGetValue(id, out var pack);

                groupPanel.Children.Add(Row(
                    name,
                    isInstalled ? manifest!.Version : pack?.Version ?? "",
                    accent,
                    desc,
                    isInstalled,
                    isInstalled ? null : pack,
                    detailBox));
            }

            // 组面板：品牌色边框 + 深色面板底（样式与旧卡片一致）。
            // 包数量再增加时，面板内容超高 → 面板内出 6px 极窄竖向滚动条（窗口整体永远无滚动条）。
            var groupAccent = GroupAccent(gi);
            var scroll = new ScrollViewer
            {
                Content = groupPanel,
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            scroll.Resources[typeof(ScrollBar)] = ThinVerticalScrollBar();
            var board = new Border
            {
                Child = scroll,
                Padding = new Thickness(8, Design.SpaceS, 8, Design.SpaceS),
                CornerRadius = new CornerRadius(Design.RadiusL),
                Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(110, groupAccent.R, groupAccent.G, groupAccent.B)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(3),
            };
            Grid.SetColumn(board, gi);
            groupsRow.Children.Add(board);
        }
    }

    /// <summary>
    /// 三个分组的代表色（组面板边框）：网页橙 / 桌面紫 / 移动绿。
    /// </summary>
    private static Color GroupAccent(int gi)
        => (Color)ColorConverter.ConvertFromString(gi switch
        {
            0 => "#C2410C",
            1 => "#512BD4",
            _ => "#2E7D32",
        });

    /// <summary>
    /// 一行 = 一个架构包    /// <summary>
    /// 一行 = 一个架构包：品牌色圆点 + 名称/版本（左上）、子分支小字（第二行）、
    /// 状态/下载按钮（右侧竖直居中）。行 hover 底色变亮；点击行选中并把说明写到底部。
    /// </summary>
    private static FrameworkElement Row(string name, string version, string accentHex, string desc,
        bool installed, RemotePack? pack, Border detailBox)
    {
        var accent = (Color)ColorConverter.ConvertFromString(accentHex);
        var accentBright = Color.FromRgb(
            (byte)Math.Min(255, accent.R * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.G * 0.55 + 255 * 0.45),
            (byte)Math.Min(255, accent.B * 0.55 + 255 * 0.45));

        // 左侧信息列：名称行（色点 + 名称 + 版本）、desc、子分支小字
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(4.5),
            Background = new SolidColorBrush(accentBright),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, Design.SpaceS, 0),
        });
        nameLine.Children.Add(new TextBlock
        {
            Text = name,
            Foreground = Design.Res("TextBrush", Design.FallbackText),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (version.Length > 0)
        {
            nameLine.Children.Add(new TextBlock
            {
                Text = "  " + version,
                Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
                FontSize = Design.FontCaption,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }
        info.Children.Add(nameLine);
        info.Children.Add(new TextBlock
        {
            Text = desc,
            Foreground = Design.Res("TextDimBrush", Design.FallbackTextDim),
            FontSize = 10,
            Opacity = 0.75,
            Margin = new Thickness(Design.SpaceL + 2, 1, 0, 0),
        });

        // 右侧状态/按钮列
        var status = new TextBlock
        {
            Foreground = new SolidColorBrush(accentBright),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var label = new TextBlock
        {
            Text = "下载",
            Foreground = new SolidColorBrush(accentBright),
            FontSize = Design.FontCaption,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new Border
        {
            Child = label,
            Padding = new Thickness(Design.SpaceL, 5, Design.SpaceL, 5),
            CornerRadius = new CornerRadius(Design.RadiusS),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(accent),
            Background = new SolidColorBrush(Color.FromArgb(32, accent.R, accent.G, accent.B)),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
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

        var grid = new Grid { Margin = new Thickness(Design.SpaceXs, 3, Design.SpaceXs, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(info, 0);
        grid.Children.Add(info);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(status);
        right.Children.Add(button);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var panel = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(Design.RadiusS),
            Background = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(0, 0, 0, 0),
            Margin = new Thickness(0, 2, 0, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        var bgNormal = panel.Background;
        var bgHover = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));

        panel.MouseEnter += (_, _) => panel.Background = bgHover;
        panel.MouseLeave += (_, _) => panel.Background = bgNormal;

        // 点击行 = 选中：说明区显示该框架的能力说明
        panel.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_detailText == null) return;
            _detailText.Text = $"{name} · {desc}" + (branchesTail(desc, accentHex) is { Length: > 0 } t ? "　" + t : "");
            _detailText.Visibility = Visibility.Visible;
            detailBox.Visibility = Visibility.Visible;
        };

        return panel;
    }

    /// <summary>行选中时补一句子分支清单（Known 里 desc 之外，演示补丁用；当前 desc 已含清单）。</summary>
    private static string branchesTail(string desc, string accentHex) => "";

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
            if (busy) return;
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

    /// <summary>面板内的极窄竖向滚动条：6px 宽、无箭头按钮、半透明白胶囊 Thumb。</summary>
    private static Style ThinVerticalScrollBar()
    {
        const string xaml = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='{x:Type ScrollBar}'>
  <Setter Property='Width' Value='6'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='{x:Type ScrollBar}'>
        <Grid Background='Transparent'>
          <Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType='{x:Type Thumb}'>
                    <Border CornerRadius='3' Background='#5AFFFFFF'/>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
        return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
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
