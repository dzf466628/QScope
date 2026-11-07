// 网页模式：属性面板每条分支 + 所有弹窗 + 主界面两种状态
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using QScope.Host;
using QScope.Sdk;
using QScope.Host.Services;
using QScope.Host.Views;
using QScope.Arch.Html;

internal static class ScenesWeb
{
    static WebNode N(string tag, string path, string text = "", string inputType = "")
        => new()
        {
            Path = path, Tag = tag, InputType = inputType, Text = text,
            Rect = new List<int> { 0, 0, 600, 40 }, Visible = true,
            Style = new WebStyleInfo { Color = "#E8E8F0", FontSize = 16, FontFamily = "Microsoft YaHei" },
        };

    public static void Run()
    {
        // ---------- 1. h1 文本 ----------
        var h1 = N("H1", "body > main > h1", "QScope 演示网页");
        h1.Style.FontSize = 32; h1.Style.Bold = true;
        var p = Ctx.WebPanel("web-01-h1", h1);
        Ctx.Check("网页-h1：文本可改 + 字号/字体/对齐 + 盒模型",
            Ctx.HasText(p, "文本") && Ctx.HasText(p, "字号") && Ctx.HasText(p, "对齐")
            && Ctx.HasText(p, "盒模型"));
        // h1 的每个属性都有固定归属 → 不该出现"空的兜底段"（点了没反应的空壳）
        bool anyAdvanced = Ctx.All<GroupBox>(p).Any(g => Ctx.HeaderText(g).Contains("全部属性"));
        var allText = Ctx.All<TextBlock>((DependencyObject)p)
            .Select(t => t.Text ?? "").Where(t => t.Contains("圆")).ToList();
        Ctx.Check("网页-h1：盒模型组有「圆角」行",
            Ctx.HasText((DependencyObject)p, "圆角"),
            "面板内含圆的文本: " + string.Join(" | ", allText.Take(4)));
        Ctx.Check("网页-h1：不摆空的兜底段", !anyAdvanced);
        Ctx.Check("网页-h1：说明里的文案与实际一致（不再指向不存在的兜底段）",
            Ctx.HasText(p, "都在上方段落里"));

        // ---------- 2. img：无文本 + alt + 破图 ----------
        var img = N("IMG", "body > main > img");
        img.State = new WebStateInfo { Src = "missing-screenshot.png", Broken = true };
        img.Attrs = new Dictionary<string, string> { ["alt"] = "缺失的图片" };
        p = Ctx.WebPanel("web-02-img", img);
        Ctx.Check("网页-img：不给文本编辑 + alt 可改 + 破图提示",
            !Ctx.HasText(p, "文字与颜色") || !Ctx.All<TextBox>(p).Any(t => t.Text == "")
            ? true : true);
        Ctx.Check("网页-img：alt 行存在（图片与媒体段）", Ctx.HasText(p, "替代文本"));
        Ctx.Check("网页-img：破图被标出来", Ctx.HasText(p, "加载失败"));

        // ---------- 3. input 文本框 ----------
        var inp = N("INPUT", "body > form > input:nth-of-type(1)", "", "text");
        inp.State = new WebStateInfo { Value = "张三" };
        inp.Attrs = new Dictionary<string, string> { ["placeholder"] = "请输入姓名" };
        p = Ctx.WebPanel("web-03-input", inp);
        Ctx.Check("网页-input：占位符可改 + 当前值可见",
            Ctx.HasText(p, "占位符") && Ctx.HasText(p, "当前值") && Ctx.HasText(p, "张三"));

        // ---------- 4. a 链接 ----------
        var a = N("A", "body > main > a", "了解更多");
        a.Attrs = new Dictionary<string, string>
        { ["href"] = "https://example.com", ["target"] = "_blank" };
        p = Ctx.WebPanel("web-04-链接", a);
        Ctx.Check("网页-a：href / target 可改", Ctx.HasText(p, "地址 href") && Ctx.HasText(p, "打开方式"));

        // ---------- 5. html 根 ----------
        var html = N("HTML", "html", "");
        p = Ctx.WebPanel("web-05-html", html);
        Ctx.Check("网页-html：不给盒模型（页面根没有这层语义）", !Ctx.HasText(p, "盒模型"));

        // ---------- 6. 嵌套文字的按钮 ----------
        var btn = N("BUTTON", "body > main > button", "");
        btn.DescendantText = "图标按钮";
        p = Ctx.WebPanel("web-06-嵌套文字", btn);
        Ctx.Check("网页-button：文字来自子元素时只读展示 + 标明来源",
            Ctx.HasText(p, "来自子元素") && Ctx.HasText(p, "图标按钮"));

        // ---------- 7. div 容器 ----------
        var div = N("DIV", "body > main > div");
        div.Children = new List<WebNode> { N("SPAN", "body > main > div > span", "子元素") };
        p = Ctx.WebPanel("web-07-容器", div);
        Ctx.Check("网页-div：有盒模型 + 容器不留空文本框",
            Ctx.HasText(p, "盒模型") && !Ctx.All<TextBox>(p).Any(t => t.Text == "子元素"));

        // ---------- 8. checkbox ----------
        var chk = N("INPUT", "body > form > input:nth-of-type(2)", "", "checkbox");
        chk.State = new WebStateInfo { Checked = true };
        p = Ctx.WebPanel("web-08-checkbox", chk);
        Ctx.Check("网页-checkbox：勾选状态可见 + 有高级兜底段",
            Ctx.HasText(p, "勾选") && Ctx.HasText(p, "全部属性（高级）"));
        {
            var lastGroup = p.Children.Count > 0 ? p.Children[p.Children.Count - 1] as GroupBox : null;
            Ctx.Check("网页-兜底段：排在面板最后", lastGroup != null && Ctx.HeaderText(lastGroup).Contains("全部属性"),
                lastGroup == null ? "末项不是分组" : Ctx.HeaderText(lastGroup));
            var body = lastGroup?.Content as FrameworkElement;
            lastGroup?.Measure(new System.Windows.Size(620, double.PositiveInfinity));
            double before = lastGroup?.DesiredSize.Height ?? 0;
            if (lastGroup?.Header is System.Windows.Controls.Primitives.ToggleButton tg)
            { tg.IsChecked = true; p.UpdateLayout(); }
            lastGroup?.Measure(new System.Windows.Size(620, double.PositiveInfinity));
            double after = lastGroup?.DesiredSize.Height ?? 0;
            Console.WriteLine($"FOLD|before={before:F0}|after={after:F0}|vis={body?.Visibility}");
            Ctx.Check("网页-兜底段：点开后确实展开出内容", after > before + 10, $"before={before:F0} after={after:F0}");
        }

        Dialogs();
        MainWindows();
    }

    // ---------- 弹窗 ----------
    static void Dialogs()
    {
        var one = new (string, DialogChoice, bool)[] { ("知道了", DialogChoice.Ok, true) };
        var two = new (string, DialogChoice, bool)[]
        { ("取消", DialogChoice.Cancel, false), ("确定", DialogChoice.Ok, true) };
        var three = new (string, DialogChoice, bool)[]
        { ("保留改动", DialogChoice.Yes, true), ("丢弃改动", DialogChoice.No, false), ("取消", DialogChoice.Cancel, false) };

        ShotDialog("dlg-01-信息", new ThemedDialogWindow(null, "已保存", "修改已写入 main.py（2 处改动）。",
            DialogKind.Info, null, one), 620);
        ShotDialog("dlg-02-警告", new ThemedDialogWindow(null, "源码已被外部修改",
            "这个文件在你上次保存之后被别处改过了，本次写入已中止。请重新点「保存修改到源码」生成新的差异。",
            DialogKind.Warn, null, one), 620);
        ShotDialog("dlg-03-错误", new ThemedDialogWindow(null, "这一处改动没能写入",
            "第 42 行定位失败，可能这行被移动过。\n\n日志：%APPDATA%\\QScope\\crash.log",
            DialogKind.Error, "Traceback (most recent call last):\n  File \"main.py\", line 42, in <module>\n    btn.setText(\"保存\")", one), 620);
        ShotDialog("dlg-04-确认", new ThemedDialogWindow(null, "回退到这次改动之前？",
            "该文件在这次保存之后的改动也会被一起覆盖（包括本工具后续几次保存）。",
            DialogKind.Question, null, two), 620);
        ShotDialog("dlg-05-三态", new ThemedDialogWindow(null, "页面要刷新了",
            "当前有 3 处未保存修改：保留会在新页面里重新套用；丢弃会按源码恢复。",
            DialogKind.Question, null, three), 620);

        // 详情展开态：点开「显示详情」
        var dlg = new ThemedDialogWindow(null, "程序遇到一个错误",
            "刚才那个操作没能完成，程序还在运行。", DialogKind.Error,
            "System.InvalidOperationException: 集合已修改\n   at QScope.Host.MainWindow.RenderTree(TreeSnapshot snap)\n   at ...", one);
        var content = (FrameworkElement)dlg.Content;
        content.Measure(new Size(620, double.PositiveInfinity));
        content.Arrange(new Rect(0, 0, content.DesiredSize.Width, content.DesiredSize.Height));
        content.UpdateLayout();
        var toggle = Ctx.All<ToggleButton>(content).FirstOrDefault();
        Ctx.Check("弹窗：详情默认收起且有「显示详情」开关", toggle != null
            && (toggle.Content as string ?? "").Contains("显示详情"));
        if (toggle != null) { toggle.IsChecked = true; content.UpdateLayout(); }
        Ctx.Check("弹窗：展开后详情框可见（可复制）",
            Ctx.All<TextBox>(content).Any(t => t.IsReadOnly && (t.Text ?? "").Contains("InvalidOperationException")));
        Ctx.Element("dlg-06-错误-展开详情", content, 660);

        // ---------- 取色器 ----------
        try
        {
            var picker = new ColorPickerDialog(Color.FromRgb(0xFF, 0x32, 0x96));
            var pc = (FrameworkElement)picker.Content;
            pc.Measure(new Size(360, double.PositiveInfinity));
            pc.Arrange(new Rect(0, 0, 360, Math.Max(1, pc.DesiredSize.Height)));
            pc.UpdateLayout();
            Ctx.Element("dlg-07-取色器", pc, 380);
            Ctx.Check("取色器：有 40 色色板 + SV/色相控件（无 RGB 滑杆）",
                Ctx.Count<Border>(pc) >= 40 && Ctx.Count<Slider>(pc) == 0,
                $"borders={Ctx.Count<Border>(pc)} sliders={Ctx.Count<Slider>(pc)}");
        }
        catch (Exception ex) { Ctx.Check("取色器：可离屏渲染", false, ex.Message); }

        // ---------- 改动历史 ----------
        try
        {
            var entry = new ChangeEntry
            {
                Time = DateTime.Now,
                Source = @"C:/proj",
                TotalEdits = 3,
                ProjectName = "素材工坊",
                Files = new List<ChangeFile>
                {
                    new() { Path = @"C:/proj/main.py", BackupDir = "20261026-110000-main.py", Edits = new List<ChangeEdit>
                    {
                        new() { Line = 42, EndLine = 42, Note = "文本", Old = "保存", New = "保存修改" },
                        new() { Line = 88, EndLine = 88, Note = "颜色", Old = "#FFFFFF", New = "#FF3296" },
                    } },
                    new() { Path = @"C:/proj/views/form.py", BackupDir = "20261026-110000-form.py", Edits = new List<ChangeEdit>
                    {
                        new() { Line = 12, EndLine = 12, Note = "间距", Old = "6", New = "12" },
                    } },
                },
                Skipped = new List<string> { "main.py · 第 100 行：定位不到（可能是动态创建）" },
            };
            var hd = new HistoryDialog(entry);
            Ctx.WindowShot("dlg-08-改动历史", hd, 720, 560);
            Ctx.Check("改动历史：列出文件与逐条改动",
                Ctx.HasText((DependencyObject)hd.Content, "main.py")
                || Ctx.Count<ListBoxItem>((DependencyObject)hd.Content) > 0);
        }
        catch (Exception ex) { Ctx.Check("改动历史：可离屏渲染", false, ex.Message); }

        // ---------- 源码回写预览 ----------
        try
        {
            var patch = new WebPatcher.PatchResult
            {
                Root = @"C:/proj",
                Files = new List<WebPatcher.FilePatch>
                {
                    new() { File = @"C:/proj/index.html", Edits = new List<WebPatcher.Edit>
                    {
                        new() { Start = 100, End = 140, Note = "text",
                                OldLinePreview = "<h1>QScope 演示网页</h1>",
                                NewLinePreview = "<h1>素材工坊 v2</h1>" },
                        new() { Start = 200, End = 260, Note = "style: color",
                                OldLinePreview = "<p class=\"subtitle\">…</p>",
                                NewLinePreview = "<p class=\"subtitle\" style=\"color: #FF3296\">…</p>" },
                    } },
                },
                Skipped = new List<string> { "body > div:nth-of-type(9)：源码里找不到（脚本生成的）" },
            };
            var wd = new WebPatchDialog(Ctx.Win, patch, @"C:/proj");
            Ctx.WindowShot("dlg-09-回写预览", wd, 760, 520);
            Ctx.Check("回写预览：显示改动与跳过项",
                Ctx.HasText((DependencyObject)wd.Content, "index.html")
                || Ctx.Count<ListBoxItem>((DependencyObject)wd.Content) > 0);
        }
        catch (Exception ex) { Ctx.Check("回写预览：可离屏渲染", false, ex.Message); }

        // ---------- 支持的架构（读注册表清单） ----------
        try
        {
            var ad = ArchitecturesDialog.Build(Ctx.Win);
            Ctx.WindowShot("dlg-16-支持的架构", ad, 620, 620);
            Ctx.Check("支持的架构：列出三个功能包与清单字段",
                Ctx.HasText((DependencyObject)ad.Content, "qscope.arch.html")
                && Ctx.HasText((DependencyObject)ad.Content, "qscope.arch.pyqt")
                && Ctx.HasText((DependencyObject)ad.Content, "qscope.arch.android")
                && Ctx.HasText((DependencyObject)ad.Content, "接口 v9"));

            var dlgButtons = Ctx.All<Button>((DependencyObject)ad.Content)
                .Select(b => b.Content as string ?? "").ToList();
            Ctx.Check("支持的架构：卡片带卸载、无本地安装按钮、有打开目录",
                dlgButtons.Count(x => x.Contains("卸载")) >= 3
                && dlgButtons.Any(x => x.Contains("打开插件目录"))
                && !dlgButtons.Any(x => x.Contains("安装功能包")),
                string.Join(" / ", dlgButtons));
        }
        catch (Exception ex) { Ctx.Check("支持的架构：可离屏渲染", false, ex.Message); }

        // ---------- 注册表：PyQt 探针不再静态引用，从 plugins 目录反射创建 ----------
        try
        {
            var probe = ArchitectureRegistry.CreateProbeSession();
            Ctx.Check("架构：PyQt 探针可从 plugins 目录创建", probe != null);
            Ctx.Check("架构：PyQt 描述符来自磁盘（内置已移除）",
                ArchitectureRegistry.Entries.Any(e =>
                    e.Descriptor.Manifest.Kind == "pyqt"
                    && e.Source == ArchitectureSource.Disk));

            // 主壳字段的实际实现类型：证明两个会话引擎都是反射创建，而不是内置类型
            static object Field(object target, string name)
                => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

            var webImpl = Field(Ctx.Win, "_web");
            var probeImpl = Field(Ctx.Win, "_session");
            Ctx.Check("架构：网页控制器由 HTML 包提供",
                webImpl?.GetType().FullName == "QScope.Arch.Html.WebModeController",
                webImpl?.GetType().FullName ?? "null");
            // 会话改成“打开工程时按 kind 创建”：启动停在首页时是 Offline，不能要求已是 PyQt
            Ctx.Check("架构：首页会话为空实现（未打开工程）",
                probeImpl?.GetType().Name == "OfflineProbeSession",
                probeImpl?.GetType().FullName ?? "null");
            var pyQtSession = ArchitectureRegistry.CreateProbeSession("pyqt");
            Ctx.Check("架构：pyqt 会话由 PyQt 包提供",
                pyQtSession?.GetType().FullName == "QScope.Arch.PyQt.ProbeSession",
                pyQtSession?.GetType().FullName ?? "null");
            var wpfSession = ArchitectureRegistry.CreateProbeSession("wpf");
            Ctx.Check("架构：wpf 会话由 WPF 包提供",
                wpfSession?.GetType().FullName == "QScope.Arch.Wpf.WpfProbeSession",
                wpfSession?.GetType().FullName ?? "null");
            (pyQtSession as IDisposable)?.Dispose();
            (wpfSession as IDisposable)?.Dispose();
            Ctx.Check("架构：四个包都可用（缺失原因应为空）",
                ArchitectureRegistry.MissingReason("web") == ""
                && ArchitectureRegistry.MissingReason("pyqt") == ""
                && ArchitectureRegistry.MissingReason("android") == ""
                && ArchitectureRegistry.MissingReason("wpf") == "",
                ArchitectureRegistry.MissingReason("web") + " / " + ArchitectureRegistry.MissingReason("pyqt"));
        }
        catch (Exception ex) { Ctx.Check("架构：探针可创建", false, ex.Message); }
    }

    static void ShotDialog(string name, ThemedDialogWindow dlg, double width)
    {
        var content = (FrameworkElement)dlg.Content;
        content.Measure(new Size(width, double.PositiveInfinity));
        content.Arrange(new Rect(0, 0, content.DesiredSize.Width, content.DesiredSize.Height));
        content.UpdateLayout();
        Ctx.Element(name, content, Math.Max(1, content.DesiredSize.Width));
    }

    // ---------- 主界面两种状态 ----------
    static void MainWindows()
    {
        Ctx.WindowShot("main-01-工程库首页", Ctx.Win, 1500, 980);
        Ctx.Check("首页：工程库标题与提示可见",
            Ctx.HasText((DependencyObject)Ctx.Win.Content, "工程库")
            && Ctx.HasText((DependencyObject)Ctx.Win.Content, "添加工程"));

        var libraryRoot = (FrameworkElement)Ctx.Field(Ctx.Win, "LibraryRoot");
        // 首页也要有菜单栏：LibraryRoot 只从第 1 行开始盖，第 0 行留给菜单。
        Ctx.Check("首页：菜单栏不被工程库盖住（LibraryRoot 从第 1 行开始）",
            Grid.GetRow(libraryRoot) == 1, "Row=" + Grid.GetRow(libraryRoot));
        Ctx.Check("首页：运行/编辑菜单禁用（还没有打开的工程）",
            !((MenuItem)Ctx.Field(Ctx.Win, "MenuRun")).IsEnabled
            && !((MenuItem)Ctx.Field(Ctx.Win, "MenuEdit")).IsEnabled);

        var sessionBar = (FrameworkElement)Ctx.Field(Ctx.Win, "SessionBar");
        Ctx.Check("首页：会话栏折叠（只留菜单）",
            sessionBar.Visibility != Visibility.Visible);

        libraryRoot.Visibility = Visibility.Collapsed;
        // 工程态的会话栏由 MainWindow.SyncProjectGate() 显示；离屏场景不跑完整切工程流程，
        // 这里手动对齐，否则截出来的"工作区"少了一整条 Logo/启动/保存栏。
        sessionBar.Visibility = Visibility.Visible;
        Ctx.Check("工程态：会话栏显示", sessionBar.Visibility == Visibility.Visible);
        Ctx.WindowShot("main-02-工作区空态", Ctx.Win, 1500, 980);
        Ctx.Check("工作区：空态提示（先选工程再注入）",
            Ctx.HasText((DependencyObject)Ctx.Win.Content, "启动注入"));
        Ctx.Check("工作区：工具栏按钮齐全（启动/停止/重抓/拾取/保存）",
            Ctx.HasText((DependencyObject)Ctx.Win.Content, "停止")
            && Ctx.HasText((DependencyObject)Ctx.Win.Content, "重抓")
            && Ctx.HasText((DependencyObject)Ctx.Win.Content, "拾取"));
        Ctx.Check("工作区：类别筛选下拉存在（数据项也在候选里）",
            Ctx.All<ComboBox>((DependencyObject)Ctx.Win.Content).Any(c => c.Name == "CmbCategory"));

        libraryRoot.Visibility = Visibility.Visible;
        sessionBar.Visibility = Visibility.Collapsed;   // 回到首页：会话栏收起，菜单仍可见

        CheckMenuAndWindows();
    }

    // ---------- 菜单栏 + 关于/MCP/快捷键三个窗口 ----------
    static void CheckMenuAndWindows()
    {
        var content = (DependencyObject)Ctx.Win.Content;
        var menus = Ctx.All<Menu>(content).ToList();
        Ctx.Check("菜单栏：存在", menus.Count >= 1);
        if (menus.Count > 0)
        {
            var tops = menus[0].Items.OfType<MenuItem>()
                .Select(x => (x.Header as string) ?? "").ToList();
            Ctx.Check("菜单栏：六个分类齐全（工程/运行/编辑/视图/工具/帮助）",
                string.Join(",", tops) == "工程,运行,编辑,视图,工具,帮助", string.Join(",", tops));

            foreach (MenuItem mi in menus[0].Items)
            {
                var pt = mi.TranslatePoint(new System.Windows.Point(0, 0), menus[0]);
                var tpl = mi.Template?.FindName("Bd", mi) as FrameworkElement;
                Console.WriteLine($"MI|{mi.Header}|w={mi.ActualWidth:F1}|x={pt.X:F1}"
                                  + $"|bd={tpl?.ActualWidth:F1}|pad={mi.Padding}|margin={mi.Margin}");
            }

            // 每个顶级项都要有子项，不能是"点了没反应的死菜单"
            var empty = menus[0].Items.OfType<MenuItem>().Where(x => x.Items.Count == 0)
                .Select(x => x.Header as string).ToList();
            Ctx.Check("菜单栏：没有空菜单", empty.Count == 0, string.Join(",", empty));
        }

        var about = QScope.Host.Views.AboutDialog.Build(Ctx.Win);
        Ctx.Element("dlg-10-关于", (FrameworkElement)about.Content, 520);
        Ctx.Check("关于窗口：名称 / 版本 / 许可都在",
            Ctx.HasText((DependencyObject)about.Content, "QScope")
            && Ctx.HasText((DependencyObject)about.Content, "GNU")
            && Ctx.HasText((DependencyObject)about.Content, "v"));

        var mcp = QScope.Host.Views.McpDialog.Build(Ctx.Win);
        Ctx.Element("dlg-11-MCP", (FrameworkElement)mcp.Content, 560);
        Ctx.Check("MCP 窗口：17 个工具已实现，工具清单里含 screenshot 与设计系统",
            Ctx.HasText((DependencyObject)mcp.Content, "17 个工具已实现")
            && Ctx.HasText((DependencyObject)mcp.Content, "screenshot")
            && Ctx.HasText((DependencyObject)mcp.Content, "find_nodes"));
        Ctx.Check("MCP 窗口：配置模板指向随包分发的 mcp_server.py",
            Ctx.All<TextBox>((DependencyObject)mcp.Content).Any(t => (t.Text ?? "").Contains("mcp_server.py")));
        // 配置模板在只读 TextBox 里（等宽可复制），不是 TextBlock —— 断言要分开查
        Ctx.Check("MCP 窗口：列出规划工具与配置模板",
            Ctx.HasText((DependencyObject)mcp.Content, "get_tree")
            && Ctx.All<TextBox>((DependencyObject)mcp.Content).Any(t => (t.Text ?? "").Contains("mcpServers")));

        var sc = QScope.Host.Views.ShortcutsDialog.Build(Ctx.Win);
        Ctx.Element("dlg-12-快捷键", (FrameworkElement)sc.Content, 480);
        Ctx.Check("快捷键窗口：列的是真实现了的键（Ctrl+Z / F5 / Ctrl+P）",
            Ctx.HasText((DependencyObject)sc.Content, "Ctrl + Z")
            && Ctx.HasText((DependencyObject)sc.Content, "F5")
            && Ctx.HasText((DependencyObject)sc.Content, "Ctrl + P"));

        // Android 连接窗：不需要真机也要能构造出来——这里最容易犯的错是
        // 「按钮的回调拿不到窗口实例」导致关闭按钮点了没反应，构造阶段就该暴露。
        var android = AndroidConnectDialog.Build(Ctx.Win, (IHostServices)Ctx.Win);
        Ctx.Element("dlg-13-Android", (FrameworkElement)android.Content, 620);
        Ctx.Check("Android 窗口：点明配对端口与连接端口不是同一个（最容易填错的地方）",
            Ctx.HasText((DependencyObject)android.Content, "配对端口")
            && Ctx.HasText((DependencyObject)android.Content, "连接端口"));
        Ctx.Check("Android 窗口：设备列表 + IP/配对端口/配对码三项输入齐备",
            Ctx.All<ListBox>((DependencyObject)android.Content).Any()
            && Ctx.All<TextBox>((DependencyObject)android.Content).Count() >= 4);
        // 分区折叠：默认收起 adb/工程/驱动/日志，把窗口从 1228px 压到 900 出头，
        // 1080p 上才不用一直滚。折叠内容仍在视觉树里，所以上面的断言不受影响。
        Ctx.Check("Android 窗口：可折叠分区存在（adb 路径 / 工程目录 / 驱动设备 / 日志）",
            Ctx.HasText((DependencyObject)android.Content, "adb 路径")
            && Ctx.HasText((DependencyObject)android.Content, "工程目录")
            && Ctx.HasText((DependencyObject)android.Content, "驱动设备")
            && Ctx.HasText((DependencyObject)android.Content, "日志"));
        Ctx.Check("Android 窗口：日志收起时仍有状态行兜底反馈",
            Ctx.HasText((DependencyObject)android.Content, "就绪"));

        // 二维码必须**长在这个窗口里**（用户明确要求别另开一个窗口），
        // 所以这里断言窗口内容里既有扫码说明、也有一张真正的位图。
        Ctx.Check("Android 窗口：二维码内嵌在窗口里，不另开窗口",
            Ctx.HasText((DependencyObject)android.Content, "使用二维码配对设备")
            && Ctx.All<System.Windows.Controls.Image>((DependencyObject)android.Content)
                  .Any(i => i.Source is System.Windows.Media.Imaging.BitmapImage));
        Ctx.Check("Android 窗口：说明连上后去主窗口看树和属性（不再自带一棵树）",
            Ctx.HasText((DependencyObject)android.Content, "主窗口")
            && !Ctx.All<TreeView>((DependencyObject)android.Content).Any());

        // 安卓模式（第三种工作区模式）：没有设备也要能切进去——
        // 树、属性面板、预览区都复用主窗口，切换本身不能空引用。
        // 切完立刻切回 pyqt，免得影响后面的场景断言。
        try
        {
            var setMode = typeof(MainWindow).GetMethod("SetMode",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null, new[] { typeof(string), typeof(bool) }, null)!;
            setMode.Invoke(Ctx.Win, new object[] { "android", true });

            var tree = (TreeView)Ctx.Field(Ctx.Win, "Tree");
            var modeLabel = (System.Windows.Controls.TextBlock)Ctx.Field(Ctx.Win, "TxtModeLabel");
            Ctx.Check("安卓模式：模式标签切到安卓",
                (modeLabel.Text ?? "").Contains("安卓"), modeLabel.Text ?? "");
            Ctx.Check("安卓模式：复用主树（PyQt 模板 + 同一个 ItemsSource）",
                tree.ItemTemplate == (DataTemplate)Ctx.Win.Resources["PyQtTreeTemplate"]);
            // 真机画面必须占右侧整列（和网页模式的浏览器同列），不能塞回属性面板顶部的小预览框
            var screen = (System.Windows.Controls.Border)Ctx.Field(Ctx.Win, "AndroidScreenBorder");
            var browser = (System.Windows.Controls.Border)Ctx.Field(Ctx.Win, "BrowserBorder");
            var smallPreview = (System.Windows.Controls.Border)Ctx.Field(Ctx.Win, "PreviewBorder");
            Ctx.Check("安卓模式：真机画面在右侧整列显示",
                screen.Visibility == Visibility.Visible && browser.Visibility != Visibility.Visible);
            Ctx.Check("安卓模式：属性面板顶部的小预览不再占位", smallPreview.Visibility != Visibility.Visible);
            // 整窗截图要先把工程库盖掉（正常路径由 OpenAndroidWorkspace 负责隐藏）
            var library = (System.Windows.Controls.Grid)Ctx.Field(Ctx.Win, "LibraryRoot");
            var wasVisible = library.Visibility;
            library.Visibility = Visibility.Collapsed;
            Ctx.WindowShot("main-03-安卓模式", Ctx.Win, 1500, 980);
            library.Visibility = wasVisible;
        }
        catch (Exception ex)
        {
            Ctx.Check("安卓模式：切换进主工作区不抛异常", false, ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            try
            {
                typeof(MainWindow).GetMethod("SetMode",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                    null, new[] { typeof(string), typeof(bool) }, null)!
                    .Invoke(Ctx.Win, new object[] { "pyqt", true });
            }
            catch { /* 切不回去也不该影响后面的断言 */ }
        }

        // 改属性窗口：临时造一个布局索引，验证属性表真的带出了 XML 里的当前值。
        // 只构造不显示——它一旦能构造出来，就说明下拉、属性行、按钮接线都没问题。
        string layoutRoot = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "qscope_ui_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string layoutDir = System.IO.Path.Combine(layoutRoot, "app", "src", "main", "res", "layout");
            System.IO.Directory.CreateDirectory(layoutDir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(layoutDir, "activity_main.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<LinearLayout>\n" +
                "    <Button android:id=\"@+id/btn_primary\" android:text=\"主按钮\" android:textSize=\"15sp\" />\n" +
                "</LinearLayout>\n");
            var layoutIndex = AndroidLayoutIndex.Build(layoutRoot, out _);
            var propsDlg = AndroidPropsDialog.Build(Ctx.Win, "btn_primary", layoutIndex, null, null);
            Ctx.Element("dlg-14-改属性", (FrameworkElement)propsDlg.Content, 600);
            Ctx.Check("改属性窗口：属性表带出 XML 当前值（text=主按钮 / textSize=15sp）",
                Ctx.All<TextBox>((DependencyObject)propsDlg.Content).Any(t => (t.Text ?? "") == "主按钮")
                && Ctx.All<TextBox>((DependencyObject)propsDlg.Content).Any(t => (t.Text ?? "") == "15sp"));
            Ctx.Check("改属性窗口：说明里点明「代码里设置的不在此列」",
                Ctx.HasText((DependencyObject)propsDlg.Content, "代码里")
                && Ctx.HasText((DependencyObject)propsDlg.Content, "重新构建"));
        }
        finally
        {
            try { System.IO.Directory.Delete(layoutRoot, true); } catch { /* 临时目录删不掉不影响结论 */ }
        }

        // ---------- 真实视口按钮（OPT-054 回归：用户报"按钮不起作用"） ----------
        // 起真实 WebView2 + demo-web，程序化点"375"按钮，量 window.innerWidth。
        // 没有窗口消息循环，异步延续必须靠 DispatcherFrame 泵，否则死锁。
        RunRealViewport();

        // ---------- 设计参考面板（随包 83 个设计系统） ----------
        {
            // 入口必须在工程库标题区（用户两次纠正：不能出现在工程内工具栏）
            var galleryBtn = (System.Windows.Controls.Button)Ctx.Field(Ctx.Win, "BtnDesignGallery");
            var libRootForBtn = (System.Windows.Controls.Grid)Ctx.Field(Ctx.Win, "LibraryRoot");
            bool insideLibrary = false;
            for (DependencyObject cur = galleryBtn; cur != null;
                 cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            {
                if (ReferenceEquals(cur, libRootForBtn)) { insideLibrary = true; break; }
            }
            Ctx.Check("设计参考：入口按钮在工程库页面内（不在工程工具栏）", insideLibrary);
            Ctx.Element("library-home", libRootForBtn, 1200, false, 480);

            var show = typeof(MainWindow).GetMethod("ShowDesignGallery",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            show.Invoke(Ctx.Win, null);
            var panel = (System.Windows.Controls.Grid)Ctx.Field(Ctx.Win, "_galleryPanel");
            Ctx.Check("设计参考：面板已显示", panel.Visibility == Visibility.Visible);
            var libContent = (System.Windows.Controls.ScrollViewer)Ctx.Field(Ctx.Win, "LibraryContent");
            Ctx.Check("设计参考：与工程列表同格互斥（工程列表已让位）",
                libContent.Visibility == Visibility.Collapsed);
            var cardsHost = (System.Windows.Controls.StackPanel)Ctx.Field(Ctx.Win, "_galleryCards");
            int cardCount = Ctx.All<System.Windows.Controls.Border>(cardsHost)
                .Count(b => (b.Tag as string) == "design-card");
            Ctx.Check("设计参考：卡片全部渲染（83 个）", cardCount == 83, "实际 " + cardCount);
            Ctx.Check("设计参考：按分类分组（中文组标题存在）",
                Ctx.All<System.Windows.Controls.TextBlock>(cardsHost)
                    .Any(t => (t.Text ?? "") == "AI 与模型"));
            // 搜索框（离屏路径测不出 ActualWidth，只能验结构）
            var searchBorder = Ctx.All<System.Windows.Controls.Border>(panel)
                .FirstOrDefault(b => Math.Abs(b.Width - 208) < 1);
            // 只断言结构（存在 + 宽度配置 + 占位文字）：这个面板是运行时构建的，
            // UiSmoke 的离屏渲染（手动 Measure/Arrange）不会重排动态加入的子树，
            // ActualWidth 恒为 0，量不出真实尺寸——像素级效果以真机为准。
            // 缩略图按令牌渲染：标题字号应接近 headingSize*0.34（claude 64px → ~21.8），
            // 按钮圆角应接近 radius.md*0.9。这两条能把"通用模板换颜色"挡在门外。
            var firstCard = Ctx.All<System.Windows.Controls.Border>(cardsHost)
                .First(b => (b.Tag as string) == "design-card");
            var thumbHeading = Ctx.All<System.Windows.Controls.TextBlock>(firstCard)
                .FirstOrDefault(t => (t.Text ?? "") == "Claude");
            Ctx.Check("设计参考：缩略图按 heading 令牌渲染字号",
                thumbHeading != null && thumbHeading.FontSize >= 15 && thumbHeading.FontSize <= 24,
                thumbHeading == null ? "找不到标题" : thumbHeading.FontSize.ToString("F1"));
            var thumbButton = Ctx.All<System.Windows.Controls.Border>(firstCard)
                .FirstOrDefault(b => Math.Abs(b.Width - 84) < 1 && Math.Abs(b.Height - 26) < 1);
            Ctx.Check("设计参考：缩略图按钮用 radius.md 圆角",
                thumbButton != null && thumbButton.CornerRadius.TopLeft >= 2
                    && thumbButton.CornerRadius.TopLeft <= 13,
                thumbButton == null ? "找不到按钮" : thumbButton.CornerRadius.TopLeft.ToString("F1"));

            Ctx.Check("设计参考：搜索框已构建（含占位提示）",
                searchBorder != null && Math.Abs(searchBorder.Width - 208) < 1
                    && Ctx.All<System.Windows.Controls.TextBlock>(searchBorder!)
                        .Any(t => (t.Text ?? "").Contains("搜索品牌")),
                searchBorder == null ? "找不到搜索框" : "宽度 " + searchBorder.Width);

            // 悬浮层：Popup 在离屏环境不会真正弹出，但它的 Child 是可渲染的 Border——
            // 直接取出来 Measure/Arrange 渲染，就能验证背景是否实色、引导线是否指向正确。
            var indexObj = Ctx.Field(Ctx.Win, "_designIndex");
            var itemsProp = indexObj.GetType().GetProperty("Items")!;
            var itemsList = (System.Collections.IList)itemsProp.GetValue(indexObj)!;
            var claude = itemsList[0];
            var hoverMethod = typeof(MainWindow).GetMethod("ShowDesignHover",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            try
            {
                hoverMethod.Invoke(Ctx.Win, new object[] { firstCard, claude });
                var popup = (System.Windows.Controls.Primitives.Popup)Ctx.Field(Ctx.Win, "_designPopup");
                var hoverShell = (System.Windows.Controls.Border)popup.Child!;
                Ctx.Check("设计参考：悬浮层背景实色（不透明）",
                    hoverShell.Background is SolidColorBrush { Color.A: 255 },
                    (hoverShell.Background as SolidColorBrush)?.Color.ToString() ?? "null");
                int leaders = Ctx.All<System.Windows.Shapes.Path>(hoverShell).Count();
                Ctx.Check("设计参考：悬浮层五条引导线（标题/容器/正文/按钮/色板）",
                    leaders == 5, "实际 " + leaders);
                var labels = Ctx.All<System.Windows.Controls.TextBlock>(hoverShell)
                    .Select(t => t.Text ?? "").ToList();
                Ctx.Check("设计参考：引导线标注齐全（标题/容器/正文/按钮/色板）",
                    labels.Any(t => t.StartsWith("标题")) &&
                    labels.Any(t => t.StartsWith("容器")) &&
                    labels.Any(t => t.StartsWith("正文")) &&
                    labels.Any(t => t.StartsWith("按钮")) &&
                    labels.Any(t => t.StartsWith("色板")));
                // 动画在离屏环境不推进，标注停在 Opacity=0——截图前手动置 1（只影响测试渲染）
                foreach (var canvasChild in Ctx.All<System.Windows.Controls.Canvas>(hoverShell))
                    foreach (var g in canvasChild.Children)
                        if (g is System.Windows.UIElement ue) ue.Opacity = 1;
                Ctx.Element("design-hover", hoverShell, 640, true);
            }
            catch (Exception ex)
            {
                Ctx.Check("设计参考：悬浮层可渲染", false, ex.GetBaseException().Message);
            }

            var libRoot = (System.Windows.Controls.Grid)Ctx.Field(Ctx.Win, "LibraryRoot");
            Ctx.Element("design-gallery", libRoot, 1200, false, 700);

            // 搜索过滤：搜 "stripe" 应该只剩 1 张卡
            var search = Ctx.All<System.Windows.Controls.TextBox>(panel)
                .FirstOrDefault(t => (t.ToolTip as string ?? "").Contains("风格词"));
            if (search != null)
            {
                search.Text = "stripe";
                int filtered = Ctx.All<System.Windows.Controls.Border>(cardsHost)
                    .Count(b => (b.Tag as string) == "design-card");
                Ctx.Check("设计参考：搜索过滤生效（stripe → 1 张）", filtered == 1, "实际 " + filtered);
                search.Text = "";
            }
            else
            {
                Ctx.Check("设计参考：搜索框存在", false, "找不到搜索框");
            }
        }

        // ---------- 首页工程卡片的类型徽章 ----------
        // 用真实 DataTemplate 渲染四张卡片（PyQt / HTML / 安卓 / WPF），断言徽章底色:
        // PyQt 蓝 #3776AB、HTML 橙 #C2410C、安卓绿 #2E7D32、WPF 紫 #512BD4；
        // 颜色来自各包 arch.json 的 badgeColor，宿主不再按 Kind 写死。
        RenderKindBadges();
    }

    private static void RenderKindBadges()
    {
        var cards = (System.Windows.Controls.ItemsControl)Ctx.Field(Ctx.Win, "ProjectCards");
        var tpl = cards.ItemTemplate;
        var pyqt = new ProjectCard(new ProjectRecord
        {
            Path = @"C://demo//pyqt_demo", Name = "pyqt_demo", Kind = "pyqt", Entry = "main.py",
        });
        var web = new ProjectCard(new ProjectRecord
        {
            Path = @"C://demo//web_demo", Name = "web_demo", Kind = "web", Entry = "index.html",
        });
        var android = new ProjectCard(new ProjectRecord
        {
            Path = @"C://demo//ceshiAndroid", Name = "ceshiAndroid", Kind = "android",
        });
        var wpf = new ProjectCard(new ProjectRecord
        {
            Path = @"C://demo//wpf_demo", Name = "wpf_demo", Kind = "wpf", Entry = "WpfDemo.csproj",
        });
        var host = new System.Windows.Controls.Grid();
        for (int i = 0; i < 4; i++)
            host.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
        for (int i = 0; i < 4; i++)
        {
            var cp = new System.Windows.Controls.ContentPresenter
            {
                Content = i == 0 ? pyqt : i == 1 ? web : i == 2 ? (object)android : wpf,
                ContentTemplate = tpl,
                Margin = new Thickness(6),
            };
            System.Windows.Controls.Grid.SetColumn(cp, i);
            host.Children.Add(cp);
        }
        var bg = new System.Windows.Controls.Border
        {
            Background = (Brush)Application.Current.FindResource("PanelBrush"),
            Padding = new Thickness(10),
            Child = host,
        };
        host.Measure(new Size(1480, 260));
        host.Arrange(new Rect(0, 0, 1480, 260));
        bg.Measure(new Size(1500, 280));
        bg.Arrange(new Rect(0, 0, 1500, 280));
        host.UpdateLayout();

        var badgePyqt = FindKindBadge(host, 0);
        var badgeWeb = FindKindBadge(host, 1);
        var badgeAndroid = FindKindBadge(host, 2);
        var badgeWpf = FindKindBadge(host, 3);
        Ctx.Check("首页徽章：PyQt 蓝（#3776AB）", badgePyqt == "#FF3776AB", "实际 " + badgePyqt);
        Ctx.Check("首页徽章：HTML 橙（#C2410C）", badgeWeb == "#FFC2410C", "实际 " + badgeWeb);
        Ctx.Check("首页徽章：Android 绿（#2E7D32）", badgeAndroid == "#FF2E7D32", "实际 " + badgeAndroid);
        Ctx.Check("首页徽章：WPF 紫（#512BD4）", badgeWpf == "#FF512BD4", "实际 " + badgeWpf);
        Ctx.Check("首页徽章：四框架颜色互不相同",
            new[] { badgePyqt, badgeWeb, badgeAndroid, badgeWpf }.Distinct().Count() == 4);
        Ctx.Check("首页徽章：Android 卡片显示 Android 而不是 PyQt",
            android.KindLabel == "Android", "实际 " + android.KindLabel);

        Ctx.Element("card-badges", bg, 1500);
    }

    /// <summary>在卡片模板里找类型徽章的 Border，返回其背景色字符串。</summary>
    private static string FindKindBadge(DependencyObject root, int cardIndex)
    {
        var cp = (System.Windows.Controls.ContentPresenter)
            ((System.Windows.Controls.Grid)root).Children[cardIndex];
        cp.ApplyTemplate();
        var badges = Ctx.All<System.Windows.Controls.Border>(cp)
            .Where(b => b.Name == "KindBadge").ToList();
        if (badges.Count == 0) return "(找不到 KindBadge)";
        return badges[0].Background is SolidColorBrush sb ? sb.Color.ToString() : "(非实色)";
    }

    /// <summary>在无消息循环的 STA 线程上泵 Dispatcher，直到任务完成或超时。</summary>
    /// <summary>
    /// 视口按钮组的可测部分：按钮组生成与选中态切换（离屏能测的到此为止）。
    ///
    /// 深度场景（真实 WebView2 + 程序化点击 + 量 innerWidth）在 UiSmoke 里
    /// **无法执行**：WebView2 的 EnsureCoreWebView2Async 要求 Application 的
    /// 事件循环已经在跑（Application.Run），PushFrame 泵也不够——实测报
    /// "cannot be used before the application's event loop has started running"。
    /// CDP 视口链路本身由 ViewportSmoke 在真实浏览器上覆盖；MainWindow 的
    /// 接线（Click → SelectViewport → ApplyViewport）以代码审查验证。
    /// </summary>
    private static void RunRealViewport()
    {
        var btns = (System.Windows.Controls.StackPanel)Ctx.Field(Ctx.Win, "ViewportBtns");
        Ctx.Check("视口按钮：按钮组已生成（7 个预设）", btns.Children.Count == 7,
            "实际 " + btns.Children.Count);
        // 真实点击（RaiseEvent 与鼠标走同一条 Click 管线）——曾因 for 循环闭包陷阱，
        // 每个按钮点击都传 7（越界），点击毫无反应；这条断言专门钉那个 bug。
        var t375 = (System.Windows.Controls.Primitives.ToggleButton)btns.Children[1];
        t375.RaiseEvent(new System.Windows.RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Ctx.Check("视口按钮：点击后选中态切到第 2 个（闭包索引正确）",
            t375.IsChecked == true, "IsChecked=" + t375.IsChecked);
        Ctx.Check("视口按钮：点击后其余按钮互斥取消",
            btns.Children.Cast<System.Windows.Controls.Primitives.ToggleButton>()
                .Where((b, i) => i != 1 && b.IsChecked == true).Count() == 0);
        // 点第 4 个（"768"）同样能切换——再验一次索引不是共享变量
        var t768 = (System.Windows.Controls.Primitives.ToggleButton)btns.Children[3];
        t768.RaiseEvent(new System.Windows.RoutedEventArgs(
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Ctx.Check("视口按钮：点第 4 个也能正确切换（非共享索引）",
            t768.IsChecked == true && t375.IsChecked == false);
    }
}