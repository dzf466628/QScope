// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 「连接 Android 设备」窗口：局域网自动发现 + 手动配对。
///
/// 定位：安卓开发者的设备通常已经插着或开着无线调试，所以这里**不提供运行时**，
/// 只负责"连得顺"——发现、配对、连接、断开，以及连不上时说清楚卡在哪一步。
///
/// 两个最容易踩的坑，界面上直接写出来：
///   1. 配对端口 ≠ 连接端口。手机「无线调试」页面显示的那个是连接端口；
///      点进「使用配对码配对设备」后弹窗里的才是配对端口，且弹窗关了就失效。
///   2. 连上但 `unauthorized`：手机没点「允许 USB 调试」，这一条要单独提示。
/// </summary>
public static class AndroidConnectDialog
{
    public static void Show(Window? owner) => Build(owner).ShowDialog();

    /// <summary>只构建不显示：离屏渲染验证用。</summary>
    public static Window Build(Window? owner)
    {
        var body = new StackPanel { Width = 560 };
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var text = ModalShell.Res("TextBrush", "#FFFFFF");
        var warn = ModalShell.Res("WarnBrush", "#FFB020");

        string? adb = AndroidBridge.LocateAdb();

        // ---- 说明 ----
        body.Children.Add(new TextBlock
        {
            Text = "安卓模式需要一台运行中的设备。真机开「开发者选项 → USB 调试」插上即可；"
                 + "也可以手机和电脑连同一个 Wi-Fi，用「无线调试」配对后连接——不用数据线。",
            Foreground = dim,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- adb 状态 ----
        body.Children.Add(ModalShell.Section("adb"));
        var adbText = new TextBlock
        {
            Text = adb ?? "⚠ 没找到 adb.exe。装了 Android SDK 或 Android Studio 后，"
                        + "把 platform-tools 所在目录加入 PATH，或设置 ANDROID_HOME。",
            Foreground = adb == null ? warn : text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(adbText);

        // ---- 设备列表 ----
        body.Children.Add(ModalShell.Section("发现的设备"));
        var list = new ListBox
        {
            Height = 150,
            Background = ModalShell.Res("InputBrush", "#18181C"),
            Foreground = text,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
        };
        body.Children.Add(list);

        var deviceRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var btnRefresh = SmallButton("刷新");
        var btnConnect = SmallButton("连接选中");
        var btnDisconnect = SmallButton("断开选中");
        deviceRow.Children.Add(btnRefresh);
        deviceRow.Children.Add(btnConnect);
        deviceRow.Children.Add(btnDisconnect);
        body.Children.Add(deviceRow);

        // ---- 手动配对 ----
        body.Children.Add(ModalShell.Section("手动填写（无线调试）"));
        body.Children.Add(new TextBlock
        {
            Text = "手机上打开「无线调试 → 使用配对码配对设备」，弹窗里有 IP、配对端口和 6 位码。"
                 + "配对端口只在弹窗开着时有效；页面顶部那个「IP 地址和端口」是连接端口，别混。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });

        var hostBox = InputBox("192.168.0.x");
        var pairPortBox = InputBox("配对端口");
        var codeBox = InputBox("6 位配对码");
        var manualRow = new StackPanel { Orientation = Orientation.Horizontal };
        manualRow.Children.Add(Labeled("IP", hostBox, 150));
        manualRow.Children.Add(Labeled("配对端口", pairPortBox, 90));
        manualRow.Children.Add(Labeled("配对码", codeBox, 90));
        body.Children.Add(manualRow);

        var connectBox = InputBox("连接端口（页面上显示的那个）");
        var connRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        connRow.Children.Add(Labeled("连接端口", connectBox, 120));
        var btnPair = SmallButton("配对并连接");
        btnPair.Margin = new Thickness(8, 16, 0, 0);
        connRow.Children.Add(btnPair);
        body.Children.Add(connRow);

        // ---- 日志 ----
        body.Children.Add(ModalShell.Section("日志"));
        var log = new TextBox
        {
            Height = 110,
            IsReadOnly = true,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = ModalShell.Res("InputBrush", "#18181C"),
            Foreground = dim,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
            FontFamily = new FontFamily("Cascadia Mono,Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
        };
        body.Children.Add(log);

        void Say(string message)
        {
            log.AppendText((log.Text.Length > 0 ? "\n" : "") + message);
            log.ScrollToEnd();
        }

        void Refresh()
        {
            if (adb == null) return;
            btnRefresh.IsEnabled = false;
            try
            {
                AndroidBridge.EnsureServer(adb);
                var devices = AndroidBridge.ListDevices(adb);
                var mdns = AndroidBridge.DiscoverMdns(adb);
                list.Items.Clear();

                foreach (var d in devices)
                {
                    string suffix = d.IsUnauthorized ? "  ← 手机上点「允许调试」才可用" : "";
                    list.Items.Add(new ListBoxItem { Content = d.Label + suffix, Tag = d.Serial + "|connect" });
                }
                // mDNS 里只显示"能直接连"的服务；配对服务是临时端口，配对完就没意义了
                foreach (var s in mdns.Where(s => s.IsConnect && s.Address.Length > 0))
                {
                    if (devices.Any(d => d.Serial == s.Address)) continue;   // 已连接的不重复列
                    list.Items.Add(new ListBoxItem
                    {
                        Content = $"无线（已配对）· {s.Address}",
                        Tag = s.Address + "|connect",
                    });
                }

                if (list.Items.Count == 0)
                    Say("没有发现设备。检查：① USB 线插好且手机点了「允许调试」；"
                        + "或 ② 手机和电脑同一个 Wi-Fi 且「无线调试」已打开。");
                else
                    Say($"发现 {list.Items.Count} 个目标。");
            }
            catch (Exception ex)
            {
                Say("刷新失败：" + ex.Message);
            }
            finally
            {
                btnRefresh.IsEnabled = true;
            }
        }

        btnRefresh.Click += (_, _) => Refresh();

        string? TagOf(object? item) => (item as ListBoxItem)?.Tag as string;
        string? SelectedSerial()
        {
            string? tag = TagOf(list.SelectedItem);
            return tag == null ? null : tag.Split('|')[0];
        }

        btnConnect.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = SelectedSerial();
            if (serial == null) { Say("先在列表里选一个设备。"); return; }
            if (serial.Contains(':'))
            {
                var (ok2, msg) = AndroidBridge.Connect(adb, serial);
                Say(msg);
                if (ok2) Refresh();
            }
            else
            {
                // USB 设备本身就是连着的，不需要 connect；直接确认状态即可
                var dev = AndroidBridge.ListDevices(adb).FirstOrDefault(d => d.Serial == serial);
                Say(dev == null ? "设备不在了，重新刷新。" : $"USB 设备已就绪：{dev.Label}");
            }
        };

        btnDisconnect.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = SelectedSerial();
            if (serial == null || !serial.Contains(':')) { Say("只有无线设备需要断开。"); return; }
            var (_, msg) = AndroidBridge.Disconnect(adb, serial);
            Say(msg);
            Refresh();
        };

        btnPair.Click += (_, _) =>
        {
            if (adb == null) return;
            string host = hostBox.Text.Trim();
            string pairPort = pairPortBox.Text.Trim();
            string code = codeBox.Text.Trim();
            if (host.Length == 0 || pairPort.Length == 0 || code.Length == 0)
            {
                Say("IP、配对端口、配对码三项都要填。");
                return;
            }
            string pairAddress = AndroidBridge.ComposeHostPort(host, pairPort);
            Say($"正在配对 {pairAddress} …");
            var (paired, pairMsg) = AndroidBridge.Pair(adb, pairAddress, code);
            Say(pairMsg);
            if (!paired) return;

            // 配对成功只是"建立了信任关系"，还要 connect 才能用。
            // 优先用 mdns 找到的真实连接端口；找不到就用用户填的，再不行就提示。
            string connectAddress = AndroidBridge.ComposeHostPort(host, connectBox.Text.Trim());
            if (connectBox.Text.Trim().Length == 0)
            {
                var svc = AndroidBridge.DiscoverMdns(adb)
                    .FirstOrDefault(s => s.IsConnect && s.Address.StartsWith(host + ":"));
                if (svc != null) connectAddress = svc.Address;
            }
            if (connectAddress.Contains(':'))
            {
                var (connected, connMsg) = AndroidBridge.Connect(adb, connectAddress);
                Say(connMsg);
                if (connected) Say("已连接。可以关掉这个窗口了。");
                else Say("配对成功但连接失败：填一下页面顶部显示的「连接端口」再点「配对并连接」。");
            }
            else
            {
                Say("配对成功。还需要连接端口：手机页面上「IP 地址和端口」里的那个数字，填进「连接端口」再点一次。");
            }
            Refresh();
        };

        // 关闭按钮：先声明变量再赋值，按钮回调才能拿到窗口实例
        Window? shell = null;
        body.Children.Add(ModalShell.Buttons(("关闭", false, () => shell?.Close())));
        shell = ModalShell.Create(owner, "连接 Android 设备", 620, body);
        shell.Loaded += (_, _) =>
        {
            if (adb == null) Say("没找到 adb，先装 Android SDK 或把 platform-tools 加进 PATH。");
            else Refresh();
        };
        return shell;
    }

    private static Button SmallButton(string text) => new()
    {
        Content = text,
        MinWidth = 76,
        Height = 28,
        Margin = new Thickness(0, 0, 8, 0),
        Padding = new Thickness(12, 3, 12, 3),
        Cursor = System.Windows.Input.Cursors.Hand,
        Style = Application.Current?.TryFindResource("Btn") as Style,
    };

    private static TextBox InputBox(string hint) => new()
    {
        MinWidth = 80,
        Height = 28,
        Padding = new Thickness(6, 3, 6, 3),
        Background = ModalShell.Res("InputBrush", "#18181C"),
        Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
        BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
        BorderThickness = new Thickness(1),
        ToolTip = hint,
        FontSize = 12,
    };

    private static FrameworkElement Labeled(string label, TextBox box, double width)
    {
        box.Width = width;
        var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = ModalShell.Res("TextDimBrush", "#C9C9D4"),
            Margin = new Thickness(0, 0, 0, 3),
        });
        panel.Children.Add(box);
        return panel;
    }
}
