// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host.Views;

/// <summary>
/// 「支持的架构」窗口：一行两张卡片，所有动作都在卡片上。
///
/// 本地包来自 <see cref="ArchitectureRegistry"/>；远端包来自 NAS 的 packs 目录
/// （<see cref="PackUpdates"/>）。远端只显示**短名 + 灰标 + 拉取**，不暴露完整 id 与地址。
///
/// 装卸后一律要重启才生效：引擎在窗口构造时创建，做不到热替换。
/// 卸载成功后窗口保持打开，卡片就地变成"已卸载，重启后清理"。
/// </summary>
public static class ArchitecturesDialog
{
    public static void Show(Window? owner) => Build(owner).ShowDialog();

    /// <summary>只构建不显示：离屏冒烟会把它渲成图片检查排版。</summary>
    public static Window Build(Window? owner)
    {
        var body = new StackPanel { Width = 560 };

        body.Children.Add(new TextBlock
        {
            Text = "每个架构是一个独立功能包，主壳只依赖统一契约。装卸后需重启 QScope 生效。",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        // 一行一个：卡片里承载了版本/依赖/接口/动作，两列时每一列只有 290px，
        // 中文名 + 版本号经常折行。单列后横向空间翻倍，信息一眼扫完。
        var list = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // 最多露 6 张卡（每张约 104px：内容 86 + 内边距 16 + 间距 6），再多就滚动。
            MaxHeight = 6 * 104,
        };

        body.Children.Add(TopBar(owner, list));
        body.Children.Add(scroll);

        // 先画本地包，远端结果到了再重建（网络失败也不影响本地卸载）
        foreach (var e in ArchitectureRegistry.Entries)
            list.Children.Add(Card(owner, e, null));

        var win = ModalShell.Create(owner, "QScope · 支持的架构", 620, body);
        win.Loaded += (_, _) => _ = RefreshAsync(owner, list);
        return win;
    }

    private static StackPanel TopBar(Window? owner, StackPanel list)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
        };

        var refresh = new Button
        {
            Content = "刷新",
            Style = (Style?)Application.Current.TryFindResource("Btn"),
            Padding = new Thickness(14, 3, 14, 3),
            Margin = new Thickness(0, 0, 8, 0),
        };
        refresh.Click += (_, _) => _ = RefreshAsync(owner, list);
        row.Children.Add(refresh);

        var openDir = new Button
        {
            Content = "打开插件目录",
            Style = (Style?)Application.Current.TryFindResource("Btn"),
            Padding = new Thickness(14, 3, 14, 3),
        };
        openDir.Click += (_, _) =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(ArchitecturePackageScanner.DefaultPluginsRoot);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = ArchitecturePackageScanner.DefaultPluginsRoot,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex) { ThemedDialog.Warn(owner, "QScope · 插件目录", ex.Message); }
        };
        row.Children.Add(openDir);

        return row;
    }

    /// <summary>重建卡片：本地已装 + 远端有但本地没装的（短名、灰标）。</summary>
    private static async Task RefreshAsync(Window? owner, StackPanel list)
    {
        IReadOnlyList<RemotePack> remote = Array.Empty<RemotePack>();
        try { remote = await PackUpdates.FetchAsync(); }
        catch { /* 远端读不到只影响拉取按钮，不打扰用户 */ }

        list.Children.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ArchitectureRegistry.Entries)
        {
            string id = entry.Descriptor.Manifest.Id;
            seen.Add(id);
            list.Children.Add(Card(owner, entry, remote.FirstOrDefault(r => r.Id == id)));
        }
        foreach (var pack in remote.Where(r => !seen.Contains(r.Id)))
            list.Children.Add(Card(owner, null, pack));
    }

    private static Border Card(Window? owner, ArchitectureDescriptorEntry? entry, RemotePack? remote)
    {
        var m = entry?.Descriptor.Manifest;
        bool installed = entry != null;
        string id = m?.Id ?? remote!.Id;
        string name = installed ? m!.Name : ShortName(id);
        string version = installed ? m!.Version : remote!.Version;

        var panel = new StackPanel();

        var head = new DockPanel { LastChildFill = true };

        var chip = new Border
        {
            Background = installed ? BadgeBrush(m?.BadgeColor) : GrayBrush,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        chip.Child = new TextBlock
        {
            Text = BadgeText(id, m),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
        };
        DockPanel.SetDock(chip, Dock.Left);
        head.Children.Add(chip);

        head.Children.Add(new TextBlock
        {
            Text = installed ? $"{name} {version}" : name,
            Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(head);

        if (installed)
        {
            panel.Children.Add(new TextBlock
            {
                Text = id,
                Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }

        var meta = new TextBlock
        {
            Text = installed ? MetaOf(m!) : "未安装",
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, installed ? 1 : 3, 0, 0),
        };
        panel.Children.Add(meta);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,   // 动作按钮靠右，与卡片信息区分离
            Margin = new Thickness(0, 8, 0, 0),
        };

        Button? remoteBtn = null;

        if (installed && entry!.Source == ArchitectureSource.Disk)
        {
            var uninstall = SmallButton("卸载…", "DangerBtn");
            bool armed = false;
            uninstall.Click += (_, _) =>
            {
                // 两步确认直接做在卡片上：不再弹模态框。
                // 之前那次"点了没反应"，日志里连弹窗异常都没有——模态叠加让确认框
                // 没到前台是最可能的原因。就地确认可以彻底绕开这一层。
                if (!armed)
                {
                    armed = true;
                    uninstall.Content = "确认卸载";
                    meta.Text = "再点一次确认，5 秒后自动取消";
                    var timer = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromSeconds(5),
                    };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        if (!armed) return;
                        armed = false;
                        uninstall.Content = "卸载…";
                        meta.Text = MetaOf(m!);
                    };
                    timer.Start();
                    return;
                }

                armed = false;
                var r = ArchitectureInstaller.Uninstall(id, ArchitecturePackageScanner.DefaultPluginsRoot);
                if (!r.Ok)
                {
                    uninstall.Content = "重试";
                    meta.Text = r.Message;
                    return;
                }
                ArchitectureRegistry.Reload();
                // 窗口不关：就地改状态，避免用户以为没反应
                uninstall.Content = "已卸载";
                uninstall.Style = (Style?)Application.Current.TryFindResource("Btn");
                uninstall.IsEnabled = false;
                meta.Text = "已卸载，重启 QScope 后清理";
                if (remoteBtn != null) remoteBtn.Visibility = Visibility.Collapsed;
            };
            actions.Children.Add(uninstall);
        }

        if (remote != null)
        {
            Version.TryParse(remote.Version, out var remoteVer);
            Version.TryParse(version, out var localVer);
            bool newer = remoteVer != null && (localVer == null || remoteVer > localVer);

            string text = !installed ? "拉取" : newer ? "更新 " + remote.Version : "已是最新";
            remoteBtn = SmallButton(text, (!installed || newer) ? "BlueBtn" : "Btn");
            remoteBtn.IsEnabled = !installed || newer;

            if (!installed || newer)
            {
                remoteBtn.Click += async (_, _) =>
                {
                    remoteBtn.IsEnabled = false;
                    remoteBtn.Content = "下载中…";
                    try
                    {
                        string path = await PackUpdates.DownloadAsync(remote);
                        remoteBtn.Content = "安装中…";
                        var r = ArchitectureInstaller.Install(
                            path,
                            ArchitecturePackageScanner.DefaultPluginsRoot,
                            ArchitectureApi.Version,
                            ArchitectureRegistry.ShellVersion);
                        if (!r.Ok)
                        {
                            remoteBtn.Content = "重试";
                            remoteBtn.IsEnabled = true;
                            meta.Text = r.Message;
                            return;
                        }
                        ArchitectureRegistry.Reload();
                        remoteBtn.Content = "已安装";
                        meta.Text = "已安装，重启 QScope 后生效";
                    }
                    catch (Exception ex)
                    {
                        remoteBtn.Content = "重试";
                        remoteBtn.IsEnabled = true;
                        meta.Text = "下载或安装失败：" + ex.Message;
                    }
                };
            }
            actions.Children.Add(remoteBtn);
        }

        if (actions.Children.Count > 0) panel.Children.Add(actions);

        return new Border
        {
            Background = ModalShell.Res("PanelBrush", "#26262C"),
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = panel,
        };
    }

    /// <summary>徽标文字：已装用清单里的 badge；未装（远端）按 id 推断，颜色由调用方置灰。</summary>
    private static string BadgeText(string id, ArchitectureManifest? m)
    {
        if (!string.IsNullOrEmpty(m?.Badge)) return m!.Badge;
        string tail = id.StartsWith("qscope.arch.", StringComparison.OrdinalIgnoreCase)
            ? id["qscope.arch.".Length..]
            : id;
        return tail.ToLowerInvariant() switch
        {
            "android" => "Android",
            "html" => "Web",
            "pyqt" => "PyQt",
            _ => tail,
        };
    }

    /// <summary>远端包只有 id：去掉前缀按已知类型给中文短名，未知的只留最后一段。</summary>
    private static string ShortName(string id)
    {
        string tail = id.StartsWith("qscope.arch.", StringComparison.OrdinalIgnoreCase)
            ? id["qscope.arch.".Length..]
            : id;
        return tail.ToLowerInvariant() switch
        {
            "android" => "Android",
            "html" => "Web",
            "pyqt" => "PyQt",
            _ => tail,
        };
    }

    private static string MetaOf(ArchitectureManifest m)
    {
        string meta = string.IsNullOrEmpty(m.MinShellVersion)
            ? "接口 v" + m.ApiVersion
            : $"接口 v{m.ApiVersion} · 最低主壳 {m.MinShellVersion}";
        if (m.Dependencies.Count > 0) meta += $" · 依赖 {m.Dependencies.Count}";
        return meta;
    }

    private static Button SmallButton(string text, string styleKey) => new()
    {
        Content = text,
        Style = (Style?)Application.Current.TryFindResource(styleKey),
        Padding = new Thickness(Design.SpaceL, 2, Design.SpaceL, 2),
        Margin = new Thickness(0, 0, Design.SpaceS, 0),
        FontSize = Design.FontCaption,
        HorizontalContentAlignment = HorizontalAlignment.Center,
    };

    private static readonly Brush GrayBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5F));

    private static Brush BadgeBrush(string? color)
    {
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(
                string.IsNullOrWhiteSpace(color) ? "#666670" : color));
        }
        catch { return GrayBrush; }
    }
}
