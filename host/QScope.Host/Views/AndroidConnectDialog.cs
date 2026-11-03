// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using QScope.Host.Services;

namespace QScope.Host.Views;

/// <summary>
/// 「连接 Android 设备」窗口：发现 / 配对 / 只读界面树 / 截图高亮 / 远程点击。
///
/// 四条设计约束：
///   1. **所有 adb 调用都不许跑在 UI 线程上**。`mdns` 最长 20 秒、`pair` 30 秒、
///      装包可以几分钟——同步执行会把窗口冻住，用户以为卡死然后强杀。
///   2. **配对端口 ≠ 连接端口**。手机页面顶部是连接端口；「使用配对码配对设备」
///      弹窗里的才是配对端口，弹窗关掉即失效。这条写在界面上，不指望用户翻文档。
///   3. 界面树是 **uiautomator 无障碍树**：只有 text / resource-id / class / bounds，
///      没有字号颜色，也不能改。定位是"先看见结构"，改与回写是第二阶段。
///   4. 搜索过滤**保留命中节点的祖先链**（见 AndroidUiTree.Filter 的注释）——
///      只留命中节点会让树失去层级，用户反而不知道它在哪个卡片里。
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
        var accent = ModalShell.Res("AccentLightBrush", "#FF7A9A");

        string? adb = AndroidBridge.LocateAdb();
        var settings = AppSettings.Load();
        // 输入框 / 列表 / 树的底色一律用 PanelBrush(#26262C)：
        // 主题里并没有 InputBrush 这个资源，随手写的深色兜底会比窗口背景(#1B1B1F)还暗，
        // 控件在深色窗口里直接"消失"——离屏截图检查时才看出来。
        var devices = new List<AndroidDevice>();

        // 已抓取的完整树与当前显示的树（过滤只影响后者，清空关键字能立刻恢复）
        var cachedRoots = new List<AndroidUiNode>();
        var shownRoots = new List<AndroidUiNode>();
        // 节点总数只在抓取时算一次：CountNodes 内部是递归迭代器，上千节点时
        // 每次调用都会产生上千个迭代器对象，绝不能放在"每敲一个键"的路径上。
        int cachedNodeCount = 0;

        // ---- 说明 ----
        body.Children.Add(new TextBlock
        {
            Text = "安卓模式需要一台运行中的设备。真机开「开发者选项 → USB 调试」插上即可；"
                 + "也可以手机和电脑连同一个 Wi-Fi，用「无线调试」配对后连接——不用数据线。",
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
            && System.IO.Directory.Exists(settings.AndroidProject))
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
        AndroidLayoutIndex? layoutIndex = null;

        // ---- 设备列表 ----
        body.Children.Add(ModalShell.Section("发现的设备"));
        var list = new ListBox
        {
            // 列表高度收到 96：设备通常就一两台，留 120 是给"看一眼"用的空间，
            // 而整个窗口在 1080p 上已经很紧张了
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
        // 只预填 IP：无线调试的端口每次重开都会变，填进去反而误导
        hostBox.Text = settings.AndroidLastHost ?? "";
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

        var searchBox = InputBox("按文字 / id / 类名过滤");
        searchBox.Width = 200;
        var uiRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var searchLabel = new TextBlock
        {
            Text = "搜索",
            Foreground = dim,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var btnGrab = SmallButton("抓取界面");
        var btnShot = SmallButton("截图");
        var btnInstall = SmallButton("安装 APK…");
        uiRow.Children.Add(searchLabel);
        uiRow.Children.Add(searchBox);
        uiRow.Children.Add(btnGrab);
        uiRow.Children.Add(btnShot);
        uiRow.Children.Add(btnInstall);
        body.Children.Add(uiRow);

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
            Height = 150,
            Background = ModalShell.Res("PanelBrush", "#26262C"),
            Foreground = text,
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
        };
        body.Children.Add(tree);

        // 截图 + 选中高亮框：Grid 里叠一层 Canvas，框的位置按 bounds × 缩放算
        var previewGrid = new Grid { Height = 0, Margin = new Thickness(0, 6, 0, 0) };
        var preview = new Image { Stretch = Stretch.Uniform };
        var overlay = new Canvas();
        var mark = new Rectangle
        {
            Stroke = accent,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x32, 0x96)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        overlay.Children.Add(mark);
        previewGrid.Children.Add(preview);
        previewGrid.Children.Add(overlay);
        body.Children.Add(previewGrid);

        var propsHost = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(new Border
        {
            Background = ModalShell.Res("PanelBrush", "#26262C"),
            BorderBrush = ModalShell.Res("BorderBrush", "#45454F"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = propsHost,
        });

        var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var btnTap = SmallButton("点击控件");
        var btnLongPress = SmallButton("长按控件");
        var btnCopy = SmallButton("复制属性");
        var btnProps = SmallButton("改属性…");
        actRow.Children.Add(btnTap);
        actRow.Children.Add(btnLongPress);
        actRow.Children.Add(btnCopy);
        actRow.Children.Add(btnProps);
        body.Children.Add(actRow);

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
        // 这里永远显示最后一条消息，完整历史留在折叠的日志里。
        var statusLine = new TextBlock
        {
            Text = "就绪。",
            Foreground = dim,
            FontSize = 11.5,
            // 单行 + 省略号：状态行只说"最后发生了什么"，多行会把刚省下的高度又吃回去。
            // 注意 TextTrimming 只在 NoWrap 下才生效——Wrap + MaxHeight 只是硬裁，没有省略号。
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
            // 只取最后一行进状态栏：多行消息（adb 原始输出）塞一行会把窗口撑高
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

        AndroidUiNode? SelectedNode() => (tree.SelectedItem as TreeViewItem)?.Tag as AndroidUiNode;

        // ---------------- 树与属性 ----------------
        void RebuildTree()
        {
            tree.Items.Clear();
            shownRoots = AndroidUiTree.Filter(cachedRoots, searchBox.Text);
            foreach (var node in shownRoots) tree.Items.Add(BuildItem(node, 0));
            int total = cachedNodeCount;
            int shown = AndroidUiDump.CountNodes(shownRoots);
            uiStatus.Text = cachedRoots.Count == 0
                ? "点「抓取界面」读取手机当前屏幕的控件树（不含字号/颜色）。"
                : (shown == total
                    ? $"共 {cachedRoots.Count} 个顶层窗口 / {total} 个节点。"
                    : $"过滤后 {shown} / {total} 个节点（已保留命中节点的上级层级）。");
        }

        void ShowProps(AndroidUiNode? node)
        {
            propsHost.Children.Clear();
            var rows = AndroidUiTree.Properties(node);
            if (rows.Count == 0)
            {
                propsHost.Children.Add(new TextBlock
                {
                    Text = "在树里选一个节点，这里显示它的属性。",
                    Foreground = dim,
                    FontSize = 11.5,
                });
                return;
            }
            foreach (var (key, value) in rows)
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var k = new TextBlock
                {
                    Text = key,
                    Width = 96,
                    Foreground = dim,
                    FontSize = 11.5,
                };
                DockPanel.SetDock(k, Dock.Left);
                var v = new TextBlock
                {
                    Text = value,
                    Foreground = text,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                };
                row.Children.Add(k);
                row.Children.Add(v);
                propsHost.Children.Add(row);
            }
        }

        // 高亮框：截图按 Uniform 缩放后会居中留黑边，位置要按"实际绘制区域"换算，
        // 直接用控件宽高会把框画偏。
        void ShowMark(AndroidUiNode? node)
        {
            if (node == null || preview.Source is not BitmapImage bmp
                || preview.ActualWidth <= 1 || preview.ActualHeight <= 1)
            {
                mark.Visibility = Visibility.Collapsed;
                return;
            }
            double scale = Math.Min(preview.ActualWidth / bmp.PixelWidth,
                                    preview.ActualHeight / bmp.PixelHeight);
            double contentW = bmp.PixelWidth * scale;
            double contentH = bmp.PixelHeight * scale;
            double offsetX = (preview.ActualWidth - contentW) / 2;
            double offsetY = (preview.ActualHeight - contentH) / 2;

            Canvas.SetLeft(mark, offsetX + node.Left * scale);
            Canvas.SetTop(mark, offsetY + node.Top * scale);
            mark.Width = Math.Max(2, node.Width * scale);
            mark.Height = Math.Max(2, node.Height * scale);
            mark.Visibility = Visibility.Visible;
        }

        tree.SelectedItemChanged += (_, e) =>
        {
            var node = (e.NewValue as TreeViewItem)?.Tag as AndroidUiNode;
            ShowProps(node);
            ShowMark(node);
        };

        preview.SizeChanged += (_, _) => ShowMark(SelectedNode());

        // ---------------- 点截图反查控件 ----------------
        // 把截图坐标换算回设备坐标（要减掉 Uniform 留的黑边），再用 bounds 命中测试。
        // 这样"看见哪儿点哪儿"，比在树里按层级找快得多。
        TreeViewItem? FindItem(ItemsControl parent, AndroidUiNode target)
        {
            foreach (object obj in parent.Items)
            {
                if (obj is not TreeViewItem item) continue;
                if (ReferenceEquals(item.Tag, target)) return item;
                var hit = FindItem(item, target);
                if (hit != null) return hit;
            }
            return null;
        }

        void SelectNode(AndroidUiNode node)
        {
            var item = FindItem(tree, node);
            if (item == null) return;
            // 展开所有祖先，否则选中的节点会被折叠着看不见
            var parent = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
            while (parent != null)
            {
                parent.IsExpanded = true;
                parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem;
            }
            item.IsSelected = true;
            item.BringIntoView();
        }

        previewGrid.MouseLeftButtonDown += (_, e) =>
        {
            if (preview.Source is not BitmapImage bmp
                || preview.ActualWidth <= 1 || preview.ActualHeight <= 1) return;

            double scale = Math.Min(preview.ActualWidth / bmp.PixelWidth,
                                    preview.ActualHeight / bmp.PixelHeight);
            if (scale <= 0) return;
            double offsetX = (preview.ActualWidth - bmp.PixelWidth * scale) / 2;
            double offsetY = (preview.ActualHeight - bmp.PixelHeight * scale) / 2;

            var pt = e.GetPosition(preview);
            int dx = (int)((pt.X - offsetX) / scale);
            int dy = (int)((pt.Y - offsetY) / scale);
            if (dx < 0 || dy < 0 || dx >= bmp.PixelWidth || dy >= bmp.PixelHeight) return;

            var node = AndroidUiTree.HitTest(shownRoots, dx, dy);
            if (node == null) { Say($"点 ({dx}, {dy}) 没命中任何控件。"); return; }
            SelectNode(node);
            Say($"点 ({dx}, {dy}) → {node.Label}");
        };

        // 搜索：本地过滤已抓取的树（不重新 dump）。加 220ms 防抖——
        // 每敲一个字符就克隆整棵树 + 重建全部 TreeViewItem，页面上千节点时会明显卡顿。
        // 220ms 是"停顿一下"和"不觉得迟钝"之间的常用折中；连续输入只在最后一次停顿后重建。
        var searchDebounce = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220),
        };
        searchDebounce.Tick += (_, _) =>
        {
            searchDebounce.Stop();
            RebuildTree();
        };
        searchBox.TextChanged += (_, _) =>
        {
            // 小树（<200 节点）重建是毫秒级，直接做——否则用户要为 220ms 的等待买单，
            // 打字时会觉得"输入框有点滞"。只有大页面才值得防抖。
            if (cachedNodeCount < 200)
            {
                searchDebounce.Stop();
                RebuildTree();
                return;
            }
            searchDebounce.Stop();   // 重置计时
            searchDebounce.Start();
        };

        // ---------------- 异步执行外壳 ----------------
        // 禁用按钮 → 后台跑 → 恢复按钮。async void 必须自带 try/catch，否则异常崩进程。
        async void RunAsync(Button trigger, string what, Action work)
        {
            var buttons = new[]
            {
                btnRefresh, btnConnect, btnDisconnect, btnPair, btnConnectManual,
                btnGrab, btnShot, btnInstall, btnTap, btnLongPress, btnCopy,
                btnPickProject, btnIndex, btnProps,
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

        // 抓取与截图各抽一份，供"点击之后自动刷新"复用
        void GrabUiInline(string serial)
        {
            var (xml, message) = AndroidUiDump.Dump(adb!, serial);
            if (xml == null) { OnUi(() => Say(message)); return; }
            var roots = AndroidUiDump.Parse(xml);
            int count = AndroidUiDump.CountNodes(roots);
            // 顺手落一份快照给 MCP：用户手动抓一次，AI 那边也能看到同一份界面，
            // 不用再单独触发一次 android_grab（省一次 1~2 秒的 dump）
            AndroidMcpBridge.WriteSnapshot(serial, null, roots, Services.McpSession.Token);
            OnUi(() =>
            {
                cachedRoots = roots;
                cachedNodeCount = count;
                RebuildTree();
                Say($"抓取成功：{count} 个节点。");
            });
        }

        void ShotInline(string serial)
        {
            byte[]? png = AndroidUiDump.Screenshot(adb!, serial);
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
                previewGrid.Height = 200;
                ShowMark(SelectedNode());
                Say($"截图 {bmp.PixelWidth}×{bmp.PixelHeight}（{png.Length / 1024} KB）。");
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
                list.Items.Add(new ListBoxItem { Content = $"无线（已配对）· {s.Address}", Tag = s.Address });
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

                // 配对成功就把 IP 记住（端口每次都会变，不存）
                settings.AndroidLastHost = host.Split(':')[0];
                settings.Save();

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
            RunAsync(btnGrab, "正在抓取界面", () => GrabUiInline(serial));
        };

        btnShot.Click += (_, _) =>
        {
            if (adb == null) return;
            string? serial = TargetSerial();
            if (serial == null) { Say("没有可用设备，先点「刷新」。"); return; }
            RunAsync(btnShot, "正在截图", () => ShotInline(serial));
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

        // ---------------- 远程操作 ----------------
        // 点完自动重抓 + 重截图：不然用户"点了一下没反应"，还得自己再点两次刷新
        btnTap.Click += (_, _) =>
        {
            if (adb == null) return;
            var node = SelectedNode();
            string? serial = TargetSerial();
            if (node == null || serial == null) { Say("先在树里选一个节点。"); return; }
            int cx = node.Left + node.Width / 2, cy = node.Top + node.Height / 2;
            RunAsync(btnTap, $"正在点击 ({cx}, {cy})", () =>
            {
                var (ok, msg) = AndroidUiDump.Tap(adb, serial, cx, cy);
                OnUi(() => Say(msg));
                if (!ok) return;
                Thread.Sleep(400);          // 等界面响应再抓，否则拿到的还是旧画面
                GrabUiInline(serial);
                ShotInline(serial);
            });
        };

        btnLongPress.Click += (_, _) =>
        {
            if (adb == null) return;
            var node = SelectedNode();
            string? serial = TargetSerial();
            if (node == null || serial == null) { Say("先在树里选一个节点。"); return; }
            int cx = node.Left + node.Width / 2, cy = node.Top + node.Height / 2;
            RunAsync(btnLongPress, $"正在长按 ({cx}, {cy})", () =>
            {
                var (ok, msg) = AndroidUiDump.LongPress(adb, serial, cx, cy);
                OnUi(() => Say(msg));
                if (!ok) return;
                Thread.Sleep(600);
                GrabUiInline(serial);
                ShotInline(serial);
            });
        };

        btnCopy.Click += (_, _) =>
        {
            var node = SelectedNode();
            if (node == null) { Say("先在树里选一个节点。"); return; }
            string content = AndroidUiTree.Describe(node);
            try
            {
                Clipboard.SetText(content);
                Say("属性已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                Say("复制失败：" + ex.Message);
            }
        };

        // ---------------- 工程目录 / 布局索引 / 改属性 ----------------
        btnPickProject.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择 Android 工程根目录（含 settings.gradle 的那一层）",
            };
            // 默认指向桌面上的验收工程，省得每次翻目录
            string guess = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ceshiAndroid");
            if (System.IO.Directory.Exists(guess)) dlg.InitialDirectory = guess;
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
                    // 索引成功说明这个目录是可用的，记下来下次直接回填
                    settings.AndroidProject = root;
                    settings.Save();
                }
                OnUi(() =>
                {
                    layoutIndex = built;
                    indexStatus.Text = message;
                    Say(message);
                });
            });
        };

        btnProps.Click += (_, _) =>
        {
            var node = SelectedNode();
            if (node == null) { Say("先在树里选一个节点。"); return; }
            if (string.IsNullOrEmpty(node.ShortId))
            {
                Say("这个节点没有 resource-id，映射不到布局里的元素，改不了源码。");
                return;
            }
            if (layoutIndex == null)
            {
                Say("先选工程目录并点「建索引」——不然不知道这个控件定义在哪个布局里。");
                return;
            }
            AndroidPropsDialog.Show(owner, node.ShortId, layoutIndex, adb, TargetSerial());
        };

        // ---------------- 驱动设备 ----------------
        // 统一：取目标设备 → 后台执行 → 回写日志 →（可选）自动重抓+重截。
        // 不自动刷新的话，用户点完"返回"看到画面还是旧的，会以为没生效。
        void RunDevice(Button trigger, string what, Func<string, (bool Ok, string Message)> action,
                       bool refresh = false)
        {
            if (adb == null) return;
            string? serial = TargetSerial();
            if (serial == null) { Say("没有可用设备，先点「刷新」。"); return; }
            RunAsync(trigger, what, () =>
            {
                var (ok, msg) = action(serial);
                OnUi(() => Say(msg));
                if (!ok || !refresh) return;
                Thread.Sleep(300);          // 等界面动画落定，否则抓到的是旧画面
                GrabUiInline(serial);
                ShotInline(serial);
            });
        }

        btnType.Click += (_, _) =>
        {
            if (adb == null) return;
            string payload = textBox.Text;
            if (payload.Length == 0) { Say("先输入要发送的文本。"); return; }
            // 先点一下选中的控件让它获得焦点，否则文本会发到别处、或者哪儿都不发
            var focusTarget = SelectedNode();
            RunDevice(btnType, "发送文本", serial =>
            {
                if (focusTarget != null)
                {
                    AndroidUiDump.Tap(adb, serial,
                        focusTarget.Left + focusTarget.Width / 2,
                        focusTarget.Top + focusTarget.Height / 2);
                    Thread.Sleep(300);
                }
                return AndroidInput.Text(adb, serial, payload);
            }, refresh: true);
        };

        btnBack.Click += (_, _) => RunDevice(btnBack, "返回键",
            s => AndroidInput.Key(adb!, s, AndroidKey.Back), true);
        btnHome.Click += (_, _) => RunDevice(btnHome, "主页键",
            s => AndroidInput.Key(adb!, s, AndroidKey.Home), true);
        btnRecents.Click += (_, _) => RunDevice(btnRecents, "最近任务",
            s => AndroidInput.Key(adb!, s, AndroidKey.Recents), true);
        btnEnter.Click += (_, _) => RunDevice(btnEnter, "回车键",
            s => AndroidInput.Key(adb!, s, AndroidKey.Enter), true);
        btnDelete.Click += (_, _) => RunDevice(btnDelete, "退格键",
            s => AndroidInput.Key(adb!, s, AndroidKey.Delete), true);

        btnScrollUp.Click += (_, _) => RunDevice(btnScrollUp, "上滑",
            s => AndroidInput.Scroll(adb!, s, "up"), true);
        btnScrollDown.Click += (_, _) => RunDevice(btnScrollDown, "下滑",
            s => AndroidInput.Scroll(adb!, s, "down"), true);

        // 夜间模式是少数几个"运行时真能改"的外观项——不需要重新编译，
        // 正好补上"改属性要重建"这个限制下的即时反馈缺口。
        btnNight.Click += (_, _) => RunDevice(btnNight, "切深色",
            s => AndroidSystem.NightMode(adb!, s, true), true);
        btnLight.Click += (_, _) => RunDevice(btnLight, "切浅色",
            s => AndroidSystem.NightMode(adb!, s, false), true);

        // 关闭按钮：先声明变量再赋值，回调才能拿到窗口实例
        Window? shell = null;
        body.Children.Add(ModalShell.Buttons(("关闭", false, () => shell?.Close())));
        shell = ModalShell.Create(owner, "连接 Android 设备", 620, body);
        // 窗口关了还留着定时器，会在关闭后再触发一次重建（对象还活着，不至于崩，
        // 但白白做一次上千节点的重建）
        shell.Closed += (_, _) => searchDebounce.Stop();
        ShowProps(null);   // 构建完就给占位提示：不然属性区是一条空边线
        shell.Loaded += (_, _) =>
        {
            ShowProps(null);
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
        // 输入框比面板再亮一档、边框也更明确：只靠 #26262C 在深色窗口里几乎看不出边界，
        // 用户会以为那里是空白区域而不是一个可以点进去的框。
        Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x38)),
        Foreground = ModalShell.Res("TextBrush", "#FFFFFF"),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x66)),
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

    /// <summary>
    /// 可折叠分区：标题行点一下展开/收起，返回内容面板，往里加子元素即可。
    ///
    /// 为什么不用 WPF 自带的 Expander：默认模板是浅色 chrome，套在深色主题里
    /// 会露出一块白，还得去改 ControlTemplate。这个窗口本来就有 1200+ px 高，
    /// 折叠是为了让它短一点，不该为此再引入一个样式坑。
    /// 用 TextBlock 而不是 Button 做标题：没有按钮 chrome、不吃焦点、颜色直接可控。
    /// </summary>
    private static StackPanel Fold(StackPanel parent, string title, bool expanded)
    {
        var dim = ModalShell.Res("TextDimBrush", "#C9C9D4");
        var content = new StackPanel
        {
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 2),
        };
        var head = new TextBlock
        {
            Text = (expanded ? "▾  " : "▸  ") + title,
            Foreground = dim,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 12, 0, 4),
        };
        head.MouseLeftButtonUp += (_, _) =>
        {
            bool open = content.Visibility != Visibility.Visible;
            content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            head.Text = (open ? "▾  " : "▸  ") + title;
        };
        parent.Children.Add(head);
        parent.Children.Add(content);
        return content;
    }
}
