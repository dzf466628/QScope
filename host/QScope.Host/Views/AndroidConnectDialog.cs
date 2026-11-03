// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 「连接 Android 设备」窗口：局域网发现 + 手动配对 + 只读界面树。
///
/// 三条设计约束：
///   1. **所有 adb 调用都不许跑在 UI 线程上**。`adb mdns services` 最长 20 秒、
///      pair 30 秒、装 APK 可以几分钟——同步执行会把窗口冻住，用户以为卡死然后强杀。
///      全部走 Task.Run + 按钮禁用 + 日志里写"正在…"。
///   2. **配对端口 ≠ 连接端口**。手机「无线调试」页面顶部显示的是连接端口；
///      点进「使用配对码配对设备」弹窗里的才是配对端口，且弹窗关了即失效。
///      这个坑写在界面上，不指望用户翻文档。
///   3. 界面树这一版是 **uiautomator 无障碍树**：只有 text / resource-id / class / bounds，
///      没有字号颜色。定位是"先看见结构"，样式与实时改属于第二阶段。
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
        var devices = new List<AndroidDevice>();

        // ---- 说明 ----
        body.Children.Add(new TextBlock
        {
            Text = "安卓模式需要一台运行中的设备。真机开「开发者选项 → USB 调试」插上即可；"
                 + "也可以手机和电脑连同一个 Wi-Fi，用「无线调试」配对后连接——不用数据线。",
            Foreground = dim,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- adb ----
        body.Children.Add(ModalShell.Section("adb"));
        body.Children.Add(new TextBlock
        {
            Text = adb ?? "⚠ 没找到 adb.exe。装了 Android SDK 或 Android Studio 后，"
                        + "把 platform-tools 所在目录加入 PATH，或设置 ANDROID_HOME。",
            Foreground = adb == null ? warn : text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- 设备列表 ----
        body.Children.Add(ModalShell.Section("发现的设备"));
        var list = new ListBox
        {
            Height = 132,
            Background = ModalShell.Res("InputBrush", "#18181C"),
            Foreground = text,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
        };
        body.Children.Add(list);

        var deviceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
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
                 + "弹窗关掉就失效，要重新打开。页面顶部那个「IP 地址和端口」是连接端口，别填到这里。",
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
        manualRow.Children.Add(Labeled("配对端口", pairPortBox, 84));
        manualRow.Children.Add(Labeled("配对码", codeBox, 84));
        body.Children.Add(manualRow);

        var connectBox = InputBox("页面上显示的那个");
        var connRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        connRow.Children.Add(Labeled("连接端口", connectBox, 110));
        var btnPair = SmallButton("配对");
        btnPair.Margin = new Thickness(8, 16, 0, 0);
        var btnConnectManual = SmallButton("连接");
        btnConnectManual.Margin = new Thickness(8, 16, 0, 0);
        connRow.Children.Add(btnPair);
        connRow.Children.Add(btnConnectManual);
        body.Children.Add(connRow);

        // ---- 界面（只读） ----
        body.Children.Add(ModalShell.Section("界面（只读 · uiautomator 无障碍树）"));
        var uiStatus = new TextBlock
        {
            Text = "点「抓取界面」读取手机当前屏幕的控件树（不含字号/颜色）。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        };
        body.Children.Add(uiStatus);

        var tree = new TreeView
        {
            Height = 200,
            Background = ModalShell.Res("InputBrush", "#18181C"),
            Foreground = text,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
        };
        body.Children.Add(tree);

        var preview = new Image
        {
            Height = 0,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 6, 0, 0),
        };
        body.Children.Add(preview);

        var uiRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnGrab = SmallButton("抓取界面");
        var btnShot = SmallButton("截图");
        var btnInstall = SmallButton("安装 APK…");
        uiRow.Children.Add(btnGrab);
        uiRow.Children.Add(btnShot);
        uiRow.Children.Add(btnInstall);
        body.Children.Add(uiRow);

        // ---- 日志 ----
        body.Children.Add(ModalShell.Section("日志"));
        var log = new TextBox
        {
            Height = 92,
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

        string? SelectedSerial() => (list.SelectedItem as ListBoxItem)?.Tag as string;

        // 没选中时退回到第一台在线设备：临时测试场景下这几乎总是用户想要的
        string? TargetSerial() => SelectedSerial() ?? devices.FirstOrDefault(d => d.IsOnline)?.Serial;

        // ---------------- 异步执行外壳 ----------------
        // 禁用按钮 → 后台跑 → 回填日志 → 恢复按钮。
        // async void 必须自带 try/catch，否则异常直接崩进程。
        async void RunAsync(Button trigger, string what, Action work)
        {
            var buttons = new[] { btnRefresh, btnConnect, btnDisconnect, btnPair, btnConnectManual, btnGrab, btnShot, btnInstall };
            foreach (var b in buttons) b.IsEnabled = false;
            Say($"{what}…");
            try
            {
                await Task.Run(work);
            }
            catch (Exception ex)
            {
                Say($"{what}失败：{ex.Message}");
            }
            finally
            {
                foreach (var b in buttons) b.IsEnabled = true;
            }
        }

        // ---------------- 刷新设备 ----------------
        btnRefresh.Click += (_, _) =>
        {
            if (adb == null) return;
            RunAsync(btnRefresh, "正在刷新设备（mDNS 发现可能要几秒）", () =>
            {
                AndroidBridge.EnsureServer(adb);
                var found = AndroidBridge.ListDevices(adb);
                var mdns = AndroidBridge.DiscoverMdns(adb);

                // 后台线程里不能碰 UI：把结果带回 UI 线程再填
                OnUi(() =>
                {
                    devices.Clear();
                    devices.AddRange(found);
                    list.Items.Clear();
                    foreach (var d in devices)
                    {
                        string suffix = d.IsUnauthorized ? "  ← 手机上点「允许调试」才可用" : "";
                        list.Items.Add(new ListBoxItem { Content = d.Label + suffix, Tag = d.Serial });
                    }
                    foreach (var s in mdns.Where(s => s.IsConnect && s.Address.Length > 0))
                    {
                        if (devices.Any(d => d.Serial == s.Address)) continue;
                        list.Items.Add(new ListBoxItem { Content = $"无线（已配对）· {s.Address}", Tag = s.Address });
                    }
                    Say(list.Items.Count == 0
                        ? "没有发现设备。检查：① USB 线插好且手机点了「允许调试」；或 ② 同 Wi-Fi 且「无线调试」已开。"
                        : $"发现 {list.Items.Count} 个目标。");
                });
            });
        };

        btnConnect.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = SelectedSerial();
            if (serial == null) { Say("先在列表里选一个设备。"); return; }
            if (!serial.Contains(':'))
            {
                var dev = devices.FirstOrDefault(d => d.Serial == serial);
                Say(dev?.IsUnauthorized == true
                    ? "这台 USB 设备未授权：在手机上点「允许 USB 调试」。"
                    : "USB 设备本来就连着，不需要 connect，直接点「抓取界面」。");
                return;
            }
            RunAsync(btnConnect, $"正在连接 {serial}", () =>
            {
                var (ok, msg) = AndroidBridge.Connect(adb, serial);
                OnUi(() => Say(msg + (ok ? "\n已连接。" : "")));
            });
        };

        btnDisconnect.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = SelectedSerial();
            if (serial == null || !serial.Contains(':')) { Say("只有无线设备需要断开。"); return; }
            RunAsync(btnDisconnect, $"正在断开 {serial}", () =>
            {
                var (_, msg) = AndroidBridge.Disconnect(adb, serial);
                OnUi(() => Say(msg));
            });
        };

        // ---------------- 手动配对 / 连接 ----------------
        btnPair.Click += (_, _) =>
        {
            if (adb == null) return;
            string host = hostBox.Text.Trim();
            // 允许把 `192.168.0.5:37123` 整串粘进 IP 框：端口留空就用冒号后面那段
            string pairAddress = AndroidBridge.ComposeHostPort(host, pairPortBox.Text.Trim());
            string code = codeBox.Text.Trim();
            if (pairAddress.Length == 0 || code.Length == 0)
            {
                Say("IP（或 IP:配对端口）和配对码都要填。");
                return;
            }
            RunAsync(btnPair, $"正在配对 {pairAddress}", () =>
            {
                var (ok, msg) = AndroidBridge.Pair(adb, pairAddress, code);
                if (!ok) { OnUi(() => Say(msg)); return; }

                // 配对只建立信任关系，还要 connect 才能用。
                // 连接端口优先从 mDNS 找（配对成功后手机就开始广播），其次用用户填的。
                string ip = host.Split(':')[0];
                string? address = null;
                if (connectBox.Text.Trim().Length > 0)
                    address = AndroidBridge.ComposeHostPort(ip, connectBox.Text.Trim());
                else
                    address = AndroidBridge.DiscoverMdns(adb)
                        .FirstOrDefault(s => s.IsConnect && s.Address.StartsWith(ip + ":"))?.Address;

                if (address == null)
                {
                    OnUi(() => Say(msg + "\n配对成功。还需要连接端口：手机页面顶部「IP 地址和端口」"
                                       + "里的数字，填进「连接端口」再点「连接」。"));
                    return;
                }
                var (connected, connMsg) = AndroidBridge.Connect(adb, address);
                OnUi(() => Say(msg + "\n" + connMsg
                                 + (connected ? "\n已连接，可以点「抓取界面」了。" : "")));
            });
        };

        btnConnectManual.Click += (_, _) =>
        {
            if (adb == null) return;
            string ip = hostBox.Text.Trim().Split(':')[0];
            string address = AndroidBridge.ComposeHostPort(ip, connectBox.Text.Trim());
            if (address.Length == 0) { Say("填 IP 和连接端口。"); return; }
            RunAsync(btnConnectManual, $"正在连接 {address}", () =>
            {
                var (ok, msg) = AndroidBridge.Connect(adb, address);
                OnUi(() => Say(msg + (ok ? "\n已连接。" : "")));
            });
        };

        // ---------------- 抓界面 / 截图 / 装包 ----------------
        btnGrab.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = TargetSerial();
            if (serial == null) { Say("没有可用设备，先点「刷新」。"); return; }
            RunAsync(btnGrab, "正在抓取界面", () =>
            {
                var (xml, message) = AndroidUiDump.Dump(adb, serial);
                if (xml == null) { OnUi(() => Say(message)); return; }

                var roots = AndroidUiDump.Parse(xml);
                int count = AndroidUiDump.CountNodes(roots);
                OnUi(() =>
                {
                    tree.Items.Clear();
                    foreach (var node in roots) tree.Items.Add(BuildItem(node, 0));
                    uiStatus.Text = $"已抓取：{roots.Count} 个顶层窗口 / {count} 个节点（{serial}）";
                    Say(roots.Count == 0
                        ? "抓到的 XML 解析出 0 个节点——屏幕可能是空的，或 dump 被截断。"
                        : $"抓取成功：{count} 个节点。");
                });
            });
        };

        btnShot.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = TargetSerial();
            if (serial == null) { Say("没有可用设备，先点「刷新」。"); return; }
            RunAsync(btnShot, "正在截图", () =>
            {
                byte[]? png = AndroidUiDump.Screenshot(adb, serial);
                if (png == null) { OnUi(() => Say("截图失败（设备可能掉线或锁屏）。")); return; }
                OnUi(() =>
                {
                    var bmp = new BitmapImage();
                    using (var ms = new System.IO.MemoryStream(png))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;   // 立刻读进内存，流关掉也不影响
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    preview.Source = bmp;
                    preview.Height = 200;
                    Say($"截图 {bmp.PixelWidth}×{bmp.PixelHeight}（{png.Length / 1024} KB）。");
                });
            });
        };

        btnInstall.Click += (_, _) =>
        {
            if (adb == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要安装的 APK",
                Filter = "APK (*.apk)|*.apk|所有文件 (*.*)|*.*",
            };
            // 默认指向验收工程的产物目录，省得到处找
            string guess = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "ceshiAndroid", "app", "build", "outputs", "apk", "debug");
            if (System.IO.Directory.Exists(guess)) dlg.InitialDirectory = guess;
            if (dlg.ShowDialog(owner) != true) return;

            string? serial = TargetSerial();
            RunAsync(btnInstall, "正在安装（大包可能要几十秒）", () =>
            {
                var (ok, msg) = AndroidUiDump.Install(adb, serial, dlg.FileName);
                OnUi(() => Say((ok ? "安装成功：\n" : "安装失败：\n") + msg));
            });
        };

        // 关闭按钮：先声明变量再赋值，回调才能拿到窗口实例
        Window? shell = null;
        body.Children.Add(ModalShell.Buttons(("关闭", false, () => shell?.Close())));
        shell = ModalShell.Create(owner, "连接 Android 设备", 620, body);
        shell.Loaded += (_, _) =>
        {
            if (adb == null) Say("没找到 adb，先装 Android SDK 或把 platform-tools 加进 PATH。");
            else btnRefresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        };
        return shell;
    }

    /// <summary>后台线程回 UI 线程。离屏渲染（owner 为 null）时用当前 Dispatcher。</summary>
    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    private static TreeViewItem BuildItem(AndroidUiNode node, int depth)
    {
        var item = new TreeViewItem
        {
            Header = node.Label,
            IsExpanded = depth < 2,
            Tag = node,
        };
        foreach (var child in node.Children)
            item.Items.Add(BuildItem(child, depth + 1));
        return item;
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
