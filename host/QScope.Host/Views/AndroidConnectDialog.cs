// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 「连接 Android 设备」窗口：**只负责把设备连上**。
///
/// 树、属性、点截图反查都在主窗口里（和 PyQt / 网页同一套）。原来这个窗口自带
/// 一棵树、一份属性表和四个操作按钮，等于把同一件事做了两遍——用户的原话是
/// "都直接用软件正常的，不要单独走一条"。现在它只留下连设备必须的东西。
///
/// 三条设计约束：
///   1. **所有 adb 调用都不许跑在 UI 线程上**。`mdns` 最长 20 秒、`pair` 30 秒、
///      装包可以几分钟——同步执行会把窗口冻住，用户以为卡死然后强杀。
///   2. **配对端口 ≠ 连接端口**。手机页面顶部是连接端口；「使用配对码配对设备」
///      弹窗里的才是配对端口，弹窗关掉即失效。这条写在界面上，不指望用户翻文档。
///   3. 二维码是**嵌在窗口里**的一小块，不另开窗口：扫一下就完成配对+连接，
///      省掉手抄 IP / 端口 / 配对码三样东西。
/// </summary>
public static partial class AndroidConnectDialog
{
    public static void Show(Window? owner, Services.AndroidWorkspace? workspace = null)
        => Build(owner, workspace).ShowDialog();

    /// <summary>只构建不显示：离屏渲染验证用。</summary>
    public static Window Build(Window? owner, Services.AndroidWorkspace? workspace = null)
    {
        var body = new StackPanel { Width = 560 };
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var text = ModalShell.Res("TextBrush", "#FFFFFF");
        var warn = ModalShell.Res("WarnBrush", "#FFB020");
        var accent = ModalShell.Res("AccentLightBrush", "#FF7A9A");

        string? adb = AndroidBridge.LocateAdb();
        var settings = AppSettings.Load();
        // 输入框 / 列表的底色一律用 PanelBrush(#26262C)：
        // 主题里并没有 InputBrush 这个资源，随手写的深色兜底会比窗口背景(#1B1B1F)还暗，
        // 控件在深色窗口里直接"消失"——离屏截图检查时才看出来。
        var devices = new List<AndroidDevice>();

        // ---- 说明 ----
        body.Children.Add(new TextBlock
        {
            Text = "安卓模式需要一台运行中的设备。真机开「开发者选项 → USB 调试」插上即可；"
                 + "也可以手机和电脑连同一个 Wi-Fi，用「无线调试」配对后连接——不用数据线。\n"
                 + "连上后关掉本窗口：主窗口里就是这台真机的控件树、属性面板和整屏截图。",
            Foreground = dim,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- adb 路径（默认收起；找不到 adb 时自动展开，那时候它才是关键信息）----
        var foldAdb = Fold(body, "adb 路径", expanded: adb == null);
        foldAdb.Children.Add(new TextBlock
        {
            Text = adb ?? "⚠ 没找到 adb.exe。装了 Android SDK 或 Android Studio 后，"
                        + "把 platform-tools 所在目录加入 PATH，或设置 ANDROID_HOME。",
            Foreground = adb == null ? warn : text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        // ---- 工程目录（收起：只有要回写源码时才需要）----
        var foldProject = Fold(body, "工程目录（回写源码用）", expanded: false);
        var projectBox = InputBox("Android 工程根目录（含 settings.gradle）");
        projectBox.Width = 300;
        // 回填上次的工程目录：目录已经不在了就不填，省得用户对着一条失效路径发懵
        if (!string.IsNullOrWhiteSpace(settings.AndroidProject)
            && Directory.Exists(settings.AndroidProject))
            projectBox.Text = settings.AndroidProject;
        var projectRow = new StackPanel { Orientation = Orientation.Horizontal };
        var btnPickProject = SmallButton("浏览…");
        var btnIndex = SmallButton("建索引");
        projectRow.Children.Add(projectBox);
        projectRow.Children.Add(btnPickProject);
        projectRow.Children.Add(btnIndex);
        foldProject.Children.Add(projectRow);
        var indexStatus = new TextBlock
        {
            Text = "选中工程后建一次索引，才能把控件 id 映射回布局 XML。",
            Foreground = dim,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        foldProject.Children.Add(indexStatus);

        // ---- 设备列表 ----
        body.Children.Add(ModalShell.Section("发现的设备"));
        var list = new ListBox
        {
            Height = 96,
            Background = ModalShell.Res("PanelBrush", "#26262C"),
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

        // ---- 二维码配对（内嵌的一小块；这是首选路径）----
        body.Children.Add(ModalShell.Section("扫码配对（无线）"));
        string service = AndroidQrPairing.NewService();
        string code = AndroidQrPairing.NewCode();

        var qrImage = new Image
        {
            Width = 140,
            Height = 140,
            Stretch = Stretch.Uniform,
            Source = RenderQr(AndroidQrPairing.Payload(service, code)),
        };
        RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);
        var qrBox = new Border
        {
            Background = Brushes.White,       // 深色窗口里直接贴二维码会缺静区，扫不出来
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Top,
            Child = qrImage,
        };

        var qrRight = new StackPanel { Margin = new Thickness(12, 0, 0, 0), Width = 360 };
        qrRight.Children.Add(new TextBlock
        {
            Text = "手机：开发者选项 → 无线调试 →「使用二维码配对设备」，扫左边的码。\n"
                 + "扫完自动配对并连接，不用手输 IP、端口和配对码。",
            Foreground = dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
        });
        var qrCodes = new TextBlock
        {
            Text = $"服务名 {service}\n配对码 {code}",
            Foreground = dim,
            FontFamily = new FontFamily("Cascadia Mono,Consolas"),
            FontSize = 10.5,
            Margin = new Thickness(0, 6, 0, 6),
        };
        qrRight.Children.Add(qrCodes);
        var qrStatus = new TextBlock
        {
            Text = adb == null ? "没找到 adb，无法配对。" : "准备中…",
            Foreground = accent, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
        };
        qrRight.Children.Add(qrStatus);
        var btnNewQr = SmallButton("换一张码");
        btnNewQr.Margin = new Thickness(0, 8, 0, 0);
        btnNewQr.HorizontalAlignment = HorizontalAlignment.Left;
        qrRight.Children.Add(btnNewQr);

        var qrRow = new StackPanel { Orientation = Orientation.Horizontal };
        qrRow.Children.Add(qrBox);
        qrRow.Children.Add(qrRight);
        body.Children.Add(qrRow);

        // ---- 手动填写（二维码扫不出来时的兜底）----
        var foldManual = Fold(body, "手动填写配对码（二维码扫不出来时用）", expanded: false);
        foldManual.Children.Add(new TextBlock
        {
            Text = "手机上「使用配对码配对设备」，弹窗里有 IP、配对端口和 6 位码（弹窗关掉就失效）。"
                 + "页面顶部那个「IP 地址和端口」是连接端口，别填到这里。",
            Foreground = dim,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });

        var hostBox = InputBox("192.168.0.x");
        // 只预填 IP：无线调试的端口每次重开都会变，填进去反而误导
        hostBox.Text = settings.AndroidLastHost ?? "";
        var pairPortBox = InputBox("配对端口");
        var codeBox = InputBox("6 位配对码");
        var manualRow = new StackPanel { Orientation = Orientation.Horizontal };
        manualRow.Children.Add(Labeled("IP", hostBox, 150));
        manualRow.Children.Add(Labeled("配对端口", pairPortBox, 84));
        manualRow.Children.Add(Labeled("配对码", codeBox, 84));
        foldManual.Children.Add(manualRow);

        var connectBox = InputBox("页面上显示的那个");
        var connRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        connRow.Children.Add(Labeled("连接端口", connectBox, 110));
        var btnPair = SmallButton("配对");
        btnPair.Margin = new Thickness(8, 16, 0, 0);
        var btnConnectManual = SmallButton("连接");
        btnConnectManual.Margin = new Thickness(8, 16, 0, 0);
        connRow.Children.Add(btnPair);
        connRow.Children.Add(btnConnectManual);
        foldManual.Children.Add(connRow);

        // ---- 安装 APK（对设备的操作，留在连接窗口里）----
        body.Children.Add(ModalShell.Section("安装测试包"));
        var installRow = new StackPanel { Orientation = Orientation.Horizontal };
        var btnInstall = SmallButton("安装 APK…");
        installRow.Children.Add(btnInstall);
        installRow.Children.Add(new TextBlock
        {
            Text = "装完在手机上打开应用，再回主窗口点「刷新」抓树。",
            Foreground = dim, FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
        body.Children.Add(installRow);

        // ---- 驱动设备（收起：不常用，但展开就能直接操作手机）----
        var foldDrive = Fold(body, "驱动设备（真实触摸 / 按键分发）", expanded: false);
        var textBox = InputBox("要输入的文本（仅 ASCII）");
        textBox.Width = 300;
        var inputRow = new StackPanel { Orientation = Orientation.Horizontal };
        var btnType = SmallButton("发送文本");
        inputRow.Children.Add(textBox);
        inputRow.Children.Add(btnType);
        foldDrive.Children.Add(inputRow);

        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnBack = SmallButton("返回");
        var btnHome = SmallButton("主页");
        var btnRecents = SmallButton("最近");
        var btnEnter = SmallButton("回车");
        var btnDelete = SmallButton("退格");
        foreach (var b in new[] { btnBack, btnHome, btnRecents, btnEnter, btnDelete })
            keyRow.Children.Add(b);
        foldDrive.Children.Add(keyRow);

        var swipeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnScrollUp = SmallButton("上滑");
        var btnScrollDown = SmallButton("下滑");
        var btnNight = SmallButton("深色");
        var btnLight = SmallButton("浅色");
        foreach (var b in new[] { btnScrollUp, btnScrollDown, btnNight, btnLight })
            swipeRow.Children.Add(b);
        foldDrive.Children.Add(swipeRow);

        // ---- 日志（收起：出问题才展开看）----
        var foldLog = Fold(body, "日志", expanded: false);
        var log = new TextBox
        {
            Height = 84,
            IsReadOnly = true,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = ModalShell.Res("PanelBrush", "#26262C"),
            Foreground = dim,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
            FontFamily = new FontFamily("Cascadia Mono,Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
        };
        foldLog.Children.Add(log);

        // 状态行：日志收起时用户看不到任何反馈，会以为按钮没反应。
        var statusLine = new TextBlock
        {
            Text = "就绪。",
            Foreground = dim,
            FontSize = 11.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 20,
            Margin = new Thickness(0, 8, 0, 0),
        };
        body.Children.Add(statusLine);

        void Say(string message)
        {
            log.AppendText((log.Text.Length > 0 ? "\n" : "") + message);
            log.ScrollToEnd();
            string last = message.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? message;
            statusLine.Text = last.Trim();
        }

        string? SelectedSerial() => (list.SelectedItem as ListBoxItem)?.Tag as string;

        // 没选中时退回第一台在线设备，但要**让用户看见**：多设备场景下默默抓一台，
        // 结果"点了半天发现操作的是另一台手机"是最难查的问题。
        string? TargetSerial()
        {
            string? selected = SelectedSerial();
            if (selected != null) return selected;
            var online = devices.Where(d => d.IsOnline).ToList();
            if (online.Count == 0) return null;
            if (list.Items.Count > 0 && list.SelectedIndex < 0) list.SelectedIndex = 0;
            return online[0].Serial;
        }

        // ---------------- 异步执行外壳 ----------------
        async void RunAsync(Button trigger, string what, Action work)
        {
            var buttons = new[]
            {
                btnRefresh, btnConnect, btnDisconnect, btnPair, btnConnectManual,
                btnInstall, btnPickProject, btnIndex,
                btnType, btnBack, btnHome, btnRecents, btnEnter, btnDelete,
                btnScrollUp, btnScrollDown, btnNight, btnLight,
            };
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

        // ---------------- 连上就核对「设备上的包 vs 工程里的构建」 ----------------
        // 这一步是为了堵住最常见的一种"假故障"：手机上装的是旧版本（或者根本没装），
        // 抓出来的树跟源码对不上，改完属性回写也不生效，用户会以为 QScope 改不动。
        void CheckAndOfferInstall()
        {
            if (adb == null) return;
            string root = projectBox.Text.Trim();
            _ = Task.Run(() =>
            {
                var online = AndroidBridge.ListDevices(adb).FirstOrDefault(d => d.IsOnline);
                if (online == null) return;
                var state = AndroidAppCheck.Inspect(adb, online.Serial, root);
                OnUi(() =>
                {
                    if (string.IsNullOrEmpty(state.Package))
                    {
                        Say("已连接。工程目录里没读到 applicationId，跳过版本核对。");
                        return;
                    }
                    if (state.ApkPath == null)
                    {
                        Say($"已连接。工程里还没有构建产物（{state.Package}），先构建再安装。");
                        return;
                    }
                    if (!state.Installed)
                    {
                        Say($"设备上没有安装 {state.Package}，等你决定要不要装。");
                        if (Views.ThemedDialog.Confirm(owner, "安装测试包",
                                $"设备上没有安装这个应用：\n{state.Package}\n\n"
                                + $"本地构建：{state.LocalVersion ?? "版本未知"}\n"
                                + $"APK：{state.ApkPath}\n\n现在安装吗？",
                                okText: "安装", cancelText: "稍后"))
                            InstallApk(state.ApkPath!, online.Serial);
                        return;
                    }
                    if (state.LocalVersion != null && state.DeviceVersion != null
                        && state.LocalVersion != state.DeviceVersion)
                    {
                        Say($"{state.Package} 版本不一致（设备 {state.DeviceVersion} / 本地 {state.LocalVersion}）。");
                        if (Views.ThemedDialog.Confirm(owner, "版本不一致",
                                $"{state.Package}\n\n设备上：{state.DeviceVersion}\n本地构建：{state.LocalVersion}\n\n"
                                + "版本不一致时，抓到的树和源码可能对不上。要覆盖安装成本地版本吗？",
                                okText: "覆盖安装", cancelText: "保持现状"))
                            InstallApk(state.ApkPath!, online.Serial);
                        return;
                    }
                    Say($"{state.Package} 已安装（{state.DeviceVersion ?? state.LocalVersion ?? "版本未知"}），与本地一致。");
                });
            });
        }

        void InstallApk(string apk, string serial)
        {
            RunAsync(btnInstall, "正在安装测试包（大包可能要几十秒）", () =>
            {
                var (ok, msg) = AndroidUiDump.Install(adb!, serial, apk);
                OnUi(() => Say((ok ? "安装成功：\n" : "安装失败：\n") + msg));
            });
        }

        // ---------------- 刷新设备 ----------------
        // 刷新分两段：先出"已连接的设备"（毫秒级），再补 mDNS 发现的无线设备（可能几秒）。
        // 一次全做完再刷新的话，USB 用户也要陪着等 mDNS 扫描，白等。
        void RenderDevices(IReadOnlyList<AndroidDevice> found, IReadOnlyList<AndroidMdnsService> mdns)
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
                if (found.Any(d => d.Serial == s.Address)) continue;
                // 别写「已配对」：这只是设备广播了可连接服务，本机有没有被信任是另一回事。
                // 写成「已配对」会让用户以为点「连接选中」就该成功，失败了也不知道该去配对。
                list.Items.Add(new ListBoxItem { Content = $"无线（可连接）· {s.Address}", Tag = s.Address });
            }
        }

        btnRefresh.Click += (_, _) =>
        {
            if (adb == null) return;
            RunAsync(btnRefresh, "正在刷新设备", () =>
            {
                AndroidBridge.EnsureServer(adb);

                var found = AndroidBridge.ListDevices(adb);
                OnUi(() =>
                {
                    RenderDevices(found, Array.Empty<AndroidMdnsService>());
                    Say(found.Count == 0
                        ? "没有已连接的设备，正在扫描局域网里的无线调试…"
                        : $"已连接 {found.Count} 台，正在扫描无线设备…");
                });

                var mdns = AndroidBridge.DiscoverMdns(adb);
                OnUi(() =>
                {
                    RenderDevices(found, mdns);
                    Say(list.Items.Count == 0
                        ? "没有发现设备。检查：① USB 线插好且手机点了「允许调试」；"
                          + "或 ② 手机和电脑同一 Wi-Fi 且「无线调试」已开。"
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
                    : "USB 设备本来就连着，不需要 connect，直接点「刷新」看是否在线。");
                return;
            }
            RunAsync(btnConnect, $"正在连接 {serial}", () =>
            {
                var (ok, msg) = AndroidBridge.Connect(adb, serial);
                OnUi(() =>
                {
                    Say(msg + (ok ? "\n已连接。回到主窗口点「刷新」抓树。" : ""));
                    if (ok)
                    {
                        btnRefresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        CheckAndOfferInstall();
                    }
                });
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

        // ---------------- 二维码配对 ----------------
        CancellationTokenSource? qrCts = null;
        void RefreshQrContent()
        {
            service = AndroidQrPairing.NewService();
            code = AndroidQrPairing.NewCode();
            qrImage.Source = RenderQr(AndroidQrPairing.Payload(service, code));
            qrCodes.Text = $"服务名 {service}\n配对码 {code}";
        }

        void StartQr()
        {
            if (adb == null) return;
            qrCts?.Cancel();
            qrCts = new CancellationTokenSource();
            var token = qrCts.Token;
            string svc = service, cd = code;      // 这一张码的值，后续换码不影响在跑的这次
            qrStatus.Text = $"等待手机扫码…（最长 {AndroidQrPairing.ScanTimeoutSeconds} 秒）";
            qrStatus.Foreground = accent;
            _ = Task.Run(() =>
            {
                var (ok, msg) = AndroidQrPairing.Run(adb, svc, cd,
                    m => OnUi(() => qrStatus.Text = m), token);
                OnUi(() =>
                {
                    if (token.IsCancellationRequested) return;
                    qrStatus.Text = msg;
                    qrStatus.Foreground = ok ? accent : warn;
                    if (!ok) return;
                    Say(msg);
                    btnRefresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    CheckAndOfferInstall();   // 扫完就核对版本，缺包/旧版本立即问要不要装
                });
            });
        }

        btnNewQr.Click += (_, _) => { RefreshQrContent(); StartQr(); };

        // ---------------- 手动配对 / 连接 ----------------
        btnPair.Click += (_, _) =>
        {
            if (adb == null) return;
            string host = hostBox.Text.Trim();
            string pairAddress = AndroidBridge.ComposeHostPort(host, pairPortBox.Text.Trim());
            string pairCode = codeBox.Text.Trim();
            if (pairAddress.Length == 0 || pairCode.Length == 0)
            {
                Say("IP（或 IP:配对端口）和配对码都要填。");
                return;
            }
            RunAsync(btnPair, $"正在配对 {pairAddress}", () =>
            {
                var (ok, msg) = AndroidBridge.Pair(adb, pairAddress, pairCode);
                if (!ok) { OnUi(() => Say(msg)); return; }

                // 配对成功就把 IP 记住（端口每次都会变，不存）
                settings.AndroidLastHost = host.Split(':')[0];
                settings.Save();

                // 配对只建立信任关系，还要 connect 才能用。
                // 连接端口优先从 mDNS 找（配对成功后手机就开始广播），其次用用户填的。
                string ip = host.Split(':')[0];
                string? address;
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
                OnUi(() =>
                {
                    Say(msg + "\n" + connMsg + (connected ? "\n已连接，回主窗口点「刷新」抓树。" : ""));
                    if (connected) CheckAndOfferInstall();
                });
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
                OnUi(() =>
                {
                    Say(msg + (ok ? "\n已连接。" : ""));
                    if (ok) CheckAndOfferInstall();
                });
            });
        };

        // ---------------- 安装 APK ----------------
        btnInstall.Click += (_, _) =>
        {
            if (adb == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要安装的 APK",
                Filter = "APK (*.apk)|*.apk|所有文件 (*.*)|*.*",
            };
            // 默认指向验收工程的产物目录，省得到处找
            string guess = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "ceshiAndroid", "app", "build", "outputs", "apk", "debug");
            if (Directory.Exists(guess)) dlg.InitialDirectory = guess;
            if (dlg.ShowDialog(owner) != true) return;

            string? serial = TargetSerial();
            RunAsync(btnInstall, "正在安装（大包可能要几十秒）", () =>
            {
                var (ok, msg) = AndroidUiDump.Install(adb, serial, dlg.FileName);
                OnUi(() => Say((ok ? "安装成功：\n" : "安装失败：\n") + msg));
            });
        };

        // ---------------- 工程目录 / 布局索引 ----------------
        btnPickProject.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择 Android 工程根目录（含 settings.gradle 的那一层）",
            };
            string guess = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ceshiAndroid");
            if (Directory.Exists(guess)) dlg.InitialDirectory = guess;
            if (dlg.ShowDialog(owner) == true)
            {
                projectBox.Text = dlg.FolderName;
                settings.AndroidProject = dlg.FolderName;
                settings.Save();
            }
        };

        btnIndex.Click += (_, _) =>
        {
            string root = projectBox.Text.Trim();
            if (root.Length == 0) { Say("先选工程目录。"); return; }
            RunAsync(btnIndex, "正在建布局索引", () =>
            {
                var built = AndroidLayoutIndex.Build(root, out string message);
                if (built != null)
                {
                    settings.AndroidProject = root;
                    settings.Save();
                }
                OnUi(() =>
                {
                    indexStatus.Text = message;
                    Say(message);
                });
            });
        };

        // ---------------- 驱动设备 ----------------
        void RunDevice(string what, Func<string, (bool Ok, string Message)> action)
        {
            if (adb == null) return;
            string? serial = TargetSerial();
            if (serial == null) { Say("没有可用设备，先点「刷新」。"); return; }
            Say($"{what}…");
            _ = Task.Run(() =>
            {
                var (_, msg) = action(serial);
                OnUi(() => Say(msg));
            });
        }

        btnType.Click += (_, _) =>
        {
            if (adb == null) return;
            string payload = textBox.Text;
            if (payload.Length == 0) { Say("先输入要发送的文本。"); return; }
            if (AndroidInput.HasNonAscii(payload))
            {
                Say("`adb input text` 不支持中文/emoji，会被系统输入法静默丢弃。"
                    + "要在设备上输中文，请安装 ADBKeyboard 并切为默认输入法。");
                return;
            }
            RunDevice("发送文本", s => AndroidInput.Text(adb!, s, payload));
        };

        btnBack.Click += (_, _) => RunDevice("返回键", s => AndroidInput.Key(adb!, s, AndroidKey.Back));
        btnHome.Click += (_, _) => RunDevice("主页键", s => AndroidInput.Key(adb!, s, AndroidKey.Home));
        btnRecents.Click += (_, _) => RunDevice("最近任务", s => AndroidInput.Key(adb!, s, AndroidKey.Recents));
        btnEnter.Click += (_, _) => RunDevice("回车键", s => AndroidInput.Key(adb!, s, AndroidKey.Enter));
        btnDelete.Click += (_, _) => RunDevice("退格键", s => AndroidInput.Key(adb!, s, AndroidKey.Delete));
        btnScrollUp.Click += (_, _) => RunDevice("上滑", s => AndroidInput.Scroll(adb!, s, "up"));
        btnScrollDown.Click += (_, _) => RunDevice("下滑", s => AndroidInput.Scroll(adb!, s, "down"));
        btnNight.Click += (_, _) => RunDevice("切深色", s => AndroidSystem.NightMode(adb!, s, true));
        btnLight.Click += (_, _) => RunDevice("切浅色", s => AndroidSystem.NightMode(adb!, s, false));

        // 关闭按钮：先声明变量再赋值，回调才能拿到窗口实例
        Window? shell = null;
        body.Children.Add(ModalShell.Buttons(("关闭", false, () => shell?.Close())));
        shell = ModalShell.Create(owner, "连接 Android 设备", 620, body);

        shell.Closed += (_, _) =>
        {
            qrCts?.Cancel();
            // 把"这次连的是哪台设备 / 用哪个工程"交接给主窗口的安卓工作区
            if (workspace == null) return;
            workspace.SetProject(projectBox.Text.Trim());
            workspace.BuildIndex(out _);
            if (adb == null) return;

            // 以 adb 的**当前**状态为准：刚扫码成功时列表可能还没刷新完，
            // 只看 UI 列表会得到"明明连上了却说没设备"。
            string? serial = SelectedSerial();
            var online = AndroidBridge.ListDevices(adb).Where(d => d.IsOnline).ToList();
            if (serial == null || online.All(d => d.Serial != serial))
                serial = online.FirstOrDefault()?.Serial;
            if (serial != null) workspace.Attach(adb, serial);
        };

        shell.Loaded += (_, _) =>
        {
            if (adb == null)
            {
                Say("没找到 adb，先装 Android SDK 或把 platform-tools 加进 PATH。");
                qrStatus.Text = "没找到 adb，无法配对。";
                return;
            }
            btnRefresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            StartQr();   // 打开就开始等扫码：这是首选路径，不该还要多点一次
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

    /// <summary>
    /// 生成二维码位图。用 PngByteQRCode（纯托管）而不是 QRCoder 的 System.Drawing 渲染器：
    /// 后者依赖 GDI+，在高 DPI / 远程桌面上会糊，还多带一个原生依赖。
    /// </summary>
    private static BitmapSource? RenderQr(string payload)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            byte[] png = new PngByteQRCode(data).GetGraphic(6);
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            // 画不出来不该让整个窗口崩：状态行会说明配对失败的原因
            return null;
        }
    }
}
