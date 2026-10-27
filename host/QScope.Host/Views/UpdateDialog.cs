// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// 更新下载窗：发现新版本 → 下载（进度/速度/取消）→ 静默安装并退出。
///
/// 设计分寸：
/// - 主按钮一个，文案与行为随状态走：下载并安装 → （下载中禁用）→ 立即安装 / 重试；
/// - "立即安装" = 启动静默安装器 + 当前进程退出；iss 的 [Run] 负责拉起新版，
///   旧进程由 Inno 的 CloseApplications 结束——不在这里玩"自动重启"的花活；
/// - 下载完成后**不**自动重启：安装会关掉当前进程，用户该有一瞬知情；
/// - 取消/失败回到可重试状态，半成品文件由下一次下载覆盖（同路径）；
/// - "以后再说"取消在途下载并关窗。
/// </summary>
internal static class UpdateDialog
{
    private static CancellationTokenSource? _cancel;

    public static void Show(Window? owner, string newVersion, string downloadUrl)
    {
        var current = Services.Updater.CurrentVersion.ToString(3);
        var dim = (Brush)Application.Current.FindResource("TextDimBrush");
        var text = (Brush)Application.Current.FindResource("TextBrush");
        var ui = Application.Current.Dispatcher;

        var bar = new ProgressBar
        {
            Height = 8,
            Minimum = 0,
            Maximum = 100,
            Margin = new Thickness(0, 14, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var status = new TextBlock
        {
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var actionBtn = new Button { MinWidth = 110 };

        // 主按钮的文案与行为随状态原地替换（下载中 / 重试 / 立即安装）：
        // Click 永远只挂一个入口，真正要做的事放在 action 闭包里换。
        Action action = () => { };
        actionBtn.Click += (_, _) => action();

        void StartDownload()
        {
            actionBtn.IsEnabled = false;
            bar.Visibility = Visibility.Visible;
            _cancel = new CancellationTokenSource();
            var progress = new Progress<(long Done, long Total, double Speed)>(t =>
            {
                if (t.Total > 0)
                    bar.Value = t.Done * 100.0 / t.Total;
                status.Text = t.Total > 0
                    ? $"{t.Done / 1024.0 / 1024.0:F1} / {t.Total / 1024.0 / 1024.0:F1} MB（{t.Speed:F1} MB/s）"
                    : $"已下载 {t.Done / 1024.0 / 1024.0:F1} MB";
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    var path = await Services.Updater.DownloadAsync(downloadUrl, progress, _cancel.Token);
                    ui.Invoke(() =>
                    {
                        status.Text = "下载完成：" + path;
                        bar.Value = 100;
                        SetAction("立即安装", true, () =>
                        {
                            Services.Updater.LaunchInstaller(path);
                            Application.Current.Shutdown();
                        });
                    });
                }
                catch (OperationCanceledException)
                {
                    ui.Invoke(() =>
                    {
                        status.Text = "已取消。";
                        SetAction("重新下载", true, StartDownload);
                    });
                }
                catch (Exception ex)
                {
                    ui.Invoke(() =>
                    {
                        status.Text = "下载失败：" + ex.Message;
                        SetAction("重试", true, StartDownload);
                    });
                }
            });
        }

        void SetAction(string content, bool enabled, Action a)
        {
            action = a;
            actionBtn.Content = content;
            actionBtn.IsEnabled = enabled;
        }
        SetAction("下载并安装", true, StartDownload);

        var body = new StackPanel { Width = 460 };
        body.Children.Add(new TextBlock
        {
            Text = $"发现新版本 v{newVersion}（当前 v{current}）",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });
        body.Children.Add(new TextBlock
        {
            Text = "安装会自动关闭当前 QScope，装完后自动启动新版本。",
            Foreground = dim,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
        body.Children.Add(bar);
        body.Children.Add(status);
        body.Children.Add(actionBtn);

        var panel = new StackPanel();
        panel.Children.Add(body);
        panel.Children.Add(ModalShell.Buttons(
            ("以后再说", false, () => { _cancel?.Cancel(); CloseWin(panel); })));

        var win = ModalShell.Create(owner, "软件更新", 500, panel);
        win.Closed += (_, _) => _cancel?.Cancel();
        win.ShowDialog();
    }

    private static void CloseWin(DependencyObject node)
    {
        var parent = System.Windows.Media.VisualTreeHelper.GetParent(node);
        while (parent != null && parent is not Window)
            parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
        (parent as Window)?.Close();
    }
}
