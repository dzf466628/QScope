// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using QScope.Arch.Wpf;
using QScope.Sdk;

namespace WpfSmoke;

/// <summary>
/// WPF 包冒烟（M1）：启动 fixture → 收树 → 校验命名/未命名控件与第二条 TREE 命令。
/// 与 HostSmoke 同级：需要真实桌面，不纳入 run_all.py。
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        string fixture = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "tests", "fixtures", "wpf_demo"));

        if (!Directory.Exists(fixture))
        {
            Console.WriteLine("找不到 fixture：" + fixture);
            return 2;
        }

        Console.WriteLine("---- WPF 包：注入与读树 ----");
        using var session = new WpfProbeSession();
        var trees = new List<TreeSnapshot>();
        var first = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnTree += snap =>
        {
            lock (trees) trees.Add(snap);
            first.TrySetResult(snap);
        };
        session.OnLog += msg => Console.WriteLine("  [probe] " + msg);

        // 工程文件名不写死：传进来的可能是任意 WPF 工程（复杂夹具是 WpfApp.csproj）。
        // 按目录里的 *.csproj 自动识别，没有才回落到旧名字。
        string entryName = Directory.GetFiles(fixture, "*.csproj").FirstOrDefault() is { } projPath
            ? Path.GetFileName(projPath)
            : "WpfDemo.csproj";

        var ctx = new ProbeLaunchContext
        {
            WorkDir = fixture,
            Entry = entryName,
            DataDir = Path.Combine(Path.GetTempPath(), "qscope-wpfsmoke"),
        };

        bool started = session.Start(ctx);
        Check("启动成功", started);
        if (!started) return Finish();

        var snap = first.Task.Wait(TimeSpan.FromSeconds(15)) ? first.Task.Result : null;
        Check("收到树快照", snap != null);
        if (snap == null) return Finish();

        var nodes = new List<UiNode>();
        void Walk(UiNode n) { nodes.Add(n); foreach (var c in n.Children ?? new()) Walk(c); }
        foreach (var w in snap.Windows ?? new()) Walk(w);

        Check("只有一个窗口", (snap.Windows?.Count ?? 0) == 1, $"count={snap.Windows?.Count}");
        // 标题不写死成某个夹具的名字：换一个真实工程来跑是必须支持的场景。
        string winTitle = snap.Windows![0].WindowTitle ?? "";
        Check("窗口标题非空", !string.IsNullOrWhiteSpace(winTitle), winTitle);
        // 上限放宽到 2000：真实工程动辄几百个节点，60 这个数字是照着最小 demo 定的。
        Check("节点数量合理（10~2000）", nodes.Count is >= 10 and <= 2000, $"count={nodes.Count}");
        Check("树里没有模板碎片", nodes.All(n => n.Cls is not ("ContentPresenter" or "TextBoxView" or "AdornerLayer")),
            string.Join(",", nodes.Select(n => n.Cls).Where(c => c is "ContentPresenter" or "TextBoxView" or "AdornerLayer")));

        var srcTitle = nodes.First(n => n.ObjectName == "TxtTitle");
        Check("源码定位：命名控件带 XAML 文件:行号",
            srcTitle.SrcPath?.Contains("MainWindow.xaml:", StringComparison.Ordinal) == true
            && srcTitle.SrcLine == 16, srcTitle.SrcPath ?? "null");

        // 窗口属性：透明度/标题 SET → 树回显 → UNSET 还原（此前透明度从不回显，改完就弹回）
        var rootWin = snap.Windows![0];
        SendAndWait(session, $"SET:{rootWin.Id[1..]}:windowOpacity:0.75");
        bool opEcho = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Math.Abs((t.Windows?[0].WindowOpacity ?? 1) - 0.75) < 0.01;
        }, 8_000);
        Check("窗口透明度 SET 后回显", opEcho, snap.Windows[0].WindowOpacity?.ToString("0.##") ?? "null");
        SendAndWait(session, $"UNSET:{rootWin.Id[1..]}:windowOpacity");
        bool opUndo = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Math.Abs((t.Windows?[0].WindowOpacity ?? 0) - 1) < 0.01;
        }, 8_000);
        Check("窗口透明度可撤销", opUndo);

        SendAndWait(session, $"SET:{rootWin.Id[1..]}:windowTitle:WPF Demo*");
        bool titleEcho = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && t.Windows?[0].WindowTitle == "WPF Demo*";
        }, 8_000);
        Check("窗口标题 SET 后回显", titleEcho, snap.Windows[0].WindowTitle ?? "");
        SendAndWait(session, $"UNSET:{rootWin.Id[1..]}:windowTitle");
        bool titleUndo = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && t.Windows?[0].WindowTitle == "WPF Demo";
        }, 8_000);
        Check("窗口标题可撤销", titleUndo);

        var named = nodes.FirstOrDefault(n => n.ObjectName == "BtnPrimary");
        Check("命名按钮存在", named != null);
        Check("命名按钮文本", named?.Name == "主要按钮", named?.Name ?? "");

        var unnamed = nodes.Where(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName)).ToList();
        Check("未命名按钮存在", unnamed.Any(n => n.Name == "未命名按钮"),
            string.Join("|", unnamed.Select(n => n.Name)));

        Check("标题 TextBlock 文本", nodes.Any(n => n.ObjectName == "TxtTitle" && n.Name == "WPF 探针样本"));
        Check("ListBox 三个条目", nodes.Count(n => n.Cls == "ListBoxItem") == 3,
            nodes.Count(n => n.Cls == "ListBoxItem").ToString());
        Check("UserControl 子控件可见", nodes.Any(n => n.Cls == "DemoControl") && nodes.Any(n => n.Name == "子控件按钮"));

        // 属性面板能否出现“文字与字体”段，取决于 Role/Font 是否让 ElementProfile 认出来
        var profileNode = nodes.First(n => n.ObjectName == "TxtTitle");
        var sections = QScope.Sdk.ElementProfile.SectionsFor(QScope.Sdk.UiNodeFacts.Of(profileNode));
        Check("面板：文字段存在", sections.Contains(QScope.Sdk.PanelSection.Text),
            string.Join(",", sections));
        Check("面板：字体段存在", sections.Contains(QScope.Sdk.PanelSection.Font),
            string.Join(",", sections));

        // ---- M2：属性热改与撤销（宿主协议 SET:<id 去掉首字符>:prop:value） ----
        var titleNode = nodes.First(n => n.ObjectName == "TxtTitle");
        string titleRaw = titleNode.Id[1..];

        var changed = SendAndWait(session, $"SET:{titleRaw}:text:改过的标题");
        var changedTitle = changed == null ? null : Flatten(changed).FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("SET 文本生效", changedTitle?.Name == "改过的标题", changedTitle?.Name ?? "null");

        var sized = SendAndWait(session, $"SET:{titleRaw}:fontSize:28");
        var sizedTitle = sized == null ? null : Flatten(sized).FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("SET 字号生效", sizedTitle?.Font?.Size == 28, sizedTitle?.Font?.Size.ToString() ?? "null");

        var undo1 = SendAndWait(session, "UNDO");
        var undoTitle = undo1 == null ? null : Flatten(undo1).FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("UNDO 恢复字号", undoTitle?.Font?.Size == 20, undoTitle?.Font?.Size.ToString() ?? "null");

        var undo2 = SendAndWait(session, "UNDO");
        var undoText = undo2 == null ? null : Flatten(undo2).FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("UNDO 恢复文本", undoText?.Name == "WPF 探针样本", undoText?.Name ?? "null");

        var unnamedBtn = nodes.First(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        var btnChanged = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:text:改过的按钮");
        var btnNode = btnChanged == null ? null : Flatten(btnChanged)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("未命名控件也能 SET（id 还原）", btnNode?.Name == "改过的按钮", btnNode?.Name ?? "null");

        // ---- WPF 样式：内边距 / 边框 ----
        var padTree = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:padding:20,6");
        var padNode = padTree == null ? null : Flatten(padTree)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("内边距生效", padNode?.Padding == "20,6,20,6", padNode?.Padding ?? "null");

        SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:borderThickness:2");
        var borderTree = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:borderBrush:#FF0000");
        var borderNode = borderTree == null ? null : Flatten(borderTree)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("边框粗细/颜色生效",
            borderNode?.BorderThickness == "2,2,2,2" && borderNode?.BorderBrush == "#FF0000",
            $"{borderNode?.BorderThickness} / {borderNode?.BorderBrush}");

        // ---- Button 圆角：运行时用受控模板，不换名字、不丢内容 ----
        var namedBtn = nodes.First(n => n.ObjectName == "BtnPrimary");
        SendAndWait(session, $"SET:{namedBtn.Id[1..]}:radius:8");
        bool roundOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "BtnPrimary"
                && n.Radius == "8" && n.Name == "主要按钮");
        }, 8_000);
        Check("Button 圆角生效且内容/名字不变", roundOk);
        SendAndWait(session, $"UNSET:{namedBtn.Id[1..]}:radius");
        bool radiusUndo = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            var n = t == null ? null : Flatten(t).FirstOrDefault(x => x.ObjectName == "BtnPrimary");
            return n?.Radius == "0";
        }, 8_000);
        Check("Button 圆角可撤销（首次改动也有旧值）", radiusUndo);

        // ---- 阴影：运行时 DropShadowEffect ----
        SendAndWait(session, $"SET:{namedBtn.Id[1..]}:shadow:1");
        SendAndWait(session, $"SET:{namedBtn.Id[1..]}:shadowColor:#80000000");
        var shadowTree = SendAndWait(session, $"SET:{namedBtn.Id[1..]}:shadowBlur:12");
        SendAndWait(session, $"SET:{namedBtn.Id[1..]}:shadowDepth:3");
        bool shadowOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "BtnPrimary"
                && n.HasShadow && n.ShadowBlur == "12" && n.ShadowDepth == "3");
        }, 8_000);
        Check("阴影生效（开关/模糊/深度）", shadowOk);
        SendAndWait(session, $"UNSET:{namedBtn.Id[1..]}:shadow");
        bool shadowUndo = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "BtnPrimary" && !n.HasShadow);
        }, 8_000);
        Check("阴影可撤销（首次改动也有旧值）", shadowUndo);

        // ---- 下划线 / 删除线（Button 的字符串 Content 会被包成 TextBlock） ----
        var underTree = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:underline:1");
        var underNode = underTree == null ? null : Flatten(underTree)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("下划线生效", underNode?.Font?.Underline == true, underNode?.Font?.Underline.ToString() ?? "null");

        var strikeTree = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:strikeout:1");
        var strikeNode = strikeTree == null ? null : Flatten(strikeTree)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("删除线与下划线可叠加", strikeNode?.Font?.Underline == true && strikeNode?.Font?.Strikeout == true,
            $"u={strikeNode?.Font?.Underline} s={strikeNode?.Font?.Strikeout}");

        // ---- 悬浮态：HOVERAT 与真实 MouseEnter 走同一条 ApplyHover ----
        SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:hoverFg:#00FF00");
        var hoverSet = SendAndWait(session, $"SET:{unnamedBtn.Id[1..]}:hoverBg:#112233");
        var hbNode = hoverSet == null ? null : Flatten(hoverSet)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        string normalBg = hbNode?.Bg ?? "";
        int hx = unnamedBtn.ScreenX + Math.Max(1, unnamedBtn.W) / 2;
        int hy = unnamedBtn.ScreenY + Math.Max(1, unnamedBtn.H) / 2;
        SendAndWait(session, $"HOVERAT:{hx}:{hy}");
        bool hoverOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName)
                && n.Fg == "#00FF00" && n.Bg == "#112233");
        }, 8_000);
        Check("悬浮态：前景/背景生效", hoverOk);
        SendAndWait(session, $"UNSET:{unnamedBtn.Id[1..]}:hoverFg");
        SendAndWait(session, $"UNSET:{unnamedBtn.Id[1..]}:hoverBg");
        bool hoverUndo = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName)
                && n.Fg == "#000000" && n.Bg == "#DDDDDD");
        }, 8_000);
        Check("悬浮态可撤销（首次改动也有旧值）", hoverUndo);
        string probeLog = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_" + session.Session + ".log");
        bool hoverBoxOk = WaitUntil(() =>
        {
            try
            {
                return File.Exists(probeLog) && File.ReadAllText(probeLog)
                    .Contains("hover-highlight: ", StringComparison.Ordinal)
                    && File.ReadAllText(probeLog).Contains("#3B82F6", StringComparison.Ordinal);
            }
            catch { return false; }
        }, 4_000);
        Check("高亮样式与 Qt 统一（悬停 #3B82F6）", hoverBoxOk);

        var hoverOff = SendAndWait(session, "HOVER_OFF");
        var backNode = hoverOff == null ? null : Flatten(hoverOff)
            .FirstOrDefault(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));
        Check("悬浮态：离开后恢复原色", backNode?.Bg == normalBg && backNode?.Fg != "#00FF00",
            $"{backNode?.Fg} / {backNode?.Bg}");

        // 宿主撤销走 UNSET:<id 去首字符>:prop（不是全量 UNDO），单独验一条
        SendAndWait(session, $"SET:{titleRaw}:text:宿主协议改的");
        var unsetTree = SendAndWait(session, $"UNSET:{titleRaw}:text");
        var unsetTitle = unsetTree == null ? null : Flatten(unsetTree).FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("UNSET 还原到原始值", unsetTitle?.Name == "WPF 探针样本", unsetTitle?.Name ?? "null");

        // 第二条 TREE：验证命令通道（宿主刷新树走的就是它）
        var second = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSecond(TreeSnapshot s) { second.TrySetResult(s); }
        session.OnTree += OnSecond;
        session.SendCommand("TREE");
        bool refreshed = second.Task.Wait(TimeSpan.FromSeconds(8));
        session.OnTree -= OnSecond;
        Check("第二条 TREE 能刷新", refreshed);

        // ---- TextBlock 背景：运行时包 Border（不改名、不改 id），源码层也包 Border ----
        string titleIdBefore = titleNode.Id;
        bool bgTextOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, $"SET:{titleRaw}:bg:#445566");
            var n = t == null ? null : Flatten(t).FirstOrDefault(x => x.ObjectName == "TxtTitle");
            return n?.Bg == "#445566";
        }, 8_000);
        var bgTextNode = Flatten(SendAndWait(session, "TREE") ?? new TreeSnapshot())
            .FirstOrDefault(n => n.ObjectName == "TxtTitle");
        Check("TextBlock 背景生效", bgTextOk, bgTextNode?.Bg ?? "null");
        Check("TextBlock 包 Border 后 id 不变", bgTextNode?.Id == titleIdBefore, bgTextNode?.Id ?? "null");
        Check("TextBlock 包 Border 后名字不变", bgTextNode?.ObjectName == "TxtTitle", bgTextNode?.ObjectName ?? "null");

        SendAndWait(session, $"UNSET:{titleRaw}:bg");
        bool bgUndone = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "TxtTitle" && string.IsNullOrEmpty(n.Bg));
        }, 8_000);
        Check("TextBlock 背景可撤销（首次改动也有旧值）", bgUndone);

        // CRLF 工程：结构补丁必须沿用 
        string crlfFile = Path.Combine(Path.GetTempPath(), "crlf-" + Guid.NewGuid().ToString("N")[..6] + ".xaml");
        File.WriteAllText(crlfFile,
            "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\r\n"
            + "        xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\r\n"
            + "    <TextBlock x:Name=\"T\" Text=\"x\"/>\r\n"
            + "</Window>\r\n", new System.Text.UTF8Encoding(true));
        var crlfOp = QScope.Arch.Wpf.XamlPatcher.BuildMerged(crlfFile, "T", "TextBlock",
            new Dictionary<string, string> { ["bg"] = "#112233" }, out var crlfSkip, out var crlfIgnored);
        bool crlfOk = crlfOp != null
            && crlfOp.Replacement!.Contains("\r\n", StringComparison.Ordinal)
            && !crlfOp.Replacement.Replace("\r\n", "").Contains('\n');
        Check("CRLF：结构补丁保持 CRLF", crlfOk, crlfOp == null ? crlfSkip : "mixed LF");
        try { File.Delete(crlfFile); } catch { }

        // 已经包在 Border 里的 TextBlock：再改背景应更新父 Border，不能套第二层
        string nestedFile = Path.Combine(Path.GetTempPath(), "nested-" + Guid.NewGuid().ToString("N")[..6] + ".xaml");
        string nestedText =
            "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n"
            + "        xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n"
            + "    <Border Background=\"#111111\">\n"
            + "        <TextBlock x:Name=\"T\" Text=\"x\"/>\n"
            + "    </Border>\n"
            + "</Window>\n";
        File.WriteAllText(nestedFile, nestedText, new System.Text.UTF8Encoding(false));
        var nestedOp = QScope.Arch.Wpf.XamlPatcher.BuildMerged(nestedFile, "T", "TextBlock",
            new Dictionary<string, string> { ["bg"] = "#222222" }, out var nestedSkip, out var nestedIgnored);
        bool nestedOk = false;
        string nestedErr = nestedSkip;
        if (nestedOp != null)
        {
            string applied = nestedText.Remove(nestedOp.Offset, nestedOp.Length).Insert(nestedOp.Offset, nestedOp.Replacement!);
            int borderCount = applied.Split("<Border", StringSplitOptions.None).Length - 1;
            try
            {
                System.Xml.Linq.XDocument.Parse(applied);
                nestedOk = borderCount == 1
                    && applied.Contains("Background=\"#222222\"", StringComparison.Ordinal)
                    && applied.Contains("x:Name=\"T\"", StringComparison.Ordinal);
                if (!nestedOk) nestedErr = "borderCount=" + borderCount;
            }
            catch (Exception ex) { nestedErr = ex.Message; }
        }
        Check("已包 Border：更新父级而不是重复包裹", nestedOk, nestedErr);
        try { File.Delete(nestedFile); } catch { }

        // ---- 绑定覆盖提示：TxtBound 的 Text 是绑定，改它必须在宿主日志里看到提示 ----
        var notices = new List<string>();
        void OnLog(string m) { if (m.Contains("绑定驱动", StringComparison.Ordinal)) notices.Add(m); }
        session.OnLog += OnLog;
        var bound = nodes.First(n => n.ObjectName == "TxtBound");
        SendAndWait(session, $"SET:{bound.Id[1..]}:text:覆盖绑定");
        bool noticeOk = WaitUntil(() => notices.Count > 0, 6_000);
        session.OnLog -= OnLog;
        Check("绑定属性覆盖：宿主日志有提示", noticeOk,
            notices.Count > 0 ? notices[0] : "no notice");

        // ---- 控件名保护：所有改造都不许改 x:Name ----
        var namedAfter = Flatten(SendAndWait(session, "TREE") ?? new TreeSnapshot())
            .FirstOrDefault(n => n.ObjectName == "BtnPrimary");
        Check("控件名未被改动（BtnPrimary）", namedAfter != null);

        // ---- 命令队列：150ms 内连发 5 条 SET，不能只剩最后一条或丢中间态 ----
        for (int i = 21; i <= 25; i++)
            session.SendCommand($"SET:{titleRaw}:fontSize:{i}");
        bool burstOk = WaitUntil(() =>
        {
            var tree = SendAndWait(session, "TREE");
            var n = tree == null ? null : Flatten(tree).FirstOrDefault(x => x.ObjectName == "TxtTitle");
            return n?.Font?.Size == 25;
        }, 12_000);
        Check("命令队列：连发 5 条 SET 不丢（最终 25）", burstOk);

        int lastChanged = -1;
        session.OnChangedCount += n => lastChanged = n;
        SendAndWait(session, $"SET:{titleRaw}:toolTip:队列计数");
        bool countUp = WaitUntil(() => lastChanged > 0, 6_000);
        Check("未保存计数：SET 后 > 0", countUp, lastChanged.ToString());
        SendAndWait(session, "CLEAR");
        SendAndWait(session, "TREE");   // 排空此前 SET 产生的滞后树
        bool cleared = WaitUntil(() => lastChanged == 0, 12_000);
        Check("未保存计数：CLEAR 后归零", cleared, lastChanged.ToString());

        // ---- 面板能力位：WPF 没有 QSS hover；圆角只给 Border ----
        Check("面板：悬浮色编辑器可用", nodes.All(n => n.HoverEditable));
        Check("面板：TextBlock 不展示圆角", !titleNode.RadiusEditable);
        Check("面板：Border 展示圆角", nodes.Any(n => n.Cls == "Border" && n.RadiusEditable));

        // ---- 颜色 / 勾选 / 选中预览（“改了又回去”的主要来源） ----
        SendAndWait(session, $"SET:{titleRaw}:fg:#123456");
        // 连发/批量命令后可能收到早先的树事件，这里按“最终值”等，避免拿旧快照断言
        bool fgOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "TxtTitle" && n.Fg == "#123456");
        }, 8_000);
        Check("SET 前景色生效", fgOk);

        var chkNode = nodes.First(n => n.ObjectName == "ChkEnabled");
        SendAndWait(session, $"SET:{chkNode.Id[1..]}:checked:1");
        bool chkOk = WaitUntil(() =>
        {
            var t = SendAndWait(session, "TREE");
            return t != null && Flatten(t).Any(n => n.ObjectName == "ChkEnabled" && n.Checked == true);
        }, 8_000);
        Check("SET 勾选生效", chkOk);

        var previewTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPreviewPath(string path) => previewTcs.TrySetResult(path);
        session.OnPreview += OnPreviewPath;
        session.SendCommand($"SELECT:{titleRaw}");
        bool gotPreview = previewTcs.Task.Wait(TimeSpan.FromSeconds(6));
        session.OnPreview -= OnPreviewPath;
        string previewPath = gotPreview ? previewTcs.Task.Result : "";
        // 探针写 PNG 与宿主读文件可能撞在同一瞬间（IOException），这里按“长度稳定”重读
        byte[] previewSig = gotPreview && File.Exists(previewPath) ? ReadStable(previewPath) : Array.Empty<byte>();
        Check("选中预览：收到图片", gotPreview && File.Exists(previewPath) && new FileInfo(previewPath).Length > 500,
            previewPath.Length > 0 ? previewPath : "timeout");
        Check("选中预览：PNG 头正确",
            previewSig.Length >= 4 && previewSig[0] == 0x89 && previewSig[1] == 0x50 && previewSig[2] == 0x4E && previewSig[3] == 0x47);

        bool highlightOk = WaitUntil(() =>
        {
            try { return File.Exists(probeLog) && File.ReadAllText(probeLog)
                .Contains("select-highlight: " + titleNode.Id, StringComparison.Ordinal); }
            catch { return false; }
        }, 4_000);
        string logText = File.Exists(probeLog) ? File.ReadAllText(probeLog) : "";
        Check("选中即高亮：目标窗口画了框", highlightOk,
            logText.Contains("select-highlight-skip", StringComparison.Ordinal) ? "no adorner layer" : "no log");
        Check("高亮样式与 Qt 统一（选中 #FF3296）",
            logText.Contains("select-highlight: " + titleNode.Id + " #FF3296", StringComparison.Ordinal));

        // ---- M4：缩略图与拾取 ----
        string thumb = Path.Combine(Path.GetTempPath(), "wpf-thumb-" + Guid.NewGuid().ToString("N")[..8] + ".png");
        bool thumbOk = session.CaptureThumbnailAsync(thumb, 6000).GetAwaiter().GetResult();
        byte[] sig = thumbOk && File.Exists(thumb) ? File.ReadAllBytes(thumb).Take(4).ToArray() : Array.Empty<byte>();
        Check("缩略图：抓取成功", thumbOk && File.Exists(thumb) && new FileInfo(thumb).Length > 2000,
            File.Exists(thumb) ? new FileInfo(thumb).Length.ToString() : "missing");
        Check("缩略图：PNG 头正确",
            sig.Length == 4 && sig[0] == 0x89 && sig[1] == 0x50 && sig[2] == 0x4E && sig[3] == 0x47);
        try { File.Delete(thumb); } catch { }

        var pickTcs = new TaskCompletionSource<UiNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPickNode(UiNode n) => pickTcs.TrySetResult(n);
        session.OnClick += OnPickNode;
        int cx = titleNode.ScreenX + Math.Max(1, titleNode.W) / 2;
        int cy = titleNode.ScreenY + Math.Max(1, titleNode.H) / 2;
        session.SendCommand($"PICKAT:{cx}:{cy}");
        bool gotPick = pickTcs.Task.Wait(TimeSpan.FromSeconds(6));
        session.OnClick -= OnPickNode;
        Check("拾取：命中标题节点", gotPick && pickTcs.Task.Result.ObjectName == "TxtTitle",
            gotPick ? pickTcs.Task.Result.ObjectName : "timeout");
        session.SendCommand("PICK_OFF");

        session.Stop();
        Check("停止后不在运行", !session.IsRunning);

        // ---- M3：XAML 回写（在 fixture 副本上做，绝不改仓库文件） ----
        string tempRoot = Path.Combine(Path.GetTempPath(), "wpf-wb-" + Guid.NewGuid().ToString("N")[..8]);
        string tempData = Path.Combine(Path.GetTempPath(), "wpf-wb-data-" + Guid.NewGuid().ToString("N")[..8]);
        CopyDir(fixture, tempRoot);
        try
        {
            using var wb = new WpfProbeSession();
            var treeTcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            wb.OnTree += snap => treeTcs.TrySetResult(snap);
            wb.OnLog += msg => Console.WriteLine("  [wb] " + msg);

            bool started2 = wb.Start(new ProbeLaunchContext
            {
                WorkDir = tempRoot,
                Entry = "WpfDemo.csproj",
                DataDir = tempData,
            });
            Check("写回：副本启动成功", started2);

            var wbSnap = started2 && treeTcs.Task.Wait(TimeSpan.FromSeconds(15)) ? treeTcs.Task.Result : null;
            Check("写回：收到副本树", wbSnap != null);
            if (wbSnap != null)
            {
                var wbNodes = Flatten(wbSnap).ToList();
                var wbTitle = wbNodes.First(n => n.ObjectName == "TxtTitle");
                var wbUnnamed = wbNodes.First(n => n.Cls == "Button" && string.IsNullOrEmpty(n.ObjectName));

                SendAndWait(wb, $"SET:{wbTitle.Id[1..]}:text:回写测试");
                SendAndWait(wb, $"SET:{wbTitle.Id[1..]}:bg:#445566");
                var wbBtn = wbNodes.First(n => n.ObjectName == "BtnPrimary");
                SendAndWait(wb, $"SET:{wbBtn.Id[1..]}:radius:8");
                SendAndWait(wb, $"SET:{wbBtn.Id[1..]}:shadow:1");
                SendAndWait(wb, $"SET:{wbTitle.Id[1..]}:shadow:1");
                SendAndWait(wb, $"SET:{wbTitle.Id[1..]}:underline:1");
                SendAndWait(wb, $"SET:{wbTitle.Id[1..]}:strikeout:1");
                SendAndWait(wb, $"SET:{wbUnnamed.Id[1..]}:text:未命名不该回写");

                var patchTcs = new TaskCompletionSource<SourcePatch>(TaskCreationOptions.RunContinuationsAsynchronously);
                wb.OnPatch += p => patchTcs.TrySetResult(p);
                var patchLog = wb.WaitForLogAsync("PATCH_ALL:", 8000);
                wb.SendCommand("PATCH_ALL");
                bool gotLog = patchLog.Wait(TimeSpan.FromSeconds(9)) && patchLog.Result?.Contains("PATCH_ALL:") == true;
                var patch = patchTcs.Task.Wait(TimeSpan.FromSeconds(5)) ? patchTcs.Task.Result : null;

                Check("写回：生成补丁事件", patch != null);
                Check("写回：补丁指向 MainWindow.xaml",
                    patch?.MultiFiles?.Any(f => f.File.EndsWith("MainWindow.xaml", StringComparison.OrdinalIgnoreCase)) == true,
                    string.Join(",", patch?.MultiFiles?.Select(f => f.File) ?? new List<string>()));
                Check("写回：新值进入补丁",
                    patch?.MultiFiles?.Any(f => f.Edits?.Any(e =>
                        e.New.Contains("Border Background", StringComparison.Ordinal)
                        || e.New.Contains("TextBlock.Effect", StringComparison.Ordinal)
                        || e.New.Contains("回写测试")) == true) == true);
                Check("写回：TextBlock 背景包 Border",
                    patch?.MultiFiles?.Any(f => f.Edits?.Any(e =>
                        e.New.Contains("Border Background", StringComparison.Ordinal)
                        || e.New.Contains("TextBlock.Effect", StringComparison.Ordinal)) == true) == true);
                Check("写回：未命名控件被跳过",
                    patch?.Skipped?.Any(x => x.Contains("未命名")) == true,
                    string.Join("；", patch?.Skipped ?? new List<string>()));
                Check("写回：PATCH_ALL 有日志", gotLog);

                var applyLog = wb.WaitForLogAsync("APPLY_", 8000);
                wb.SendCommand("APPLY");
                bool applied = applyLog.Wait(TimeSpan.FromSeconds(9)) && applyLog.Result?.Contains("APPLY_OK") == true;
                Check("写回：APPLY 成功", applied);
                string wbXaml = File.ReadAllText(Path.Combine(tempRoot, "MainWindow.xaml"));
                Check("写回：XAML 文件已更新", wbXaml.Contains("Text=\"回写测试\""));
                Check("写回：XAML 出现 Border 包裹且 x:Name 保留",
                    wbXaml.Contains("<Border Background=\"#445566\">") && wbXaml.Contains("x:Name=\"TxtTitle\""));
                Check("写回：阴影 Effect 写入",
                    wbXaml.Contains("<Button.Effect>") && wbXaml.Contains("<DropShadowEffect"));
                Check("写回：下划线与删除线合并",
                    wbXaml.Contains("TextDecorations=\"Underline, Strikethrough\""));
                Check("写回：TextBlock 背景+阴影合并",
                    wbXaml.Contains("<Border Background=\"#445566\">") && wbXaml.Contains("<TextBlock.Effect>"));
                Check("写回：Button 圆角模板写入且 x:Name 保留",
                    wbXaml.Contains("CornerRadius=\"8\"") && wbXaml.Contains("<ControlTemplate TargetType=\"Button\">")
                    && wbXaml.Contains("x:Name=\"BtnPrimary\""));
                string wbXmlError = "";
                try { System.Xml.Linq.XDocument.Parse(wbXaml); }
                catch (Exception ex) { wbXmlError = ex.Message; }
                Check("写回：XAML 结构合法", wbXmlError.Length == 0, wbXmlError);
                // 备份与历史统一落到工程数据目录（宿主历史面板按同一布局回退）：
                // backup\<时间戳>-<guid>-<文件名>\ 与 history.jsonl
                string backupRoot = Path.Combine(tempData, "backup");
                var backups = Directory.Exists(backupRoot)
                    ? Directory.GetDirectories(backupRoot)
                    : Array.Empty<string>();
                Check("写回：备份已生成",
                    backups.Length > 0 && Directory.GetFiles(backups[0]).Length > 0,
                    backupRoot);
                Check("写回：改动历史已记录",
                    File.Exists(Path.Combine(tempData, "history.jsonl"))
                    && File.ReadAllText(Path.Combine(tempData, "history.jsonl")).Contains("wpf-patch"));
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
            try { Directory.Delete(tempData, true); } catch { }
        }

        return Finish();
    }

    private static IEnumerable<UiNode> Flatten(TreeSnapshot snap)
    {
        var list = new List<UiNode>();
        void Walk(UiNode n)
        {
            list.Add(n);
            foreach (var c in n.Children ?? new()) Walk(c);
        }
        foreach (var w in snap.Windows ?? new()) Walk(w);
        return list;
    }

    private static TreeSnapshot? SendAndWait(WpfProbeSession session, string cmd)
    {
        var tcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnTree(TreeSnapshot s) => tcs.TrySetResult(s);
        session.OnTree += OnTree;
        try
        {
            session.SendCommand(cmd);
            return tcs.Task.Wait(TimeSpan.FromSeconds(8)) ? tcs.Task.Result : null;
        }
        finally { session.OnTree -= OnTree; }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(src, dst));
        foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            string target = file.Replace(src, dst);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>探针可能在写文件，读取重试到“读得到且长度稳定”。</summary>
    private static byte[] ReadStable(string path)
    {
        byte[]? last = null;
        for (int i = 0; i < 20; i++)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (bytes.Length > 0 && bytes.Length == last?.Length) return bytes;
                last = bytes;
            }
            catch { }
            Thread.Sleep(100);
        }
        return last ?? Array.Empty<byte>();
    }

    private static bool WaitUntil(Func<bool> cond, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (cond()) return true;
            Thread.Sleep(100);
        }
        return cond();
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"  [{(ok ? "+OK" : "FAIL")}] {name}" + (ok || detail.Length == 0 ? "" : "：" + detail));
        if (ok) _pass++; else _fail++;
    }

    private static int Finish()
    {
        Console.WriteLine(_fail == 0 ? $"WPFSMOKE PASS（{_pass} 项）" : $"WPFSMOKE FAIL（{_fail} 失败）");
        return _fail == 0 ? 0 : 1;
    }
}
