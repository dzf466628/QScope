// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QScope.Arch.Html;

namespace QScope.Arch.Html;

/// <summary>
/// 源码回写差异预览窗：展示每个文件的「旧行 → 新行」，确认后由用户点击
/// 「保存修改」再落盘（写前校验由 WebPatcher.Apply 完成）。
/// 独立实现，与 PyQt 模式的补丁预览窗互不影响。
/// </summary>
public class WebPatchDialog : Window
{
    private readonly WebPatcher.PatchResult _patch;
    private readonly string _projectPath;
    private readonly IHostServices _host;

    public bool Applied { get; private set; }
    public string ResultMessage { get; private set; } = "";

    public WebPatchDialog(IHostServices host, WebPatcher.PatchResult patch, string projectPath)
    {
        _host = host;
        _patch = patch;
        _projectPath = projectPath;

        var bg = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        var panel = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C));
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x9A));
        var green = new SolidColorBrush(Color.FromRgb(0x6B, 0xE8, 0x9E));
        var yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20));
        var dim = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        Title = "网页源码回写预览";
        Width = 780;
        Height = 540;
        Background = bg;
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(12) };

        // ---- 底部按钮 ----
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        int total = patch.TotalEdits;
        var btnApply = new Button
        {
            Content = total > 0 ? $"保存修改（{total} 处）" : "没有可写入的修改",
            Style = (Style)Application.Current.FindResource("AccentBtn"),
            IsEnabled = total > 0,
        };
        var btnCancel = new Button
        {
            Content = "取消",
            Style = (Style)Application.Current.FindResource("Btn"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        btnBar.Children.Add(btnApply);
        btnBar.Children.Add(btnCancel);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);

        // ---- 内容 ----
        var body = new StackPanel();
        foreach (var fp in patch.Files)
        {
            body.Children.Add(new TextBlock
            {
                Text = fp.File,
                Foreground = dim,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4),
            });
            foreach (var e in fp.Edits)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "· " + e.Note,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0x70, 0x9A)),
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 6, 0, 2),
                });
                body.Children.Add(new TextBlock
                {
                    Text = "- " + e.OldLinePreview,
                    Foreground = red,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                });
                body.Children.Add(new TextBlock
                {
                    Text = "+ " + e.NewLinePreview,
                    Foreground = green,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4),
                });
            }
        }

        if (total == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "没有可自动回写的改动。",
                Foreground = yellow,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        if (patch.Warnings.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "提示：",
                Foreground = yellow,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 2),
            });
            foreach (var w in patch.Warnings)
            {
                // Warnings 带 "tailwind:<path>|" 前缀做去重键，展示时剥掉
                int sep = w.IndexOf('|');
                body.Children.Add(new TextBlock
                {
                    Text = "· " + (sep >= 0 ? w[(sep + 1)..] : w),
                    Foreground = yellow,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                });
            }
        }

        if (patch.Skipped.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "以下改动无法自动定位（需手动修改）：",
                Foreground = yellow,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 2),
            });
            foreach (var s in patch.Skipped)
                body.Children.Add(new TextBlock
                {
                    Text = "· " + s,
                    Foreground = yellow,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                });
        }

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body,
        };
        root.Children.Add(scroll);
        Content = root;

        btnApply.Click += (_, _) =>
        {
            btnApply.IsEnabled = false;
            btnApply.Content = "正在保存…";

            // 走「备份 → 写入 → 记历史」的统一包装：
            // 网页模式此前完全没有备份，改错了没法回退，历史里也查不到。
            var changeFiles = _patch.Files
                .Select(fp => (fp.File, fp.Edits.Select(e => new ChangeEdit
                {
                    Line = 0,
                    Note = e.Note,
                    Old = e.OldLinePreview,
                    New = e.NewLinePreview,
                    InsertAfter = true,   // 网页改动没有行号概念，按"整行替换/插入"展示
                }).ToList()))
                .ToList();

            var (ok, msg) = _host.ApplyWithHistory(
                _projectPath, "web-patch", changeFiles,
                () => WebPatcher.Apply(_patch),
                _patch.Skipped);

            ResultMessage = msg;
            if (ok)
            {
                Applied = true;
                Close();
            }
            else
            {
                btnApply.Content = "保存失败（可重试）";
                btnApply.IsEnabled = true;
                _host.Warn("QScope · 网页源码回写", msg);
            }
        };
        btnCancel.Click += (_, _) => Close();
    }
}
