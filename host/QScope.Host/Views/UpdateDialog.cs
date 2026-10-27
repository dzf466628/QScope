// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QScope.Host.Views;

/// <summary>
/// 软件更新窗——按主流桌面软件的更新流程做（VS Code / Chrome / 飞书那一套）：
///
///   ① 发现新版：版本对比 + [稍后提醒] [下载更新]（主按钮走 AccentBtn 样式）
///   ② 下载中：进度条 + 速度 + [取消下载]
///   ③ 已就绪：明确写着"下载完成，重启后安装" + [稍后] [立即重启安装]
///
/// 设计分寸（上一版被用户骂出来的，别再改回去）：
/// - **按钮必须是全站同一套样式**（AccentBtn / Btn 资源）。上一版主按钮是裸
///   WPF 默认按钮，深色弹窗里白底浅字，"看不清楚的下载按钮"就是它；
/// - **下载 ≠ 安装**：下载完停在"已就绪"，重不重启由用户点。上一版主按钮
///   "下载并安装"一路走到底，用户以为点一下就开始装了；
/// - 两个按钮统一放右下角一行（主流位置），正文里不放按钮；
/// - 关窗 = 稍后（取消在途下载），不偷偷留后台任务、下发通知。
/// </summary>
internal static class UpdateDialog
{
    private static CancellationTokenSource? _cancel;

    /// <param name="installGuard">安装前守门：返回非空文本表示"现在不能装"，
    /// 文本会原样告诉用户（例如还有未保存的改动）。返回 null 才允许安装。</param>
    public static void Show(Window? owner, string newVersion, string downloadUrl,
        Func<string?>? installGuard = null)
    {
        var current = Services.Updater.CurrentVersion.ToString(3);
        var dim = (Brush)Application.Current.FindResource("TextDimBrush");
        var text = (Brush)Application.Current.FindResource("TextBrush");
        var ui = Application.Current.Dispatcher;

        // ---------- 内容区 ----------
        var body = new StackPanel { Width = 460 };
        body.Children.Add(new TextBlock
        {
            Text = $"QScope {newVersion} 可用",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = text,
        });
        body.Children.Add(new TextBlock
        {
            Text = $"当前版本 {current}",
            Foreground = dim,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        });

        var bar = new ProgressBar
        {
            Height = 8,
            Minimum = 0,
            Maximum = 100,
            Margin = new Thickness(0, 16, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var status = new TextBlock
        {
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        };
        body.Children.Add(bar);
        body.Children.Add(status);

        // ---------- 按钮行（右下角，样式与全站弹窗一致） ----------
        var secondary = new Button
        {
            Content = "稍后提醒",
            MinWidth = 96,
            Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(14, 4, 14, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        var primary = new Button
        {
            Content = "下载更新",
            MinWidth = 110,
            Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(14, 4, 14, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        if (Application.Current.TryFindResource("Btn") is Style sBtn) secondary.Style = sBtn;
        if (Application.Current.TryFindResource("AccentBtn") is Style sAccent) primary.Style = sAccent;

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        buttonRow.Children.Add(secondary);
        buttonRow.Children.Add(primary);

        // ---------- 三阶段状态机 ----------
        Action primaryAction = () => { };
        Action secondaryAction = () => { };
        primary.Click += (_, _) => primaryAction();
        secondary.Click += (_, _) => secondaryAction();

        void SetStage(string primaryText, Action onPrimary, string secondaryText, Action onSecondary)
        {
            primary.Content = primaryText;
            secondary.Content = secondaryText;
            primaryAction = onPrimary;
            secondaryAction = onSecondary;
        }

        void CloseSelf()
        {
            var parent = VisualTreeHelper.GetParent(buttonRow);
            while (parent != null && parent is not Window)
                parent = VisualTreeHelper.GetParent(parent);
            (parent as Window)?.Close();
        }

        void StartDownload()
        {
            // 阶段②：下载中——主按钮变"取消下载"，任何情况下都不会自己进安装
            bar.Visibility = Visibility.Visible;
            bar.Value = 0;
            status.Text = "准备下载…";
            _cancel = new CancellationTokenSource();
            var token = _cancel;

            SetStage("取消下载", () =>
            {
                token.Cancel();
                bar.Visibility = Visibility.Collapsed;
                status.Text = "已取消下载。";
                SetStage("下载更新", StartDownload, "稍后提醒", CloseSelf);
            }, "稍后提醒", CloseSelf);

            var progress = new Progress<(long Done, long Total, double Speed)>(t =>
            {
                if (t.Total > 0) bar.Value = t.Done * 100.0 / t.Total;
                status.Text = t.Total > 0
                    ? $"正在下载… {t.Done / 1024.0 / 1024.0:F1} / {t.Total / 1024.0 / 1024.0:F1} MB"
                      + $"（{t.Speed:F1} MB/s）"
                    : $"正在下载… {t.Done / 1024.0 / 1024.0:F1} MB";
            });

            _ = Task.Run(async () =>
            {
                try
                {
                    var path = await Services.Updater.DownloadAsync(downloadUrl, progress, token.Token);
                    ui.Invoke(() =>
                    {
                        // 阶段③：已就绪——装不装、什么时候装，由用户点
                        bar.Value = 100;
                        status.Text = "下载完成。重启 QScope 后自动安装新版本；当前未保存的改动会先提示你处理。";
                        SetStage("立即重启安装", () =>
                        {
                            // 守门：有未保存改动时明确阻止，不能默默丢数据
                            var blocked = installGuard?.Invoke();
                            if (!string.IsNullOrEmpty(blocked))
                            {
                                ThemedDialog.Warn(owner, "软件更新", blocked);
                                return;
                            }
                            Services.Updater.LaunchInstaller(path);
                            Application.Current.Shutdown();
                        }, "稍后", CloseSelf);
                    });
                }
                catch (OperationCanceledException)
                {
                    ui.Invoke(() =>
                    {
                        bar.Visibility = Visibility.Collapsed;
                        status.Text = "已取消下载。";
                        SetStage("下载更新", StartDownload, "稍后提醒", CloseSelf);
                    });
                }
                catch (Exception ex)
                {
                    ui.Invoke(() =>
                    {
                        bar.Visibility = Visibility.Collapsed;
                        status.Text = "下载失败：" + ex.Message;
                        SetStage("重试", StartDownload, "稍后提醒", CloseSelf);
                    });
                }
            });
        }

        // 阶段①：发现新版
        status.Text = "更新包约 50 MB。下载完成后由你决定什么时候重启安装。";
        SetStage("下载更新", StartDownload, "稍后提醒", CloseSelf);

        var panel = new StackPanel();
        panel.Children.Add(body);
        panel.Children.Add(buttonRow);

        var win = ModalShell.Create(owner, "软件更新", 500, panel);
        // 关窗 = 稍后：取消在途下载，不留后台任务
        win.Closed += (_, _) => _cancel?.Cancel();
        win.ShowDialog();
    }
}
