// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Profile = QScope.Sdk.ElementProfile;
using Cat = QScope.Sdk.ElementCategory;
using Sec = QScope.Sdk.PanelSection;
using Tr = QScope.Sdk.ElementTraits;
using NodeFacts = QScope.Sdk.NodeFacts;
using WNF = QScope.Arch.Html.WebNodeFacts;
using WN = QScope.Arch.Html.WebNode;

// 网页模式端到端冒烟：加载 demo-web 工程，验证 probe.js 的
// 枚举 / 实时修改 / 定位 / 拾取链路（不测 WPF 窗口 UI，那部分靠人工验收）。
//
// 用法：dotnet run --project tests/WebSmoke   （或传入工程根目录参数）
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        string? root = args.Length > 0 ? args[0]
            : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "demo-web");
        root = Path.GetFullPath(root!);

        if (!Directory.Exists(root) || !File.Exists(Path.Combine(root, "index.html")))
        {
            Console.Error.WriteLine($"[websmoke] 未找到 demo 工程：{root}");
            return 64;
        }

        string probePath = Path.Combine(root, "..", "plugins", "QScope.Arch.Html", "inject", "probe.js");
        probePath = Path.GetFullPath(probePath);
        if (!File.Exists(probePath))
        {
            Console.Error.WriteLine($"[websmoke] 未找到 probe.js：{probePath}");
            return 64;
        }
        string probeJs = File.ReadAllText(probePath);

        int exitCode = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window
        {
            Width = 1100, Height = 700,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 80, Top = 60,           // 屏幕内：屏幕外的窗口可能被合成挂起
            ShowInTaskbar = false,
            ShowActivated = false,
            Content = new System.Windows.Controls.Grid(),
        };

        window.Closed += (_, _) => Console.WriteLine("[websmoke] !! 主窗口被关闭");
        window.Loaded += async (_, _) =>
        {
            try
            {
                exitCode = await RunSmokeAsync(window, root, probeJs);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[websmoke] !! 未处理异常：" + ex);
                exitCode = 1;
            }
            app.Shutdown(exitCode);
        };
        app.Run(window);
        return exitCode;
    }

    private static async Task<int> RunSmokeAsync(Window window, string root, string probeJs)
    {
    int failures = 0;
    void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"  [{'+' + (ok ? "OK" : "FAIL")}] {name}" + (ok ? "" : $"：{detail}"));
        if (!ok) failures++;
    }

    // 0) DOM 树过滤回归（纯逻辑：放在浏览器初始化之前，避免被浏览器环境
    //    问题（残留 WebView2 进程导致收尾挂住）挡住而测不到）
    Console.WriteLine("---- DOM 树过滤 ----");
    {
        QScope.Arch.Html.WebNode Mk(string tag, bool visible,
            params QScope.Arch.Html.WebNode[] kids)
        {
            var n = new QScope.Arch.Html.WebNode { Tag = tag, Visible = visible };
            foreach (var k in kids) n.Kids.Add(k);
            return n;
        }
        var changed = new List<QScope.Arch.Html.WebNode>();
        // 结构：div(可见) ├─ div(隐藏，Modal/Overlay) └─ button#ok(可见)
        var webTree = Mk("div", true,
            Mk("div", false),
            new QScope.Arch.Html.WebNode { Tag = "button", IdAttr = "ok", Visible = true });

        // 默认：隐藏元素收起，可见元素保留
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { webTree }, "", false, changed);
        Check("过滤：默认收起隐藏元素",
            webTree.Kids[0].UIVisible == Visibility.Collapsed
            && webTree.Kids[1].UIVisible == Visibility.Visible
            && webTree.UIVisible == Visibility.Visible,
            "modal=" + webTree.Kids[0].UIVisible);

        // 勾上「隐藏」：隐藏元素也显示（这个开关以前在网页模式点了没反应）
        changed.Clear();
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { webTree }, "", true, changed);
        Check("过滤：显示隐藏元素后 Modal 回到可见",
            webTree.Kids[0].UIVisible == Visibility.Visible,
            "modal=" + webTree.Kids[0].UIVisible);

        // 关键字：只留命中项及其路径，路径自动展开
        changed.Clear();
        webTree.IsExpanded = false;
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { webTree }, "ok", false, changed);
        Check("过滤：关键字只留命中项并展开路径",
            webTree.Kids[1].UIVisible == Visibility.Visible
            && webTree.Kids[0].UIVisible == Visibility.Collapsed
            && webTree.IsExpanded,
            "btn=" + webTree.Kids[1].UIVisible + " expanded=" + webTree.IsExpanded);

        // 类别过滤（OPT-001 第 4 步）：只留命中类别的节点，祖先保留作路径。
        // 网页侧此前没有断言——PyQt 侧有 UiTreeFilter 的，两边对称的逻辑都要钉住。
        changed.Clear();
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { webTree }, "", false, changed,
            ElementCategory.Button);
        Check("过滤：类别只留按钮自身，祖先保留作路径",
            webTree.UIVisible == Visibility.Visible
            && webTree.Kids[1].UIVisible == Visibility.Visible
            && webTree.Kids[0].UIVisible == Visibility.Collapsed,
            $"btn={webTree.Kids[1].UIVisible} modal={webTree.Kids[0].UIVisible}");
        // 类别与隐藏开关叠加：modal 是隐藏 div（Dominant 兜底为 Container），
        // 只切类别它仍收起（self = catHit && (showHidden || Visible)）；
        // 再勾上「显示隐藏元素」才可见，按钮（Button 类）则收起——两个条件是叠加不是覆盖
        changed.Clear();
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { webTree }, "", true, changed,
            ElementCategory.Container);
        Check("过滤：类别=容器 + 显示隐藏 → modal 可见、按钮收起",
            webTree.Kids[0].UIVisible == Visibility.Visible
            && webTree.Kids[1].UIVisible == Visibility.Collapsed,
            $"modal={webTree.Kids[0].UIVisible} btn={webTree.Kids[1].UIVisible}");

        // ---- OPT-052：dev server 映射会话的路径映射（纯逻辑） ----
        Check("路径映射：/index.html → index.html",
            QScope.Arch.Html.PagePathMapper.MapToSource("/index.html") == "index.html");
        Check("路径映射：站点根 / → index.html",
            QScope.Arch.Html.PagePathMapper.MapToSource("/") == "index.html"
            && QScope.Arch.Html.PagePathMapper.MapToSource("") == "index.html");
        Check("路径映射：URL 编码解码（%20）",
            QScope.Arch.Html.PagePathMapper.MapToSource("/my%20page.html") == "my page.html");
        Check("路径映射：SPA 路由原样返回（不猜文件名）",
            QScope.Arch.Html.PagePathMapper.MapToSource("/about") == "about");
        Check("路径映射：防目录穿越（../ 逃逸返回 null）",
            QScope.Arch.Html.PagePathMapper.ResolveFull("C:////tmp////site", "..\\..\\windows\\system32\\evil") == null);
        Check("路径映射：同前缀兄弟目录不放行（site ≠ site2）",
            QScope.Arch.Html.PagePathMapper.ResolveFull("C:////tmp////site", "..\\site2\\x.html") == null);

        // ---- OPT-053：Tailwind / 工具类工程检测（纯逻辑） ----
        Check("Tailwind 检测：任意值语法命中 1 个即疑似",
            QScope.Arch.Html.WebPatcher.LooksLikeUtilityClasses("bg-[#123456] rounded"));
        Check("Tailwind 检测：两个间距类命中",
            QScope.Arch.Html.WebPatcher.LooksLikeUtilityClasses("p-4 mt-2"));
        Check("Tailwind 检测：普通 class 不误报",
            !QScope.Arch.Html.WebPatcher.LooksLikeUtilityClasses("hero title-main")
            && !QScope.Arch.Html.WebPatcher.LooksLikeUtilityClasses("")
            && !QScope.Arch.Html.WebPatcher.LooksLikeUtilityClasses(null));

        // ---- 自动更新的版本解析（纯逻辑）：NAS 目录页 nginx autoindex 格式 ----
        var dirPage = "<a href=\"../\">../</a>\n"
            + "<a href=\"QScope_Setup_1.2.0.exe\">QScope_Setup_1.2.0.exe</a>\n"
            + "<a href=\"QScope_Setup_1.3.0.exe\">QScope_Setup_1.3.0.exe</a>";
        var latest = QScope.Host.Services.Updater.FindLatest(dirPage, "QScope");
        Check("更新解析：目录页取最新版本（1.2.0 与 1.3.0 并存取 1.3.0）",
            latest != null && latest.Value.VersionText == "1.3.0"
            && latest.Value.FileName == "QScope_Setup_1.3.0.exe",
            latest?.ToString() ?? "null");
        var latest2 = QScope.Host.Services.Updater.FindLatest(
            "<a href=\"QScope_Setup_1.10.0.exe\">QScope_Setup_1.10.0.exe</a>"
            + "<a href=\"QScope_Setup_1.9.0.exe\">QScope_Setup_1.9.0.exe</a>", "QScope");
        Check("更新解析：版本数字比较（1.10.0 > 1.9.0，不是字符串比）",
            latest2 != null && latest2.Value.VersionText == "1.10.0",
            latest2?.ToString() ?? "null");
        Check("更新解析：目录里没有安装包返回 null",
            QScope.Host.Services.Updater.FindLatest("<p>empty</p>", "QScope") == null);

        // 关键字命中隐藏元素：默认仍不显示（不能因为搜到就放出来）        changed.Clear();
        var hiddenMatch = Mk("div", false);
        hiddenMatch.ClassAttr = "modal";
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { hiddenMatch }, "modal", false, changed);
        Check("过滤：搜到的隐藏元素默认仍收起",
            hiddenMatch.UIVisible == Visibility.Collapsed);

        // changed 只收录可见性真正翻转的节点（否则白刷绑定）
        changed.Clear();
        var stable = Mk("div", true);
        QScope.Arch.Html.WebTreeFilter.Apply(new[] { stable }, "", false, changed);
        Check("过滤：可见性未变不触发刷新通知", changed.Count == 0,
            "changed=" + changed.Count);
    }

    // 0b) 属性面板「停顿即提交」回归（DebouncedCommit）
    // 历史 bug：四个编辑器拷贝全都漏订 Timer.Tick —— 定时器到点没人听，
    // 「输入停顿即实时生效」是死代码，用户输完什么都不会发生，只能按回车。
    {
        var grid = (System.Windows.Controls.Grid)window.Content;
        var testBoxes = new List<System.Windows.Controls.TextBox>();
        System.Windows.Controls.TextBox NewBox(string text, Action commit,
            Func<bool>? shouldArm = null)
        {
            var t = new System.Windows.Controls.TextBox { Text = text, Width = 200 };
            grid.Children.Add(t);
            testBoxes.Add(t);
            t.Tag = QScope.Sdk.DebouncedCommit.Bind(t, shouldArm ?? (() => true), commit);
            return t;
        }
        System.Windows.Input.KeyEventArgs EnterArgs(System.Windows.UIElement target)
        {
            var src = System.Windows.PresentationSource.FromVisual(target)
                ?? System.Windows.PresentationSource.FromVisual(window);
            return new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, src!, 0,
                System.Windows.Input.Key.Enter)
            { RoutedEvent = System.Windows.UIElement.KeyDownEvent };
        }

        // ① 核心回归：输入停顿 300ms 自动提交，无需回车/失焦
        int c1 = 0;
        var tb1 = NewBox("old", () => c1++);
        tb1.Text = "new";                       // TextChanged → 排定 300ms 提交
        Check("停顿提交：排定后（同步段内）尚未提交", c1 == 0, $"commits={c1}");
        await Task.Delay(450);                  // 调度器继续泵消息，定时器到点
        Check("停顿提交：停顿 300ms 自动提交（无需回车/失焦）", c1 == 1, $"commits={c1}");

        // ② 回车：同步立即提交，且已停表不会补第二刀
        int c2 = 0;
        var tb2 = NewBox("a", () => c2++);
        tb2.Text = "b";
        tb2.RaiseEvent(EnterArgs(tb2));
        Check("回车立即提交（同步生效，不等定时器）", c2 == 1, $"commits={c2}");
        await Task.Delay(450);
        Check("回车提交后定时器不会补第二刀", c2 == 1, $"commits={c2}");

        // ③ 半成品输入（"1."）不排定自动提交
        System.Windows.Controls.TextBox? tb3 = null;
        int c3 = 0;
        tb3 = NewBox("", () => c3++, () => double.TryParse(tb3?.Text?.Trim(), out _));
        tb3!.Text = "-";
        await Task.Delay(450);
        Check("半成品输入（「-」）不会自动提交", c3 == 0, $"commits={c3}");

        // ④ 失焦兜底提交
        int c4 = 0;
        var tb4 = NewBox("x", () => c4++);
        tb4.Text = "y";
        tb4.RaiseEvent(new System.Windows.RoutedEventArgs(
            System.Windows.UIElement.LostFocusEvent, tb4));
        Check("失焦兜底提交", c4 == 1, $"commits={c4}");
        await Task.Delay(450);
        Check("失焦提交后定时器不会补刀", c4 == 1, $"commits={c4}");

        // ⑤ 面板重建（卸载）后，旧编辑器的待执行提交必须撤掉
        int c5 = 0;
        var tb5 = NewBox("p", () => c5++);
        tb5.Text = "q";
        tb5.RaiseEvent(new System.Windows.RoutedEventArgs(
            System.Windows.FrameworkElement.UnloadedEvent, tb5));
        await Task.Delay(450);
        Check("面板重建（卸载）后旧编辑器不会补刀", c5 == 0, $"commits={c5}");

        // ⑥ 返回的强制提交动作：先停表再提交（面板重建前 Flush 用）
        int c6 = 0;
        var tb6 = NewBox("m", () => c6++);
        tb6.Text = "n";
        (tb6.Tag as Action)!.Invoke();
        Check("强制提交（面板重建前 Flush）", c6 == 1, $"commits={c6}");
        await Task.Delay(450);
        Check("强制提交后定时器不会补刀", c6 == 1, $"commits={c6}");

        foreach (var t in testBoxes) grid.Children.Remove(t);
    }


    // 0c) 数值微调 + 字体过滤纯逻辑（PropInput：▲▼ 步进按钮与 PS 式字体下拉共用）
    {
        // ---- NumericStep：网页 MakeNum 与 PyQt MakeNumericEditor 共用 ----
        Check("步进：10 +1 = 11",
            QScope.Sdk.NumericStep.Next("10", 1, 0, 100) == "11");
        Check("步进：10 -1 = 9",
            QScope.Sdk.NumericStep.Next("10", -1, 0, 100) == "9");
        Check("步进：上限夹取（99 +5，max 100）",
            QScope.Sdk.NumericStep.Next("99", 5, 0, 100) == "100");
        Check("步进：下限夹取（1 -5，min 0）",
            QScope.Sdk.NumericStep.Next("1", -5, 0, 100) == "0");
        Check("步进：空文本从 0 起算",
            QScope.Sdk.NumericStep.Next("", 1, 0, 100) == "1");
        Check("步进：无法解析从 0 起算",
            QScope.Sdk.NumericStep.Next("abc", 1, 0, 100) == "1");
        Check("步进：负值夹取到 min",
            QScope.Sdk.NumericStep.Next("-3", 1, 0, 100) == "0");
        Check("步进：小数保留（1.25 +0.25 = 1.5）",
            QScope.Sdk.NumericStep.Next("1.25", 0.25, 0, 10) == "1.5");
        Check("步进：整数值去小数位（1.0 +0 = 1）",
            QScope.Sdk.NumericStep.Next("1.0", 0, 0, 10) == "1");
        Check("步进：字号范围（300 +1，max 300）",
            QScope.Sdk.NumericStep.Next("300", 1, 1, 300) == "300");

        // ---- FontCatalog.Filter ----
        var all = new List<string> { "Arial", "Segoe UI", "segoe script", "Times New Roman" };
        var hit = QScope.Sdk.FontCatalog.Filter(all, "se");
        Check("字体过滤：大小写不敏感子串（命中 Segoe UI / segoe script）",
            hit.Count == 2 && hit.Contains("Segoe UI") && hit.Contains("segoe script"));
        Check("字体过滤：空文本返回全量",
            QScope.Sdk.FontCatalog.Filter(all, "").Count == all.Count);
        Check("字体过滤：空白文本返回全量",
            QScope.Sdk.FontCatalog.Filter(all, "  ").Count == all.Count);
        Check("字体过滤：无命中返回空列表",
            QScope.Sdk.FontCatalog.Filter(all, "zzz").Count == 0);
        Check("字体过滤：全量引用直通（同引用，避免无谓重建）",
            ReferenceEquals(QScope.Sdk.FontCatalog.Filter(all, ""), all));
        var sysFonts = QScope.Sdk.FontCatalog.SystemFamilies();
        Check("系统字体目录：非空且已排序",
            sysFonts.Count > 0 &&
            sysFonts.SequenceEqual(sysFonts.OrderBy(x => x, System.StringComparer.OrdinalIgnoreCase)),
            $"count={sysFonts.Count}");

        // ---- 数值输入校验：挡住 .NET Core 3.0+ 会接受的 NaN / Infinity ----
        Check("数值校验：拒绝 NaN（TryParse 会把它当合法 double）",
            !QScope.Sdk.NumericStep.IsNumber("NaN"));
        Check("数值校验：拒绝 Infinity / -Infinity",
            !QScope.Sdk.NumericStep.IsNumber("Infinity")
            && !QScope.Sdk.NumericStep.IsNumber("-Infinity"));
        Check("数值校验：接受普通数字（含负号/小数/科学计数）",
            QScope.Sdk.NumericStep.IsNumber("12")
            && QScope.Sdk.NumericStep.IsNumber("-3.5")
            && QScope.Sdk.NumericStep.IsNumber("1e3"));
        Check("数值校验：拒绝空串与文本",
            !QScope.Sdk.NumericStep.IsNumber("")
            && !QScope.Sdk.NumericStep.IsNumber("abc")
            && !QScope.Sdk.NumericStep.IsNumber(null));
        Check("步进：当前是 NaN 时按 0 起算（不被 NaN 污染）",
            QScope.Sdk.NumericStep.Next("NaN", 5, 0, 100) == "5");

        // ---- 树合并：用户折叠的分支不能被增量刷新弹开 ----
        var mergeRoots = new System.Collections.ObjectModel.ObservableCollection<QScope.Arch.Html.WebNode>();
        QScope.Arch.Html.WebTreeMerge.Merge(mergeRoots, new List<QScope.Arch.Html.WebNode>
        {
            new() { Path = "body > div:nth-of-type(1)", Tag = "DIV", Visible = true },
        });
        Check("树合并：新顶层节点默认展开（不用每次手动点开）",
            mergeRoots.Count == 1 && mergeRoots[0].IsExpanded);
        mergeRoots[0].IsExpanded = false;   // 用户手动折叠
        QScope.Arch.Html.WebTreeMerge.Merge(mergeRoots, new List<QScope.Arch.Html.WebNode>
        {
            new() { Path = "body > div:nth-of-type(1)", Tag = "DIV", Visible = true },
        });
        Check("树合并：增量刷新不会把用户折叠的顶层分支又弹开",
            mergeRoots.Count == 1 && !mergeRoots[0].IsExpanded);

        // ---- 焦点归属键：富文本多片段同属性不能撞车 ----
        Check("焦点键：无片段索引时就是属性名",
            QScope.Sdk.EditorKeys.Of("fontSize") == "fontSize");
        Check("焦点钥匙：不同片段的同属性键不碰撞",
            QScope.Sdk.EditorKeys.Of("fontSize", 0) != QScope.Sdk.EditorKeys.Of("fontSize", 1)
            && QScope.Sdk.EditorKeys.Of("color", 2) != QScope.Sdk.EditorKeys.Of("color", 3));
        Check("焦点钥匙：显式 null 与省略参数等价",
            QScope.Sdk.EditorKeys.Of("text", null) == QScope.Sdk.EditorKeys.Of("text"));
        Check("焦点钥匙：带索引时仍含属性名（便于日志排查）",
            QScope.Sdk.EditorKeys.Of("fontSize", 1).Contains("fontSize"));

        // ---- 文字对齐四档映射（computed 值比四档多：start/end 要归一） ----
        Check("对齐：computed 归一（left/start→左，end→右）",
            QScope.Sdk.TextAlign.IndexFromComputed("left") == 0
            && QScope.Sdk.TextAlign.IndexFromComputed("start") == 0
            && QScope.Sdk.TextAlign.IndexFromComputed("END") == 2);
        Check("对齐：computed 归一（center/right/justify）",
            QScope.Sdk.TextAlign.IndexFromComputed("center") == 1
            && QScope.Sdk.TextAlign.IndexFromComputed("right") == 2
            && QScope.Sdk.TextAlign.IndexFromComputed("justify") == 3);
        Check("对齐：未知/空值按「左」（与浏览器默认一致）",
            QScope.Sdk.TextAlign.IndexFromComputed("") == 0
            && QScope.Sdk.TextAlign.IndexFromComputed(null) == 0
            && QScope.Sdk.TextAlign.IndexFromComputed("blah") == 0);
        Check("对齐：档位 → CSS 值（四档全对）",
            QScope.Sdk.TextAlign.ToCss(0) == "left"
            && QScope.Sdk.TextAlign.ToCss(1) == "center"
            && QScope.Sdk.TextAlign.ToCss(2) == "right"
            && QScope.Sdk.TextAlign.ToCss(3) == "justify");
        Check("对齐：越界档位按「左」兜底",
            QScope.Sdk.TextAlign.ToCss(9) == "left"
            && QScope.Sdk.TextAlign.ToCss(-1) == "left");

        // ---- 撤销决策（UndoPlan）：三种分流 + 截断保护 ----
        // 参数顺序：isText, textTruncated, hadPrevChange, prevValue, wasInline
        var up = QScope.Arch.Html.UndoPlan.Decide;
        Check("撤销：原本没内联该属性 → 移除内联（不能把继承值钉成内联）",
            up(false, false, false, null, false).Action == QScope.Arch.Html.UndoPlan.Action.Unset);
        Check("撤销：原本内联过 → 还原原值",
            up(false, false, false, "#FF0000", true) is { Action: QScope.Arch.Html.UndoPlan.Action.SetBack, Value: "#FF0000" });
        Check("撤销：会话内改过 → 用上一条记录的值（最准，优先于内联判断）",
            up(false, false, true, "14px", false) is { Action: QScope.Arch.Html.UndoPlan.Action.SetBack, Value: "14px" });
        Check("撤销：文本改动 → 还原快照里的原文",
            up(true, false, false, "标题", false) is { Action: QScope.Arch.Html.UndoPlan.Action.SetBack, Value: "标题" });
        Check("撤销：文本被截断过 → 放弃（宁可不撤，不能丢字）",
            up(true, true, false, "很长很长", false).Action == QScope.Arch.Html.UndoPlan.Action.Skip);
        Check("撤销：文本截断但会话内改过 → 仍可用上一条记录还原",
            up(true, true, true, "原标题", false).Action == QScope.Arch.Html.UndoPlan.Action.SetBack);
        Check("撤销：内联过但原值为空 → 放弃（拿不到可靠旧值）",
            up(false, false, false, "", true).Action == QScope.Arch.Html.UndoPlan.Action.Skip);

        // ---- 元素分类（OPT-001 第 1 步）：网页侧标签/input type → 类别与段落 ----
        // 这里钉住的是"网页元素归到哪一类、该显示哪些段落"，
        // 具体面板怎么摆是后续步骤的事（本步不动 UI）。
        {
            string Sections(NodeFacts f) =>
                string.Join(",", Profile.SectionsFor(f).Select(x => x.ToString()));

            var h1 = new NodeFacts(IsWeb: true, Tag: "H1", HasText: true);
            Check("分类：<h1> → 文本类，含文本与字体特征，不含图片",
                Profile.Dominant(h1) == Cat.Text
                && Profile.TraitsOf(h1).HasFlag(Tr.Text) && Profile.TraitsOf(h1).HasFlag(Tr.Font)
                && !Profile.TraitsOf(h1).HasFlag(Tr.Image),
                Sections(h1));
            Check("分类：<h1> 段落含文字/字体/颜色/盒模型，且以「说明 + 全部属性」收尾",
                Sections(h1) == "Identity,Text,Font,Color,BoxModel,Note,Advanced", Sections(h1));

            var img = new NodeFacts(IsWeb: true, Tag: "IMG");
            Check("分类：<img> → 图片媒体，且**不出现**文字/字体段（旧面板会给它字号字体）",
                Profile.Dominant(img) == Cat.Media && !Profile.TraitsOf(img).HasFlag(Tr.Font)
                && !Sections(img).Contains("Font") && !Sections(img).Contains("Text"),
                Sections(img));

            var br = new NodeFacts(IsWeb: true, Tag: "BR");
            Check("分类：<br> 这种空元素不给文字/字体段",
                !Profile.TraitsOf(br).HasFlag(Tr.Text) && !Sections(br).Contains("Text"), Sections(br));

            var a = new NodeFacts(IsWeb: true, Tag: "A", HasText: true);
            Check("分类：<a> 是混合体——主导类别为链接，但仍带文本/字体特征",
                Profile.Dominant(a) == Cat.Link
                && Profile.TraitsOf(a).HasFlag(Tr.Text) && Profile.TraitsOf(a).HasFlag(Tr.Font),
                Sections(a));

            var inputText = new NodeFacts(IsWeb: true, Tag: "INPUT", InputType: "text");
            var inputCheck = new NodeFacts(IsWeb: true, Tag: "INPUT", InputType: "checkbox");
            var inputSubmit = new NodeFacts(IsWeb: true, Tag: "INPUT", InputType: "submit");
            Check("分类：input 按 type 分流（text→表单、checkbox→表单无字体、submit→按钮）",
                Profile.Dominant(inputText) == Cat.Form && Profile.Dominant(inputCheck) == Cat.Form
                && Profile.Dominant(inputSubmit) == Cat.Button,
                $"{Profile.Dominant(inputText)}/{Profile.Dominant(inputCheck)}/{Profile.Dominant(inputSubmit)}");
            Check("分类：text 型 input 有字体段，checkbox 型没有",
                Profile.TraitsOf(inputText).HasFlag(Tr.Font) && !Profile.TraitsOf(inputCheck).HasFlag(Tr.Font));

            var html = new NodeFacts(IsWeb: true, Tag: "HTML", IsTopLevel: true);
            Check("分类：html/body 归窗口根，且不给盒模型段（给了只会误导）",
                Profile.Dominant(html) == Cat.Root && !Sections(html).Contains("BoxModel"), Sections(html));

            var divKids = new NodeFacts(IsWeb: true, Tag: "DIV", ChildCount: 3);
            Check("分类：有子节点的 div 带容器特征",
                Profile.Dominant(divKids) == Cat.Container && Profile.TraitsOf(divKids).HasFlag(Tr.Container));

            var custom = new NodeFacts(IsWeb: true, Tag: "MY-WIDGET");
            Check("分类：未知标签兜底为容器（容器段最宽松，不会把属性藏掉）",
                Profile.Dominant(custom) == Cat.Container && Sections(custom).Contains("Advanced"),
                Sections(custom));

            var svg = new NodeFacts(IsWeb: true, Tag: "SVG");
            Check("分类：<svg> 归图片媒体且不给字体段",
                Profile.Dominant(svg) == Cat.Media && !Sections(svg).Contains("Font"), Sections(svg));

            Check("分类：任何元素都保留「全部属性（高级）」兜底段，且排在最后",
                Profile.SectionsFor(h1).Last() == Sec.Advanced && Profile.SectionsFor(img).Last() == Sec.Advanced
                && Profile.SectionsFor(html).Last() == Sec.Advanced);
            Check("分类：任何元素都有「标识」段",
                Profile.SectionsFor(h1).Contains(Sec.Identity) && Profile.SectionsFor(img).Contains(Sec.Identity));

            // 树上徽标：类别名由节点现算（不落快照，改分类规则时自动跟着变）
            Check("图标：WebNode.CategoryGlyph 反映主导类别（树扫读用）",
                new WN { Tag = "H1", Text = "标题" }.CategoryGlyph == "A"
                && new WN { Tag = "BUTTON" }.CategoryGlyph == "\u25B7"
                && new WN { Tag = "INPUT", InputType = "text" }.CategoryGlyph == "\u25AD",
                "");
            Check("徽标：WebNode.CategoryLabel 反映主导类别",
                new WN { Tag = "H1", Text = "标题" }.CategoryLabel == "文本"
                && new WN { Tag = "IMG" }.CategoryLabel == "图片媒体"
                && new WN { Tag = "DIV" }.CategoryLabel == "容器布局",
                $"{new WN { Tag = "H1" }.CategoryLabel}/{new WN { Tag = "IMG" }.CategoryLabel}/{new WN { Tag = "DIV" }.CategoryLabel}");

            // 树按类别过滤（与关键字/隐藏开关叠加）：只留命中类别，祖先留作路径。
            // 注意 Visible 必须显式给 true：WebNode.Visible 是 bool，默认 false，
            // 而过滤里 showHidden=false 会把"不可见"的节点一并掐掉——不标就全挂。
            // （2026-10-20：这三条断言就是因为夹具没标可见，一直红着没人发现。）
            var filterTree = new System.Collections.ObjectModel.ObservableCollection<WN>
            {
                new WN
                {
                    Tag = "DIV", Visible = true,
                    Kids = new System.Collections.ObjectModel.ObservableCollection<WN>
                    {
                        new WN { Tag = "H1", Text = "标题", Visible = true },
                        new WN { Tag = "IMG", Visible = true },
                        new WN { Tag = "DIV", Visible = true, Kids = new System.Collections.ObjectModel.ObservableCollection<WN> { new WN { Tag = "SPAN", Text = "子文本", Visible = true } } },
                    },
                },
            };
            var fChanged = new List<WN>();
            QScope.Arch.Html.WebTreeFilter.Apply(filterTree, "", false, fChanged, Cat.Media);
            var outer = filterTree[0];
            var imgNode = outer.Kids![1];
            var titleNode = outer.Kids![0];
            var inner = outer.Kids![2];
            Check("类别过滤：只看图片媒体时，命中项可见、同类之外的不可见",
                imgNode.UIVisible == Visibility.Visible
                && titleNode.UIVisible == Visibility.Collapsed
                && inner.Kids![0].UIVisible == Visibility.Collapsed,
                $"img={imgNode.UIVisible} h1={titleNode.UIVisible} span={inner.Kids![0].UIVisible}");
            // 祖先保留作路径：outer 下面有命中的 img，所以它要留着。
            // inner 是"只有文本子孙"的旁支，里面没有任何图片 → 整支该收起（原断言要求它可见，
            // 等于让"只留命中的分支"失效，改成正向钉住收起）。
            Check("类别过滤：命中项的祖先留作路径、无命中的旁支收起",
                outer.UIVisible == Visibility.Visible && inner.UIVisible == Visibility.Collapsed,
                $"outer={outer.UIVisible} inner={inner.UIVisible}");
            // 只"可见"不够：祖先不展开的话用户看到的是一个折叠的根，像是全被筛没了。
            // 关键字过滤一直会展开路径，类别过滤同样要（PyQt 侧 UiTreeFilter 是同一规则）。
            Check("类别过滤：命中项的祖先自动展开", outer.IsExpanded, $"expanded={outer.IsExpanded}");
            // changed 只报真正变过的节点：img / h1 / span / inner，outer 一直可见不该进
            Check("类别过滤：只把可见性真正变化的节点报给界面",
                fChanged.Contains(imgNode) == false && fChanged.Contains(titleNode)
                && fChanged.Contains(inner) && !fChanged.Contains(outer),
                $"changed={fChanged.Count}");
            QScope.Arch.Html.WebTreeFilter.Apply(filterTree, "", false, new List<WN>(), null);
            Check("类别过滤：选回「全部类别」即全部恢复",
                filterTree[0].UIVisible == Visibility.Visible
                && filterTree[0].Kids![0].UIVisible == Visibility.Visible
                && filterTree[0].Kids![2].Kids![0].UIVisible == Visibility.Visible);

            // 节点 → 分类信号（WebNodeFacts）：分类逻辑的输入最容易和探针字段对不上，
            // 所以这一层也要钉住。
            var h1Node = new WN { Tag = "H1", Text = "标题" };
            var inputNode = new WN { Tag = "INPUT", InputType = "submit" };
            var bodyNode = new WN { Tag = "BODY" };
            Check("facts：<h1> 有文字、非顶层",
                WNF.Of(h1Node).HasText && !WNF.Of(h1Node).IsTopLevel);
            Check("facts：input 的 type 进分类信号，且 submit 归按钮类",
                WNF.Of(inputNode).InputType == "submit"
                && Profile.Dominant(WNF.Of(inputNode)) == Cat.Button);
            Check("facts：body 是顶层（不给盒模型段）",
                WNF.Of(bodyNode).IsTopLevel && !Profile.SectionsFor(WNF.Of(bodyNode)).Contains(Sec.BoxModel));
            Check("facts：有子节点的 div 带容器特征",
                Profile.TraitsOf(WNF.Of(new WN { Tag = "DIV",
                    Kids = new System.Collections.ObjectModel.ObservableCollection<WN> { new WN { Tag = "SPAN" } } }))
                    .HasFlag(Tr.Container));
        }
        Check("字体选择：过滤候选触发的 SelectionChanged 不应用页面字体",
            !QScope.Sdk.FontCatalog.ShouldCommitSelection(true, "Segoe UI", "Arial"));
        Check("字体选择：用户明确选中新字体才提交",
            QScope.Sdk.FontCatalog.ShouldCommitSelection(false, "Segoe UI", "Arial"));
        Check("字体选择：失焦不重复提交刚应用的字体",
            !QScope.Sdk.FontCatalog.ShouldCommitSelection(false, "Segoe UI", "Segoe UI"));

        // ---- 元素截图：视口内从 surface 截可见交集；只对完全越界节点启用 beyond ----
        var inView = QScope.Arch.Html.ElementCapturePolicy.BuildPlan(
            new QScope.Arch.Html.ElementCapturePolicy.Rect(110, 220, 100, 80),
            scrollX: 100, scrollY: 200, viewW: 500, viewH: 400);
        Check("截图计划：视口内 clip 转成视口坐标、不抓越界",
            inView.FromSurface && !inView.CaptureBeyondViewport
            && inView.Clip == new QScope.Arch.Html.ElementCapturePolicy.Rect(10, 20, 100, 80),
            inView.ToString());

        var partial = QScope.Arch.Html.ElementCapturePolicy.BuildPlan(
            new QScope.Arch.Html.ElementCapturePolicy.Rect(90, 190, 100, 100),
            scrollX: 100, scrollY: 200, viewW: 500, viewH: 400);
        Check("截图计划：部分出视口只截可见交集",
            partial.FromSurface && !partial.CaptureBeyondViewport
            && partial.Clip == new QScope.Arch.Html.ElementCapturePolicy.Rect(0, 0, 90, 90),
            partial.ToString());

        var offscreen = QScope.Arch.Html.ElementCapturePolicy.BuildPlan(
            new QScope.Arch.Html.ElementCapturePolicy.Rect(800, 900, 50, 40),
            scrollX: 100, scrollY: 200, viewW: 500, viewH: 400);
        Check("截图计划：完全在视口外才启用 captureBeyondViewport",
            offscreen.CaptureBeyondViewport
            && offscreen.Clip == new QScope.Arch.Html.ElementCapturePolicy.Rect(800, 900, 50, 40),
            offscreen.ToString());

        var unknownViewport = QScope.Arch.Html.ElementCapturePolicy.BuildPlan(
            new QScope.Arch.Html.ElementCapturePolicy.Rect(20, 30, 50, 40),
            scrollX: 0, scrollY: 0, viewW: 0, viewH: 0);
        Check("截图计划：视口尚未知时保留越界兼容路径",
            unknownViewport.CaptureBeyondViewport,
            unknownViewport.ToString());
    }


    var wv = new Microsoft.Web.WebView2.Wpf.WebView2();
    ((System.Windows.Controls.Grid)window.Content).Children.Add(wv);

    // 独立临时数据目录 + 禁用 GPU：冒烟环境（远程/虚拟会话）中 GPU 进程易崩溃。
    // 目录名固定、每次运行前清空：早期每次用 Guid 新建且从不清理，跑一次就在 %TEMP%
    // 留一个 5.4MB 的 WebView2 数据目录（2026-11-08 清出 79 份 / 428MB）。
    // 冒烟本来就不能并行跑，固定目录不会引入新约束。
    var dataDir = Path.Combine(Path.GetTempPath(), "qscope_websmoke_data");
    try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); }
    catch { /* 上一个 WebView2 进程可能还占着句柄：留着复用即可 */ }
    var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox" };
    var env = await CoreWebView2Environment.CreateAsync(
        userDataFolder: dataDir, options: options);
    await wv.EnsureCoreWebView2Async(env);
    var cv = wv.CoreWebView2;

    string? crashInfo = null;
    cv.ProcessFailed += (_, e) =>
    {
        crashInfo = $"{e.ProcessFailedKind}";
        // 这里连非致命的 UtilityProcessExited 也打：冒烟环境本来就用 --disable-gpu，
        // 工具进程退出属噪声。写成"崩溃"会让人以为真崩了（产品侧文案是
        // 「内嵌浏览器进程异常」，只有 BrowserProcessExited 才显示"浏览器已崩溃"）。
        Console.WriteLine($"[websmoke] 进程故障事件（非致命也打印）：{crashInfo}");
    };

    cv.SetVirtualHostNameToFolderMapping("qscope.app", root, CoreWebView2HostResourceAccessKind.Allow);
    await cv.AddScriptToExecuteOnDocumentCreatedAsync(probeJs);

    var navDone = new TaskCompletionSource<bool>();
    CoreWebView2NavigationCompletedEventArgs? navResult = null;
    cv.NavigationCompleted += (_, e) => { navResult = e; navDone.TrySetResult(e.IsSuccess); };
    cv.Navigate("https://qscope.app/index.html");
    var navOk = await Task.WhenAny(navDone.Task, Task.Delay(30000)) == navDone.Task && navDone.Task.Result;
    Check("页面加载（虚拟域名映射）", navOk,
        navOk ? "" : navResult != null ? $"WebError={navResult.WebErrorStatus}" : "30 秒未完成导航");
    if (!navOk) return 1;
    await Task.Delay(300); // 等 document-created 脚本执行

    // 1) 枚举
    var enumJson = await cv.ExecuteScriptAsync("window.__qscope ? __qscope.enum() : null");
    bool hasTree = false;
    JsonElement tree = default;
    string title = "";
    int count = 0;
    try
    {
        using var snapDoc = JsonDocument.Parse(enumJson == "null" ? "{}" : enumJson);
        var rootEl = snapDoc.RootElement;
        if (rootEl.ValueKind == JsonValueKind.Object && rootEl.TryGetProperty("tree", out var treeEl))
        {
            hasTree = treeEl.ValueKind == JsonValueKind.Object;
            // 必须 Clone：JsonElement 只是 JsonDocument 的视图，using 结束后文档被释放，
            // 后面再遍历 tree 会 ObjectDisposedException（实测踩过）。
            tree = treeEl.Clone();
        }
        title = rootEl.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        count = rootEl.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
    }
    catch (JsonException ex)
    {
        Console.WriteLine($"  枚举结果解析失败：{ex.Message}");
    }
    Check("DOM 枚举（probe.js enum）", hasTree);
    if (!hasTree)
    {
        Console.WriteLine($"  诊断: hasCore={wv.CoreWebView2 != null}");
        if (wv.CoreWebView2 != null)
        {
            try
            {
                var diag = await cv.ExecuteScriptAsync(
                    "JSON.stringify({hasProbe: !!window.__qscope, hasBody: !!document.body, " +
                    "readyState: document.readyState, err: window.__qscopeErr || ''})");
                Console.WriteLine("  页面诊断: " + diag);
            }
            catch (Exception ex)
            {
                Console.WriteLine("  页面诊断失败：" + ex.Message);
            }
        }
        return 1;
    }

    Check("页面标题读取", title.Contains("QScope", StringComparison.OrdinalIgnoreCase), $"title={title}");
    Check("元素数量合理", count is > 5 and < 5000, $"count={count}");

    // ---- 状态位：disabled / readonly / checked / value / selected / src / 破图 / 嵌套文字 ----
    //
    // 这批字段在 computed style 里看不到，也不在属性白名单里，但排查
    // 「按钮为什么点不动 / 这张图是不是破的 / 输入框里现在是什么」全靠它们。
    // PyQt 侧一直有 enabled / value / checked，网页侧以前一条都没有 —— 两边不对称，
    // 同一个问题在两种工程上能查到的信息完全不同。
    {
        var byId = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void WalkNode(JsonElement el)
        {
            if (el.ValueKind != JsonValueKind.Object) return;
            if (el.TryGetProperty("id", out var idEl))
            {
                string idAttr = idEl.GetString() ?? "";
                if (!string.IsNullOrEmpty(idAttr)) byId[idAttr] = el;
            }
            if (el.TryGetProperty("k", out var kids) && kids.ValueKind == JsonValueKind.Array)
                foreach (var kid in kids.EnumerateArray()) WalkNode(kid);
        }
        WalkNode(tree);

        static bool StateBool(JsonElement node, string key, bool? expect)
        {
            if (!node.TryGetProperty("st", out var st) || st.ValueKind != JsonValueKind.Object) return false;
            if (!st.TryGetProperty(key, out var v)) return expect == null;
            if (v.ValueKind == JsonValueKind.True) return expect == true;
            if (v.ValueKind == JsonValueKind.False) return expect == false;
            return false;
        }
        static string StateStr(JsonElement node, string key)
        {
            if (!node.TryGetProperty("st", out var st) || st.ValueKind != JsonValueKind.Object) return "";
            return st.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
        }

        Check("状态位：demo 页带 id 的元素都进了树（后续断言的取样范围）",
            byId.ContainsKey("remember") && byId.ContainsKey("name-field")
            && byId.ContainsKey("city") && byId.ContainsKey("disabled-btn"),
            $"命中 {byId.Count} 个带 id 的元素");

        if (byId.TryGetValue("remember", out var chk))
            Check("状态位：checkbox 上报勾选=true（不是凭空造出来的）",
                StateBool(chk, "chk", true), $"chk={StateStr(chk, "chk")}");
        else Check("状态位：checkbox 上报勾选=true（不是凭空造出来的）", false, "节点缺失");

        if (byId.TryGetValue("name-field", out var nameField))
            Check("状态位：输入框上报当前值", StateStr(nameField, "val") == "张三",
                $"val={StateStr(nameField, "val")}");
        else Check("状态位：输入框上报当前值", false, "节点缺失");

        if (byId.TryGetValue("pwd-field", out var pwd))
            Check("状态位：密码框不回传明文（只给掩码）",
                StateStr(pwd, "val") == "••••", $"val={StateStr(pwd, "val")}");
        else Check("状态位：密码框不回传明文（只给掩码）", false, "节点缺失");

        if (byId.TryGetValue("readonly-field", out var ro))
            Check("状态位：只读输入框上报 readonly", StateBool(ro, "ro", true), "ro 未上报");
        else Check("状态位：只读输入框上报 readonly", false, "节点缺失");

        if (byId.TryGetValue("city", out var sel))
            Check("状态位：select 上报当前选中项文本", StateStr(sel, "sel") == "上海",
                $"sel={StateStr(sel, "sel")}");
        else Check("状态位：select 上报当前选中项文本", false, "节点缺失");

        if (byId.TryGetValue("disabled-btn", out var dis))
            Check("状态位：禁用按钮上报 disabled（这是它点不动的原因）",
                StateBool(dis, "dis", true), "dis 未上报");
        else Check("状态位：禁用按钮上报 disabled（这是它点不动的原因）", false, "节点缺失");

        if (byId.TryGetValue("broken-img", out var broken))
        {
            Check("状态位：图片上报资源地址",
                StateStr(broken, "src").Contains("missing-screenshot.png", StringComparison.Ordinal),
                $"src={StateStr(broken, "src")}");
            Check("状态位：加载失败的图片被认成破图",
                StateBool(broken, "broken", true), "broken 未上报");
        }
        else
        {
            Check("状态位：图片上报资源地址", false, "节点缺失");
            Check("状态位：加载失败的图片被认成破图", false, "节点缺失");
        }

        if (byId.TryGetValue("icon-btn", out var iconBtn))
        {
            // <button><span>图标按钮</span></button>：直接文本节点为空，
            // 必须回退到子元素文字，否则树上就是一个没名字的 BUTTON
            string ownText = iconBtn.TryGetProperty("x", out var xEl) ? xEl.GetString() ?? "" : "";
            string fallback = iconBtn.TryGetProperty("tx", out var txEl) ? txEl.GetString() ?? "" : "";
            Check("嵌套文字：button 无直接文本时回退取子元素文字",
                ownText.Length == 0 && fallback == "图标按钮", $"x=<{ownText}> tx=<{fallback}>");
        }
        else Check("嵌套文字：button 无直接文本时回退取子元素文字", false, "节点缺失");
    }

    // 2) 找 h1（demo: body > header > h1）
    string h1Path = "body > header > h1";
    var found = await cv.ExecuteScriptAsync($"!!document.querySelector({JsonEncode(h1Path)})");
    Check("CSS 路径寻径（h1）", found.Contains("true"));

    // 3) 实时改：颜色 + 文本
    var setColor = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'color', '#00FF00')");
    Check("SET color 返回 ok", setColor.Contains("\"ok\":true") || setColor.Contains("\"ok\" : true"), setColor);

    var colorNow = await cv.ExecuteScriptAsync(
        $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).color");
    Check("颜色已生效（computed = rgb(0,255,0)）", colorNow.Contains("0, 255, 0"), colorNow);

    var setText = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'text', '改过的标题')");
    var textNow = await cv.ExecuteScriptAsync(
        $"document.querySelector({JsonEncode(h1Path)}).textContent");
    Check("SET text 已生效", setText.Contains("true") && textNow.Contains("改过的标题"), textNow);

    var invalidCss = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'width', 'not-a-css-width')");
    Check("非法 CSS 值被拒绝", invalidCss.Contains("\"ok\":false") && invalidCss.Contains("invalid CSS value"), invalidCss);

    // 文字对齐：面板新控件走的正是这条链路（SETTABLE 早有 text-align，缺的只是 UI）
    var setAlign = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'text-align', 'center')");
    var alignNow = await cv.ExecuteScriptAsync(
        $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).textAlign");
    Check("SET text-align 生效（computed = center）",
        setAlign.Contains("true") && alignNow.Contains("center"), $"{setAlign} / {alignNow}");

    // 面板回显靠树快照里的 ta 字段：探针必须上报，否则下拉永远停在「左」
    var enumForAlign = await cv.ExecuteScriptAsync("__qscope.enum()");
    Check("树快照带上 text-align（面板回显用）",
        enumForAlign.Contains("\"ta\":\"center\"") || enumForAlign.Contains("\"ta\" : \"center\""),
        enumForAlign.Length > 400 ? enumForAlign[..400] : enumForAlign);

    var setAlignBack = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'text-align', 'left')");
    Check("SET text-align 可改回（左）",
        setAlignBack.Contains("true")
        && (await cv.ExecuteScriptAsync(
            $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).textAlign")).Contains("left"));

    // 撤销的地基：探针必须上报元素自身的内联声明（判"原本内联过吗"），
    // 并能移除某条内联属性（判"原本没内联"时回到样式表值）
    var setForUndo = await cv.ExecuteScriptAsync(
        $"__qscope.set({JsonEncode(h1Path)}, 'font-size', '40px')");
    var enumForInline = await cv.ExecuteScriptAsync("__qscope.enum()");
    Check("树快照带上元素内联声明（撤销判据）",
        setForUndo.Contains("true") && enumForInline.Contains("\"il\":") && enumForInline.Contains("font-size"),
        enumForInline.Length > 300 ? enumForInline[..300] : enumForInline);

    var unsetOk = await cv.ExecuteScriptAsync(
        $"__qscope.unset({JsonEncode(h1Path)}, 'font-size')");
    var afterUnset = await cv.ExecuteScriptAsync(
        $"(function(){{var el=document.querySelector({JsonEncode(h1Path)});" +
        "return {inline:el.style.fontSize||'', computed:getComputedStyle(el).fontSize};})()");
    Check("unset 移除内联属性后回到样式表值（撤销的「回到默认」分支）",
        unsetOk.Contains("true") && afterUnset.Contains("\"inline\":\"\"") && !afterUnset.Contains("40px"),
        $"{unsetOk} / {afterUnset}");

    var unsetGuard = await cv.ExecuteScriptAsync(
        $"__qscope.unset({JsonEncode(h1Path)}, 'onclick')");
    Check("unset 只对可写属性开放（挡住乱删属性的后门）",
        unsetGuard.Contains("\"ok\":false") && unsetGuard.Contains("property not settable"), unsetGuard);

    var nestedText = await cv.ExecuteScriptAsync(
        "(function(){var p=document.createElement('div');p.innerHTML='<span>child</span>';document.body.appendChild(p);" +
        "var r=__qscope.set(__qscope.path(p),'text','removed');var child=p.querySelector('span').textContent;p.remove();" +
        "return {ok:r.ok,child:child};})()");
    Check("无直接文本时拒绝修改且保留子元素", nestedText.Contains("\"ok\":false") && nestedText.Contains("\"child\":\"child\""), nestedText);

    var pickGuard = await cv.ExecuteScriptAsync(
        "(function(){var b=document.createElement('button');b.style.cssText='position:fixed;left:20px;top:20px;width:60px;height:30px';" +
        "document.body.appendChild(b);var hits=0;window.addEventListener('click',function(){hits++},true);" +
        "b.addEventListener('pointerdown',function(){hits++});b.addEventListener('mousedown',function(){hits++});b.addEventListener('click',function(){hits++});" +
        "__qscope.pick(true);var r=b.getBoundingClientRect();var opts={bubbles:true,cancelable:true,clientX:r.x+2,clientY:r.y+2};" +
        "var p=new PointerEvent('pointerdown',opts),m=new MouseEvent('mousedown',opts),c=new MouseEvent('click',Object.assign({detail:1},opts));" +
        "b.dispatchEvent(p);b.dispatchEvent(m);b.dispatchEvent(c);__qscope.pick(false);b.remove();" +
        "return {hits:hits,prevented:p.defaultPrevented&&m.defaultPrevented&&c.defaultPrevented};})()");
    Check("拾取捕获阶段阻止页面 pointer/mouse/click 业务处理", pickGuard.Contains("\"hits\":0") && pickGuard.Contains("\"prevented\":true"), pickGuard);

    // 4) 定位 + 拾取开关
    var loc = await cv.ExecuteScriptAsync($"__qscope.locate({JsonEncode(h1Path)}).ok");
    Check("定位（scrollIntoView + 描边）", loc.Contains("true"));

    // 4b) 元素预览的坐标链路（此前从未被覆盖，导致预览整条静默失效）
    Console.WriteLine("---- 元素预览坐标链路 ----");
    {
        var rectScript = QScope.Arch.Html.WebBridge.BuildElementRectScript(h1Path);
        Check("坐标脚本返回对象而非 JSON.stringify 字符串",
            !rectScript.Contains("JSON.stringify"), rectScript);

        // 纯逻辑：两种返回形态都要能解析，坏输入一律判为不可用
        var objRect = QScope.Arch.Html.WebBridge.TryParseElementRect("{\"x\":1.5,\"y\":2,\"w\":36,\"h\":36}");
        Check("能解析「对象」形态的坐标",
            objRect is { } ro && Math.Abs(ro.x - 1.5) < 0.001 && Math.Abs(ro.w - 36) < 0.001,
            objRect?.ToString() ?? "null");

        // 模拟旧实现（页面返回 JSON.stringify）经 ExecuteScriptAsync 后的产物：被转义的 JSON 文本
        string escapedRect = JsonEncode("{\"x\":3,\"y\":4,\"w\":10,\"h\":20}");
        var strRect = QScope.Arch.Html.WebBridge.TryParseElementRect(escapedRect);
        Check("兼容「JSON 字符串」形态的坐标（向后兼容）",
            strRect is { } rs && Math.Abs(rs.x - 3) < 0.001 && Math.Abs(rs.h - 20) < 0.001,
            strRect?.ToString() ?? "null");

        Check("null / 非对象 / 非法内容一律判为不可用",
            QScope.Arch.Html.WebBridge.TryParseElementRect("null") == null &&
            QScope.Arch.Html.WebBridge.TryParseElementRect("42") == null &&
            QScope.Arch.Html.WebBridge.TryParseElementRect("") == null &&
            QScope.Arch.Html.WebBridge.TryParseElementRect("not json") == null);

        // 真实浏览器：脚本 + 扩展坐标必须拿到元素 rect 与视口状态
        var realRectJson = await cv.ExecuteScriptAsync(rectScript);
        var realRect = QScope.Arch.Html.WebBridge.TryParseElementRectEx(realRectJson);
        Check("真实浏览器下元素坐标/视口可解析（预览出图前提）",
            realRect is { } rr && rr.W > 2 && rr.H > 2 && rr.ViewW > 0 && rr.ViewH > 0,
            realRectJson);

        // 元素不存在时脚本返回 null，解析必须判为不可用
        var missingJson = await cv.ExecuteScriptAsync(
            QScope.Arch.Html.WebBridge.BuildElementRectScript("body > div:nth-of-type(999)"));
        Check("元素不存在时判为不可用",
            QScope.Arch.Html.WebBridge.TryParseElementRectEx(missingJson) == null, missingJson);

        // 端到端：调用与生产完全相同的截图参数生成器并真的截 PNG。
        // 截图前后 DOM 数量/视口/滚动位置必须不变（截图只能读页面，不能改变整页预览状态）。
        if (realRect is { } rr2)
        {
            var beforeJson = await cv.ExecuteScriptAsync(
                "({w:innerWidth,h:innerHeight,sx:scrollX,sy:scrollY,n:document.querySelectorAll('*').length})");
            string shot = await cv.CallDevToolsProtocolMethodAsync(
                "Page.captureScreenshot", QScope.Arch.Html.WebBridge.BuildElementScreenshotParams(rr2));
            string b64 = "";
            try { using var sd = JsonDocument.Parse(shot); b64 = sd.RootElement.GetProperty("data").GetString() ?? ""; }
            catch { }
            Check("元素截图能真正拿到 PNG 数据（预览可用）", b64.Length > 100, $"b64len={b64.Length}");
            var afterJson = await cv.ExecuteScriptAsync(
                "({w:innerWidth,h:innerHeight,sx:scrollX,sy:scrollY,n:document.querySelectorAll('*').length})");
            bool unchanged = false;
            try
            {
                using var beforeDoc = JsonDocument.Parse(beforeJson);
                using var afterDoc = JsonDocument.Parse(afterJson);
                var b = beforeDoc.RootElement; var a = afterDoc.RootElement;
                unchanged = b.GetProperty("w").GetInt32() == a.GetProperty("w").GetInt32()
                    && b.GetProperty("h").GetInt32() == a.GetProperty("h").GetInt32()
                    && b.GetProperty("sx").GetDouble() == a.GetProperty("sx").GetDouble()
                    && b.GetProperty("sy").GetDouble() == a.GetProperty("sy").GetDouble()
                    && b.GetProperty("n").GetInt32() == a.GetProperty("n").GetInt32();
            }
            catch { }
            Check("元素截图不改动整页 DOM / 视口 / 滚动状态", unchanged,
                $"before={beforeJson} after={afterJson}");
        }
    }
    await cv.ExecuteScriptAsync("__qscope.pick(true)");
    // locate 会触发 showOverlay（惰性挂载）；overlay 属于我们自己的标记元素，枚举应排除
    var pickOn = await cv.ExecuteScriptAsync(
        "document.querySelector('[data-qscope]') ? 'overlay-exists' : 'none'");
    Check("拾取/定位 overlay 已挂载", pickOn.Contains("overlay-exists"), pickOn);
    await cv.ExecuteScriptAsync("__qscope.pick(false)");

    // 5) 源码回写链路（纯逻辑：HtmlLocator + WebPatcher，对 demo 副本操作）
    Console.WriteLine("---- 源码回写 ----");
    string sampleHtml = "<html>\n<body>\n<div id=\"x\">hi</div>\n</body>\n</html>";
    int? sampleLine = QScope.Arch.Html.HtmlLocator.FindLine(sampleHtml, "body > div:nth-of-type(1)");
    Check("源码定位：HTML 行号可计算", sampleLine == 3, "line=" + (sampleLine?.ToString() ?? "null"));
    var demoCopy = Path.Combine(Path.GetTempPath(), "qscope_ws_patch_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(demoCopy);
    foreach (var f in Directory.GetFiles(root))
        File.Copy(f, Path.Combine(demoCopy, Path.GetFileName(f)));
    string indexFile = Path.Combine(demoCopy, "index.html");

    var changes = new List<QScope.Arch.Html.WebPatcher.Change>
    {
        new() { PagePath = "index.html", ElementPath = "body > header > h1",
                Prop = "text", Value = "新标题<&>", IdAttr = "main-title" },
        // h1 唯一命中 .hero h1 规则 → color 写进 style.css（不污染 HTML）
        new() { PagePath = "index.html", ElementPath = "body > header > h1",
                Prop = "color", Value = "#00AA33", IdAttr = "main-title" },
        // .card h2 同时命中 3 个卡片标题 → 非唯一 → 安全回退为 HTML 内联 style
        new() { PagePath = "index.html",
                ElementPath = "body > main > section:nth-of-type(1) > article:nth-of-type(2) > h2",
                Prop = "color", Value = "#123456" },
        // .note 唯一命中 → padding-top 追加进 style.css 的 .note 规则
        new() { PagePath = "index.html", ElementPath = "body > main > section:nth-of-type(3)",
                Prop = "padding-top", Value = "8px", ClassAttr = "note" },
        // tag 快照与源码不符（声称是 span 实为 section）→ 必须被结构漂移校验拦截
        new() { PagePath = "index.html", ElementPath = "body > main > section:nth-of-type(3)",
                Prop = "color", Value = "#000000", ClassAttr = "note", TagAttr = "span" },
        new() { PagePath = "index.html", ElementPath = "body > main > section:nth-of-type(9)",
                Prop = "color", Value = "red" }, // 不存在 → 应进 skipped
    };
    var patch = QScope.Arch.Html.WebPatcher.Build(demoCopy, changes);
    Check("补丁生成（4 处改动 + 未命中提示 + 2 个文件）",
        patch.TotalEdits == 4 && patch.Skipped.Count >= 2 && patch.Files.Count == 2,
        $"edits={patch.TotalEdits} skipped={patch.Skipped.Count} files={patch.Files.Count}");
    Check("tag 漂移被拦截（span ≠ section）",
        patch.Skipped.Any(s => s.Contains("标签") && s.Contains("span")),
        string.Join(" | ", patch.Skipped));
    foreach (var s in patch.Skipped) Console.WriteLine("    skipped: " + s);

    var (applyOk, applyMsg) = QScope.Arch.Html.WebPatcher.Apply(patch);
    Check("落盘成功", applyOk, applyMsg);
    string after = File.ReadAllText(indexFile, System.Text.Encoding.UTF8);
    Check("文本回写 + HTML 转义", after.Contains("新标题&lt;&amp;&gt;"),
        "未找到转义后的新标题");
    Check("多命中回退为内联 style（卡片二 h2）", after.Contains("style=\"color: #123456;\""));
    Check("CSS 路由属性不进 HTML（padding-top）", !after.Contains("padding-top"));

    string cssFile = Path.Combine(demoCopy, "style.css");
    string cssAfter = File.ReadAllText(cssFile, System.Text.Encoding.UTF8);
    Check("CSS 追加（h1 color 写入 .hero h1）",
        cssAfter.Contains("color: #00AA33"), cssAfter.Contains("#00AA33") ? "" : "未找到追加的 color");
    Check("CSS 追加（padding-top 写入 .note）", cssAfter.Contains("padding-top: 8px"));
    Check("CSS 原声明未破坏（.note background 保留）", cssAfter.Contains("background: #fff4f7"));

    var (apply2, _) = QScope.Arch.Html.WebPatcher.Apply(patch);
    Check("写前校验（同一补丁二次应用被拒绝）", !apply2);

    var reparse = QScope.Arch.Html.HtmlLocator.FindByPath(
        QScope.Arch.Html.HtmlLocator.Parse(after), "body > header > h1");
    Check("修改后 HTML 仍可解析定位", reparse != null);

    // 5a) 安全回写回归（身份漂移、CSS 引用范围、属性引号、无直接文本、编码、事务回滚）
    // ---- 属性回写（placeholder / alt / href：写进标签，不是 style）----
    // 探针 setattr + 快照 at + WebPatcher 的属性分支，一条链都要过。
    Console.WriteLine("---- 属性回写（placeholder/alt/href）----");
    string attrRoot = Path.Combine(Path.GetTempPath(), "qscope_ws_attr_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(attrRoot);
    try
    {
        string attrHtml = "<html><body>" +
            "<input type=\"text\" id=\"nameBox\" placeholder=\"旧占位符\">" +
            "<img id=\"pic\" src=\"a.png\" alt=\"旧替代文本\">" +
            "<a id=\"lnk\" href=\"#old\">链接</a>" +
            "</body></html>";
        File.WriteAllText(Path.Combine(attrRoot, "attrs.html"), attrHtml, System.Text.Encoding.UTF8);

        // 真实浏览器：setattr 生效 + 快照上报 at + 白名单守卫
        cv.SetVirtualHostNameToFolderMapping("attrs.app", attrRoot, CoreWebView2HostResourceAccessKind.Allow);
        var navAttr = new TaskCompletionSource<bool>();
        void NavAttrHandler(object? s, CoreWebView2NavigationCompletedEventArgs e) => navAttr.TrySetResult(e.IsSuccess);
        cv.NavigationCompleted += NavAttrHandler;
        cv.Navigate("https://attrs.app/attrs.html");
        bool attrNav = await Task.WhenAny(navAttr.Task, Task.Delay(20000)) == navAttr.Task && navAttr.Task.Result;
        cv.NavigationCompleted -= NavAttrHandler;
        Check("属性测试页加载", attrNav);

        if (attrNav)
        {
            string boxPath = "input#nameBox";
            var setPh = await cv.ExecuteScriptAsync(
                $"__qscope.setattr({JsonEncode(boxPath)}, 'placeholder', '请输入姓名')");
            var phNow = await cv.ExecuteScriptAsync(
                $"document.querySelector({JsonEncode(boxPath)}).getAttribute('placeholder')");
            Check("setattr 生效（placeholder 落进标签）",
                setPh.Contains("true") && phNow.Contains("请输入姓名"), $"{setPh} / {phNow}");

            var enumAttr = await cv.ExecuteScriptAsync("__qscope.enum()");
            Check("树快照带上属性 at（面板回显用）",
                enumAttr.Contains("\"at\":{") && enumAttr.Contains("placeholder"), enumAttr.Length > 200 ? enumAttr[..200] : enumAttr);

            var guard = await cv.ExecuteScriptAsync(
                $"__qscope.setattr({JsonEncode(boxPath)}, 'onclick', 'alert(1)')");
            Check("setattr 白名单守卫（拒绝非白名单属性）",
                guard.Contains("\"ok\":false") && guard.Contains("attribute not settable"), guard);

            // alt 与 href 同样可用
            var setAlt = await cv.ExecuteScriptAsync(
                $"__qscope.setattr('img#pic', 'alt', '新替代文本')");
            Check("setattr 生效（alt）", setAlt.Contains("true")
                && (await cv.ExecuteScriptAsync("document.querySelector('img#pic').getAttribute('alt')")).Contains("新替代文本"));
            var setHref = await cv.ExecuteScriptAsync(
                $"__qscope.setattr('a#lnk', 'href', 'https://example.com')");
            Check("setattr 生效（href）", setHref.Contains("true")
                && (await cv.ExecuteScriptAsync("document.querySelector('a#lnk').getAttribute('href')")).Contains("example.com"));

            // ---- OPT-028：外观/层叠四项（opacity / z-index / cursor / 边框）----
            // 这四项以前只在 computed 里看得到、面板改不了，而"半透明遮罩 / 被压住的
            // 弹层 / 点不动的按钮"恰恰只能靠它们判断。这里走真实浏览器验证：
            // 写入生效（computed 跟着变）+ 白名单没有被放宽。
            async Task<string> SetAndRead(string prop, string value, string cssProp)
            {
                var r = await cv.ExecuteScriptAsync(
                    $"__qscope.set({JsonEncode(boxPath)}, {JsonEncode(prop)}, {JsonEncode(value)})");
                var got = await cv.ExecuteScriptAsync(
                    $"getComputedStyle(document.querySelector({JsonEncode(boxPath)}))" +
                    $".getPropertyValue({JsonEncode(cssProp)})");
                return r + " | " + got;
            }
            var setOp = await SetAndRead("opacity", "0.5", "opacity");
            Check("实时改：opacity 生效", setOp.Contains("\"ok\":true") && setOp.Contains("0.5"), setOp);
            var setZ = await SetAndRead("z-index", "7", "z-index");
            Check("实时改：z-index 生效", setZ.Contains("\"ok\":true") && setZ.Contains("7"), setZ);
            var setCur = await SetAndRead("cursor", "pointer", "cursor");
            Check("实时改：cursor 生效", setCur.Contains("\"ok\":true") && setCur.Contains("pointer"), setCur);
            var setBw = await SetAndRead("border-width", "3px", "border-top-width");
            Check("实时改：border-width 生效", setBw.Contains("\"ok\":true") && setBw.Contains("3px"), setBw);
            var setBs = await SetAndRead("border-style", "dashed", "border-top-style");
            Check("实时改：border-style 生效", setBs.Contains("\"ok\":true") && setBs.Contains("dashed"), setBs);
            var setBc = await SetAndRead("border-color", "#ff0000", "border-top-color");
            Check("实时改：border-color 生效", setBc.Contains("\"ok\":true") && setBc.Contains("255, 0, 0"), setBc);
            // 新属性进白名单不等于"什么都能写"：display 仍必须被拒，
            // 否则这个通道就等于给页面开了一个任意样式后门。
            var denyDisplay = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(boxPath)}, 'display', 'none')");
            Check("样式白名单未放宽（display 仍被拒）",
                denyDisplay.Contains("\"ok\":false") && denyDisplay.Contains("not settable"), denyDisplay);

            // 背景图：渐变是最常用的一档；非法值必须被挡下（CSSOM 拒绝后 getPropertyValue 为空）
            var setBg = await SetAndRead("background-image",
                "linear-gradient(90deg, #ff0000, #0000ff)", "background-image");
            Check("实时改：background-image（渐变）生效",
                setBg.Contains("\"ok\":true") && setBg.Contains("linear-gradient"), setBg);
            var badBg = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(boxPath)}, 'background-image', 'not-a-css-value')");
            Check("实时改：background-image 非法值被拒",
                badBg.Contains("\"ok\":false") && badBg.Contains("invalid CSS value"), badBg);

            // ---- OPT-030：悬浮态（:hover）----
            // 内联 style 表达不了伪类，所以走注入的 <style id="qscope-hover">。
            // 验证三件事：规则真的进去了、树快照带回 hv 供面板回显、unset 能清掉。
            // hover 记账的键是 cssPath 的输出（宿主回传的也是它），测试必须用同一个键，
            // 不能拿"碰巧也能 resolve"的手写选择器
            var realPath = await cv.ExecuteScriptAsync(
                $"__qscope.path(document.querySelector({JsonEncode(boxPath)}))");
            var realPathStr = System.Text.Json.JsonSerializer.Deserialize<string>(realPath) ?? boxPath;
            var setHov = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(realPathStr)}, 'hover:background-color', '#ff0000')");
            var hoverCss = await cv.ExecuteScriptAsync(
                "document.getElementById('qscope-hover').textContent");
            Check("悬浮态：set(hover:…) 写进注入的样式表",
                setHov.Contains("\"ok\":true")
                && hoverCss.Contains(realPathStr + ":hover")
                && hoverCss.Contains("background-color:#ff0000"),
                $"{setHov} / {hoverCss}");
            var enumHov = await cv.ExecuteScriptAsync("__qscope.enum()");
            // 必须走**宿主的反序列化路径**，不能只查 JSON 文本里有没有 "hv"。
            // 曾经 hv 被写进 s（计算样式快照）里：文本断言照样通过，
            // 但 WebNode.Hover 是顶层 [JsonPropertyName("hv")]，接不到值，
            // 面板上「悬浮文字 / 悬浮背景」永远是空的——而效果和回写都正常，
            // 所以只有这条断言能发现它。
            bool hoverBound = false;
            string hoverDetail = "enum 里没找到该节点";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(enumHov);
                if (doc.RootElement.TryGetProperty("tree", out var treeEl))
                {
                    var rootNode = System.Text.Json.JsonSerializer.Deserialize<WN>(treeEl.GetRawText());
                    var stack = new Stack<WN>();
                    if (rootNode != null) stack.Push(rootNode);
                    while (stack.Count > 0)
                    {
                        var cur = stack.Pop();
                        if (cur.Path == realPathStr)
                        {
                            hoverBound = cur.Hover != null
                                && cur.Hover.TryGetValue("background-color", out var hv) && hv == "#ff0000";
                            hoverDetail = cur.Hover == null
                                ? "Hover=null（hv 没有落在节点顶层）"
                                : string.Join(",", cur.Hover.Select(kv => kv.Key + "=" + kv.Value));
                            break;
                        }
                        foreach (var kid in cur.Children) stack.Push(kid);
                    }
                }
            }
            catch (Exception ex) { hoverDetail = "解析失败：" + ex.Message; }
            Check("悬浮态：hv 反序列化进 WebNode.Hover（面板回显真实路径）", hoverBound, hoverDetail);
            var unsetHov = await cv.ExecuteScriptAsync(
                $"__qscope.unset({JsonEncode(realPathStr)}, 'hover:background-color')");
            var hoverCss2 = await cv.ExecuteScriptAsync(
                "document.getElementById('qscope-hover').textContent");
            Check("悬浮态：unset 清掉悬浮声明（撤销通道）",
                unsetHov.Contains("\"ok\":true") && !hoverCss2.Contains("background-color"),
                $"{unsetHov} / {hoverCss2}");
            var setHovBad = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(boxPath)}, 'hover:display', 'none')");
            Check("悬浮态：非白名单属性同样被拒",
                setHovBad.Contains("\"ok\":false"), setHovBad);
        }

        // 纯逻辑：属性改动回写进标签（替换已有 + 新增不存在的）
        // 路径格式与探针 cssPath 一致（body > tag，无 #id）
        var attrPatch = QScope.Arch.Html.WebPatcher.Build(attrRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "attrs.html", ElementPath = "body > input", IdAttr = "nameBox",
                Prop = "placeholder", Value = "请输入姓名", IsAttribute = true,
            },
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "attrs.html", ElementPath = "body > a", IdAttr = "lnk",
                Prop = "title", Value = "标题属性", IsAttribute = true,
            },
            // 属性与样式要分流：同一次 Build 里混着也不互相干扰
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "attrs.html", ElementPath = "body > img", IdAttr = "pic",
                Prop = "border-radius", Value = "6px",
            },
            // 新增的属性（OPT-028）走同一条样式通道，必须能写进 style
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "attrs.html", ElementPath = "body > img", IdAttr = "pic",
                Prop = "opacity", Value = "0.5",
            },
        });
        // 两条样式改动（border-radius + opacity）落在**同一个元素的同一个 style 属性**上，
        // 合并成一条编辑——这是对的：分开改同一段区间必然互相覆盖。
        Check("属性补丁生成（2 处属性 + 1 处合并后的样式，共 3 处编辑）",
            attrPatch.TotalEdits == 3, $"edits={attrPatch.TotalEdits}");
        var (attrApplyOk, attrApplyMsg) = QScope.Arch.Html.WebPatcher.Apply(attrPatch);
        string attrAfter = File.ReadAllText(Path.Combine(attrRoot, "attrs.html"), System.Text.Encoding.UTF8);
        Check("属性落盘：替换已有 placeholder",
            attrApplyOk && attrAfter.Contains("placeholder=\"请输入姓名\""), attrApplyMsg);
        Check("属性落盘：新增不存在的 title 属性",
            attrAfter.Contains("title=\"标题属性\""), attrAfter);
        Check("属性落盘：同一次提交里的样式改动仍写进 style",
            attrAfter.Contains("border-radius: 6px"), attrAfter);
        Check("属性落盘：新增的属性（opacity）也写进 style",
            attrAfter.Contains("opacity: 0.5"), attrAfter);

        // ---- OPT-030：悬浮态回写 ----
        // #id:hover 规则：首次追加到基础规则后面；再改一次必须合并进同一条规则，
        // 不能越叠越多。没有 id 的元素必须明确跳过（tag.class 会波及同类元素）。
        string hoverDir = Path.Combine(Path.GetTempPath(), "qscope_hover_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hoverDir);
        try
        {
            File.WriteAllText(Path.Combine(hoverDir, "p.html"),
                "<html><head><link rel=\"stylesheet\" href=\"s.css\"></head><body>"
                + "<div id=\"only\">x</div><div class=\"card\">c</div></body></html>");
            File.WriteAllText(Path.Combine(hoverDir, "s.css"), "#only {\n  color: red;\n}\n");

            var hoverPatch1 = QScope.Arch.Html.WebPatcher.Build(hoverDir, new[]
            {
                new QScope.Arch.Html.WebPatcher.Change
                {
                    PagePath = "p.html", ElementPath = "body > div", IdAttr = "only",
                    Prop = "hover:background-color", Value = "#2A2A34",
                },
            });
            var (hoverOk1, hoverMsg1) = QScope.Arch.Html.WebPatcher.Apply(hoverPatch1);
            string hoverCss1 = File.ReadAllText(Path.Combine(hoverDir, "s.css"));
            Check("悬浮回写：首次追加 #only:hover 规则（紧跟基础规则，含声明）",
                hoverOk1
                && hoverCss1.Contains("#only:hover")
                && hoverCss1.Contains("background-color: #2A2A34;")
                && hoverCss1.IndexOf("#only:hover") > hoverCss1.IndexOf("#only {"),
                $"{hoverMsg1} / {hoverCss1.Replace("\n", "|")}");

            var hoverPatch2 = QScope.Arch.Html.WebPatcher.Build(hoverDir, new[]
            {
                new QScope.Arch.Html.WebPatcher.Change
                {
                    PagePath = "p.html", ElementPath = "body > div", IdAttr = "only",
                    Prop = "hover:color", Value = "#FFFFFF",
                },
            });
            var (hoverOk2, hoverMsg2) = QScope.Arch.Html.WebPatcher.Apply(hoverPatch2);
            string hoverCssAfter = File.ReadAllText(Path.Combine(hoverDir, "s.css"));
            int hoverRuleCount = hoverCssAfter.Split("#only:hover").Length - 1;
            Check("悬浮回写：再改一次合并进同一条规则（不重复追加）",
                hoverOk2 && hoverRuleCount == 1 && hoverCssAfter.Contains("color: #FFFFFF;"),
                $"{hoverMsg2} / 规则数={hoverRuleCount}");

            var hoverPatch3 = QScope.Arch.Html.WebPatcher.Build(hoverDir, new[]
            {
                new QScope.Arch.Html.WebPatcher.Change
                {
                    PagePath = "p.html", ElementPath = "body > div:nth-of-type(2)",
                    Prop = "hover:color", Value = "#FFFFFF", TagAttr = "div", ClassAttr = "card",
                },
            });
            // Tailwind 警告：工具类元素的改动落内联 style 时提示知情（不影响落盘）
        File.WriteAllText(Path.Combine(hoverDir, "tw.html"),
            "<html><head><link rel=\"stylesheet\" href=\"s.css\"></head><body>"
            + "<div class=\"p-4 mt-2 bg-[#123456]\" id=\"tw\">x</div></body></html>");
        var twPatch = QScope.Arch.Html.WebPatcher.Build(hoverDir, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "tw.html", ElementPath = "body > div", IdAttr = "tw",
                ClassAttr = "p-4 mt-2 bg-[#123456]",
                Prop = "color", Value = "#00AA33",
            },
        });
        Check("Tailwind 警告：工具类元素触发 Warnings 且不阻断落盘",
            twPatch.Warnings.Count > 0 && twPatch.Warnings[0].Contains("Tailwind")
            && twPatch.TotalEdits > 0,
            string.Join(" | ", twPatch.Warnings));

        Check("悬浮回写：没有 id 的元素明确跳过（tag.class 会波及同类元素）",
                hoverPatch3.TotalEdits == 0
                && hoverPatch3.Skipped.Any(m => m.Contains("hover") && m.Contains("没有 id")),
                $"edits={hoverPatch3.TotalEdits} / {string.Join(" | ", hoverPatch3.Skipped)}");
        }
        finally
        {
            try { Directory.Delete(hoverDir, true); } catch { }
        }

        // 测完导航回主页面：后面的用例都基于 index.html 的 h1，留在 attrs 页会让
        // 它们全部拿到 null（本次就是这么踩的）
        var navBack = new TaskCompletionSource<bool>();
        void NavBackHandler(object? s, CoreWebView2NavigationCompletedEventArgs e) => navBack.TrySetResult(e.IsSuccess);
        cv.NavigationCompleted += NavBackHandler;
        cv.Navigate("https://qscope.app/index.html");
        bool backOk = await Task.WhenAny(navBack.Task, Task.Delay(20000)) == navBack.Task && navBack.Task.Result;
        cv.NavigationCompleted -= NavBackHandler;
        Check("属性测试后回到主页面", backOk);
    }
    finally
    {
        try { Directory.Delete(attrRoot, true); } catch { /* ignore */ }
    }

    Console.WriteLine("---- WebPatcher 安全回归 ----");
    string regressionRoot = Path.Combine(Path.GetTempPath(), "qscope_webpatch_reg_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(regressionRoot);
    try
    {
        string identityHtml = "<html><body><div><span id=\"first\"></span><span id=\"actual\"></span></div></body></html>";
        File.WriteAllText(Path.Combine(regressionRoot, "identity.html"), identityHtml, System.Text.Encoding.UTF8);
        var drift = QScope.Arch.Html.WebPatcher.Build(regressionRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "identity.html", ElementPath = "body > div > span:nth-of-type(2)",
                Prop = "color", Value = "red", TagAttr = "SPAN", IdAttr = "", ClassAttr = "",
                HasIdentitySnapshot = true,
                IdentityPath = new()
                {
                    new("BODY", "", ""), new("DIV", "", ""), new("SPAN", "", ""),
                },
            },
        });
        Check("nth-of-type 命中位置身份不符（含空 id）时拒绝回写",
            drift.TotalEdits == 0 && drift.Skipped.Any(s => s.Contains("身份") || s.Contains("id")),
            $"edits={drift.TotalEdits} skipped={string.Join(" | ", drift.Skipped)}");

        Directory.CreateDirectory(Path.Combine(regressionRoot, "styles"));
        File.WriteAllText(Path.Combine(regressionRoot, "linked.html"),
            "<html><head><link rel=\"stylesheet\" href=\"styles/main.css\"></head><body>" +
            "<div id=\"target\">T</div><div id=\"other\">O</div></body></html>");
        File.WriteAllText(Path.Combine(regressionRoot, "styles", "main.css"),
            "/* @import \"orphan.css\"; */ @import \"theme.css\"; .x { content: \"@import 'orphan.css'\"; } @import \"orphan.css\";");
        File.WriteAllText(Path.Combine(regressionRoot, "styles", "theme.css"), "#target { color: black; }");
        File.WriteAllText(Path.Combine(regressionRoot, "orphan.css"), "#other { color: black; }");
        var linkedPatch = QScope.Arch.Html.WebPatcher.Build(regressionRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "linked.html", ElementPath = "body > div:nth-of-type(1)",
                Prop = "color", Value = "#00AA33", IdAttr = "target", TagAttr = "div",
            },
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "linked.html", ElementPath = "body > div:nth-of-type(2)",
                Prop = "color", Value = "#123456", IdAttr = "other", TagAttr = "div",
            },
        });
        var (linkedOk, linkedMessage) = QScope.Arch.Html.WebPatcher.Apply(linkedPatch);
        Check("只修改页面 link/@import 可达的 CSS，孤立 CSS 回退内联",
            linkedOk && File.ReadAllText(Path.Combine(regressionRoot, "styles", "theme.css")).Contains("#00AA33") &&
            File.ReadAllText(Path.Combine(regressionRoot, "orphan.css")).Contains("color: black") &&
            File.ReadAllText(Path.Combine(regressionRoot, "linked.html")).Contains("style=\"color: #123456;\""),
            linkedMessage);

        File.WriteAllText(Path.Combine(regressionRoot, "quote.html"),
            "<html><body><p style='color: red'>Q</p></body></html>");
        var quotePatch = QScope.Arch.Html.WebPatcher.Build(regressionRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "quote.html", ElementPath = "body > p", Prop = "font-family",
                Value = "'QScope Font'", TagAttr = "p",
            },
        });
        var (quoteOk, quoteMessage) = QScope.Arch.Html.WebPatcher.Apply(quotePatch);
        string quoteAfter = File.ReadAllText(Path.Combine(regressionRoot, "quote.html"));
        Check("合并 style 时保留单引号并转义属性内容",
            quoteOk && quoteAfter.Contains("style='color: red; font-family: &#39;QScope Font&#39;;'") &&
            QScope.Arch.Html.HtmlLocator.FindByPath(QScope.Arch.Html.HtmlLocator.Parse(quoteAfter), "body > p") != null,
            quoteMessage + " " + quoteAfter);

        File.WriteAllText(Path.Combine(regressionRoot, "nested.html"),
            "<html><body><div id=\"wrap\"><span>child</span></div></body></html>");
        var nestedPatch = QScope.Arch.Html.WebPatcher.Build(regressionRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "nested.html", ElementPath = "body > div", Prop = "text", Value = "replaced", IdAttr = "wrap",
            },
        });
        Check("无直接文本的父元素不删除子元素",
            nestedPatch.TotalEdits == 0 && nestedPatch.Skipped.Any(s => s.Contains("直接文本")));

        var traversal = QScope.Arch.Html.WebPatcher.Build(regressionRoot, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "%2e%2e/escape.html", ElementPath = "body > p", Prop = "color", Value = "red",
            },
        });
        Check("URL 编码路径穿越被拒绝", traversal.TotalEdits == 0 && traversal.Skipped.Count > 0);

        string utf16File = Path.Combine(regressionRoot, "utf16.html");
        var utf16 = new System.Text.UnicodeEncoding(false, true, true);
        File.WriteAllBytes(utf16File, utf16.GetPreamble().Concat(utf16.GetBytes("<p>雪</p>")).ToArray());
        var utf16Read = QScope.Arch.Html.WebPatcher.ReadText(utf16File);
        Check("保留 UTF-16 LE BOM 编码", utf16Read.text == "<p>雪</p>" && utf16Read.encoding == "utf-16le" && utf16Read.hasBom);

        string metaFile = Path.Combine(regressionRoot, "meta.html");
        byte[] metaBytes = System.Text.Encoding.ASCII.GetBytes("<meta charset=\"windows-1252\"><p>caf").Concat(new byte[] { 0xE9 }).ToArray();
        File.WriteAllBytes(metaFile, metaBytes);
        Check("按 HTML meta charset 读取非 UTF-8", QScope.Arch.Html.WebPatcher.ReadText(metaFile).text.EndsWith("café"));

        string firstFile = Path.Combine(regressionRoot, "first.txt");
        string lockedFile = Path.Combine(regressionRoot, "locked.txt");
        byte[] firstBytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes("first")).ToArray();
        byte[] lockedBytes = System.Text.Encoding.UTF8.GetBytes("locked");
        File.WriteAllBytes(firstFile, firstBytes);
        File.WriteAllBytes(lockedFile, lockedBytes);
        var rollbackPatch = new QScope.Arch.Html.WebPatcher.PatchResult
        {
            Root = regressionRoot,
            Files = new()
            {
                new() { File = firstFile, Encoding = "utf-8", HasBom = true, Original = "first",
                    Edits = new() { new() { Start = 0, End = 5, NewText = "changed" } } },
                new() { File = lockedFile, Encoding = "utf-8", Original = "locked",
                    Edits = new() { new() { Start = 0, End = 6, NewText = "updated" } } },
            },
        };
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var (rollbackOk, rollbackMessage) = QScope.Arch.Html.WebPatcher.Apply(rollbackPatch);
            Check("多文件后续替换失败时还原先前文件原始 bytes 并清理临时文件",
                !rollbackOk && File.ReadAllBytes(firstFile).SequenceEqual(firstBytes) &&
                File.ReadAllBytes(lockedFile).SequenceEqual(lockedBytes) &&
                !Directory.GetFiles(regressionRoot, "*.qscope_tmp_*").Any(), rollbackMessage);
        }
    }
    catch (Exception ex)
    {
        Check("WebPatcher 安全回归执行", false, ex.Message);
    }
    finally
    {
        try { Directory.Delete(regressionRoot, recursive: true); } catch { }
    }

    try { Directory.Delete(demoCopy, recursive: true); } catch { }

    // 6) 浏览器进程故障日志节流（纯逻辑，不需要真实浏览器）
    Console.WriteLine("---- 故障日志节流 ----");
    {
        var t = new QScope.Arch.Html.BrowserFailureThrottle(TimeSpan.FromSeconds(10), everyNth: 50);
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // 同类故障连续 49 次：只有第 1 次应写日志（第 50 次才再次汇报）
        int reports = 0;
        for (int i = 0; i < 49; i++)
        {
            var (report, _) = t.Register("UtilityProcessExited", fatal: false, t0.AddMilliseconds(i));
            if (report) reports++;
        }
        Check("同类非致命故障 49 次只写 1 条日志", reports == 1, $"实际写了 {reports} 条");

        // 第 50 次应周期汇报一次，并带上累计次数
        var (r50, c50) = t.Register("UtilityProcessExited", fatal: false, t0.AddMilliseconds(49));
        Check("第 50 次周期汇报并带累计次数", r50 && c50 == 50, $"report={r50} repeat={c50}");
        Check("周期汇报文案含累计次数",
            QScope.Arch.Html.BrowserFailureThrottle.Format("UtilityProcessExited", c50).Contains("50"),
            QScope.Arch.Html.BrowserFailureThrottle.Format("UtilityProcessExited", c50));

        // 换一种故障类型：立即汇报（计数重置）
        var (rNew, cNew) = t.Register("RenderProcessExited", fatal: false, t0.AddMilliseconds(60));
        Check("不同类型的故障立即汇报", rNew && cNew == 1, $"report={rNew} repeat={cNew}");

        // 同类但已超出时间窗：也立即汇报
        var (rWin, cWin) = t.Register("UtilityProcessExited", fatal: false, t0.AddSeconds(30));
        Check("超出时间窗后立即汇报", rWin && cWin == 1, $"report={rWin} repeat={cWin}");

        // 致命故障永远立即汇报（即使同类且频率很高）
        var t2 = new QScope.Arch.Html.BrowserFailureThrottle(TimeSpan.FromSeconds(10), everyNth: 50);
        t2.Register("BrowserProcessExited", fatal: true, t0);
        var (rFatal, cFatal) = t2.Register("BrowserProcessExited", fatal: true, t0.AddMilliseconds(1));
        Check("致命故障不被节流（每次都汇报）", rFatal && cFatal == 2, $"report={rFatal} repeat={cFatal}");
    }

    // 7) 树合并逻辑（暴露 WebStudioWindow 空树问题的证据测试）
    Console.WriteLine("---- 树合并 ----");    var rootList = new System.Collections.ObjectModel.ObservableCollection<QScope.Arch.Html.WebNode>();
    var incoming = new List<QScope.Arch.Html.WebNode>
    {
        new() { Path = "body > header", Tag = "HEADER" },
        new() { Path = "body > main", Tag = "MAIN" },
        new() { Path = "body > footer", Tag = "FOOTER" },
    };
    QScope.Arch.Html.WebTreeMerge.Merge(rootList, incoming);
    Check("首次合并后树应保留 3 个顶层节点", rootList.Count == 3, $"实际 {rootList.Count} 个");

    // 8) 数值样式单位：面板发送纯数字时 CSS 是否生效（证据测试）
    var fsBefore = await cv.ExecuteScriptAsync(
        $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).fontSize");
    await cv.ExecuteScriptAsync(
        $"document.querySelector({JsonEncode(h1Path)}).style.setProperty('font-size','40')");
    var fsAfterNoUnit = await cv.ExecuteScriptAsync(
        $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).fontSize");
    await cv.ExecuteScriptAsync(
        $"document.querySelector({JsonEncode(h1Path)}).style.setProperty('font-size','40px')");
    var fsAfterPx = await cv.ExecuteScriptAsync(
        $"getComputedStyle(document.querySelector({JsonEncode(h1Path)})).fontSize");
    Console.WriteLine($"    before={fsBefore} noUnit={fsAfterNoUnit} withPx={fsAfterPx}");
    Check("数值样式需带单位才生效（纯数字无效）",
        fsAfterNoUnit == fsBefore && fsAfterPx != fsBefore,
        $"before={fsBefore} noUnit={fsAfterNoUnit} withPx={fsAfterPx}");

    // 9) 按网址打开（dev server 只读会话）：不做目录映射，直接导航到 HTTP 页面。
    // 这条链路是给 Vite/Next 这类"源码必须经 dev server 转译"的工程用的：
    // 用文件协议打开它们连样式和脚本都加载不出来，等于整个网页模式用不了。
    {
        // WebBridge 自己建 WebView2 环境：这里让它用独立临时目录，
        // 并沿用本次冒烟的禁用 GPU 参数（远程/虚拟会话里 GPU 进程会反复崩）。
        // 固定目录 + 运行前清空，理由同上面的 dataDir（别再造出一堆 5.6MB 的残留）。
        string urlDataDir = Path.Combine(Path.GetTempPath(), "qscope_ws_url_smoke");
        try { if (Directory.Exists(urlDataDir)) Directory.Delete(urlDataDir, true); } catch { }
        Environment.SetEnvironmentVariable("QSCOPE_WEBVIEW_DATA", urlDataDir);
        Environment.SetEnvironmentVariable(
            "QSCOPE_WEBVIEW_ARGS", "--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox");
        var (srv, port) = StartTinyHttpServer(
            "<!doctype html><html><head><title>DevServer</title></head><body>"
            + "<h1 id=\"urlOnly\">来自 dev server</h1>"
            + "<button id=\"urlBtn\">按钮</button></body></html>");
        var wvUrl = new Microsoft.Web.WebView2.Wpf.WebView2();
        ((System.Windows.Controls.Grid)window.Content).Children.Add(wvUrl);
        try
        {
            var bridge = new QScope.Arch.Html.WebBridge();
            await bridge.OpenUrlAsync(wvUrl, $"http://127.0.0.1:{port}/");

            bool probeReady = false;
            for (int i = 0; i < 80 && !probeReady; i++)
            {
                await Task.Delay(200);
                var r = await wvUrl.CoreWebView2.ExecuteScriptAsync(
                    "typeof window.__qscope === 'object' && window.__qscope.enum ? 'ready' : ''");
                probeReady = r.Contains("ready");
            }
            Check("按网址打开：探测脚本注入到 HTTP 页面", probeReady);

            var urlDom = await wvUrl.CoreWebView2.ExecuteScriptAsync("__qscope.enum()");
            Check("按网址打开：HTTP 页面能枚举出 DOM（#urlOnly 与按钮文字都在树里）",
                urlDom.Contains("urlOnly") && urlDom.Contains("来自 dev server")
                && urlDom.Contains("按钮"),
                urlDom.Length > 300 ? urlDom[..300] : urlDom);

            // 实时改在只读会话里必须照常生效（只读限制的是"回写源码"，不是"改页面"）
            var urlSet = await wvUrl.CoreWebView2.ExecuteScriptAsync(
                "__qscope.set('body > h1', 'color', '#ff0000')");
            var urlColor = await wvUrl.CoreWebView2.ExecuteScriptAsync(
                "getComputedStyle(document.querySelector('body > h1')).color");
            Check("按网址打开：实时改仍然生效",
                urlSet.Contains("\"ok\":true") && urlColor.Contains("255, 0, 0"),
                $"{urlSet} / {urlColor}");
        }
        catch (Exception ex)
        {
            Check("按网址打开：dev server 只读会话", false, ex.Message);
        }
        finally
        {
            try { srv.Stop(); } catch { }
            wvUrl.Dispose();
        }
    }

    // 9.5) OPT-016：Shadow DOM（open）与同源 iframe 的枚举、实时改、预览定位、回写跳过。
    // 路径模型用 " >>> " 标记文档边界：host路径 >>> 子文档内相对段。
    {
        var navShadow = new TaskCompletionSource<bool>();
        void ShadowNavHandler(object? sender, CoreWebView2NavigationCompletedEventArgs e)
            => navShadow.TrySetResult(e.IsSuccess);
        cv.NavigationCompleted += ShadowNavHandler;
        cv.Navigate("https://qscope.app/shadow-test.html");
        bool shadowNavOk = await Task.WhenAny(navShadow.Task, Task.Delay(20000)) == navShadow.Task && navShadow.Task.Result;
        cv.NavigationCompleted -= ShadowNavHandler;
        Check("shadow/iframe 夹具页面加载成功", shadowNavOk);

        bool probeReady = false;
        for (int i = 0; i < 80 && !probeReady; i++)
        {
            await Task.Delay(200);
            var r0 = await cv.ExecuteScriptAsync(
                "typeof window.__qscope === 'object' && window.__qscope.enum ? 'ready' : ''");
            probeReady = r0.Contains("ready");
        }
        var shadowDom = await cv.ExecuteScriptAsync("__qscope.enum()");
        Check("枚举：shadow 内元素进树（卡片标题）",
            shadowDom.Contains("卡片标题") && shadowDom.Contains(">>>"),
            shadowDom.Length > 200 ? shadowDom[..200] : shadowDom);
        Check("枚举：同源 iframe 内容进树（内嵌文字）",
            shadowDom.Contains("内嵌文字") && shadowDom.Contains("body > iframe >>> body > b"),
            "");

        // 实时改：resolve 逐段降入 shadowRoot，改完在 shadow 内读 computed
        var setShadow = await cv.ExecuteScriptAsync(
            "__qscope.set('body > my-card >>> h3', 'color', '#00AA33')");
        var shadowColor = await cv.ExecuteScriptAsync(
            "var el=__qscope.resolve('body > my-card >>> h3');" +
            "el?getComputedStyle(el).color:'(resolve 失败)'");
        Check("实时改：shadow 内元素生效（resolve 逐段降入）",
            setShadow.Contains("\"ok\":true") && shadowColor.Contains("0, 170, 51"),
            $"{setShadow} / {shadowColor}");

        // iframe 内元素：经 contentDocument 解析
        var setIframe = await cv.ExecuteScriptAsync(
            "__qscope.set('body > iframe >>> body > b', 'color', '#AA0000')");
        var iframeColor = await cv.ExecuteScriptAsync(
            "var f=document.getElementById('inner');var el=f.contentDocument.getElementById('ib');" +
            "el?getComputedStyle(el).color:'(iframe 不可达)'");
        Check("实时改：同源 iframe 内元素生效",
            setIframe.Contains("\"ok\":true") && iframeColor.Contains("170, 0, 0"),
            $"{setIframe} / {iframeColor}");

        // 预览定位：截图脚本复用 __qscope.resolve（这里只验证矩形能取到）
        var rect = await cv.ExecuteScriptAsync(
            QScope.Arch.Html.WebBridge.BuildElementRectScript("body > my-card >>> h3"));
        Check("元素预览：跨文档路径能取到矩形（走 __qscope.resolve）",
            rect.Contains("\"w\":") && !rect.Contains("null"), rect.Length > 120 ? rect[..120] : rect);

        // 悬浮态：跨文档元素的 :hover 规则需要注入其所在文档才能生效，
        // 主文档的 <style> 里写 >>> 选择器是非法 CSS（浏览器静默丢弃）——
        // 所以必须明确拒绝，而不是"返回成功但没效果"
        var setHoverCross = await cv.ExecuteScriptAsync(
            "__qscope.set('body > my-card >>> h3', 'hover:color', '#00AA33')");
        Check("悬浮态：跨文档元素明确拒绝（非法选择器不静默）",
            setHoverCross.Contains("\"ok\":false")
            && setHoverCross.Contains("悬浮态预览暂不支持"),
            setHoverCross);

        // 回写：跨文档路径必须明确 Skipped——shadow 内容是脚本渲染的，iframe 内容在另一文档
        var crossPatch = QScope.Arch.Html.WebPatcher.Build(root, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "index.html", ElementPath = "body > my-card >>> h3",
                Prop = "color", Value = "#00AA33",
            },
        });
        Check("回写：跨文档路径明确跳过（不猜源码位置）",
            crossPatch.TotalEdits == 0
            && crossPatch.Skipped.Any(m => m.Contains("Shadow DOM") || m.Contains("iframe")),
            string.Join(" | ", crossPatch.Skipped));

        // 恢复主页面，不影响后续用例
        var navBack3 = new TaskCompletionSource<bool>();
        void NavBack3Handler(object? s2, CoreWebView2NavigationCompletedEventArgs e2)
            => navBack3.TrySetResult(e2.IsSuccess);
        cv.NavigationCompleted += NavBack3Handler;
        cv.Navigate("https://qscope.app/index.html");
        await Task.WhenAny(navBack3.Task, Task.Delay(20000));
        cv.NavigationCompleted -= NavBack3Handler;
    }

    // 9.6) 悬浮态重放的**前提**验证（探针层）：:hover 的实时效果住在探针内存里，
    // 导航到新文档后必须清空——宿主（WebModeController）据此在页面就绪后重放。
    // 注意：宿主重放本身在这套测试里无法覆盖——WebSmoke 是裸探针层（不实例化
    // WebModeController），UiSmoke 的网页场景是假树面板渲染（无 bridge/导航），
    // HostSmoke 是 PyQt 工程。该链路以代码审查 + 编译验证，backlog 已标注。
    {
        async Task<bool> WaitProbeReadyAsync()
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(200);
                var r = await cv.ExecuteScriptAsync(
                    "typeof window.__qscope === 'object' && window.__qscope.enum ? 'ready' : ''");
                if (r.Contains("ready")) return true;
            }
            return false;
        }
        async Task NavigateAndWaitAsync(string url)
        {
            var tcs = new TaskCompletionSource<bool>();
            void H(object? sender, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult(e.IsSuccess);
            cv.NavigationCompleted += H;
            cv.Navigate(url);
            await Task.WhenAny(tcs.Task, Task.Delay(20000));
            cv.NavigationCompleted -= H;
            await WaitProbeReadyAsync();
        }

        Check("重放前提：主页探针就绪", await WaitProbeReadyAsync());
        // index.html 真实存在的元素（之前误用了 attrs.html 的 nameBox，element not found）
        var setReplay = await cv.ExecuteScriptAsync(
            "__qscope.set('input#name-field', 'hover:background-color', '#00AA33')");
        Check("重放前提：hover 改动已落账", setReplay.Contains("\"ok\":true"), setReplay);

        await NavigateAndWaitAsync("https://qscope.app/shadow-test.html");
        var goneAfterNav = await cv.ExecuteScriptAsync(
            "(document.getElementById('qscope-hover')||{textContent:'(无样式表)'}).textContent");
        Check("重放前提：导航到新文档后 hover 记账确已清空",
            !goneAfterNav.Contains("#00AA33"),
            "新文档样式表: " + goneAfterNav);

        await NavigateAndWaitAsync("https://qscope.app/index.html");
    }

    // 9.7) OPT-055：页面错误转发——console.error / 未捕获异常转成宿主日志消息。
    // 处理器必须在导航**前**挂上：报错发生在页面加载阶段。
    {
        var pageErrors = new List<string>();
        void ErrMsgHandler(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);
                if (doc.RootElement.TryGetProperty("t", out var t) && t.GetString() == "log"
                    && doc.RootElement.TryGetProperty("m", out var m))
                    pageErrors.Add(m.GetString() ?? "");
            }
            catch { }
        }
        async Task<bool> WaitReadyAsync()
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(200);
                var r = await cv.ExecuteScriptAsync(
                    "typeof window.__qscope === 'object' && window.__qscope.enum ? 'ready' : ''");
                if (r.Contains("ready")) return true;
            }
            return false;
        }
        async Task NavAsync(string url)
        {
            var tcs = new TaskCompletionSource<bool>();
            void H(object? sender, CoreWebView2NavigationCompletedEventArgs e) => tcs.TrySetResult(e.IsSuccess);
            cv.NavigationCompleted += H;
            cv.Navigate(url);
            await Task.WhenAny(tcs.Task, Task.Delay(20000));
            cv.NavigationCompleted -= H;
            await WaitReadyAsync();
        }

        cv.WebMessageReceived += ErrMsgHandler;
        await NavAsync("https://qscope.app/error-test.html");
        Check("页面错误：console.error 被转发（宿主日志可见）",
            pageErrors.Any(m => m.Contains("[console.error]") && m.Contains("数据加载失败")),
            string.Join(" | ", pageErrors));
        Check("页面错误：未捕获异常被转发（含文件与行号）",
            pageErrors.Any(m => m.Contains("[页面异常]") && m.Contains("undefinedFn")),
            string.Join(" | ", pageErrors));
        cv.WebMessageReceived -= ErrMsgHandler;
        await NavAsync("https://qscope.app/index.html");
    }

    // 10) 同一 user data folder 二次初始化（多窗口打开两个网页面板的场景）
    // 固定目录 + 前置清空：本用例要的是"干净的首次初始化"，不是"每次一个新目录"。
    string udf = Path.Combine(Path.GetTempPath(), "qscope_ws_udf_smoke");
    try { if (Directory.Exists(udf)) Directory.Delete(udf, true); } catch { }
    string envBehavior;
    try
    {
        var e1 = await CoreWebView2Environment.CreateAsync(userDataFolder: udf);
        var e2 = await CoreWebView2Environment.CreateAsync(userDataFolder: udf);
        var wv2 = new Microsoft.Web.WebView2.Wpf.WebView2();
        ((System.Windows.Controls.Grid)window.Content).Children.Add(wv2);
        await wv2.EnsureCoreWebView2Async(e2);
        var okNavigate = wv2.CoreWebView2 != null && e1 != null;
        envBehavior = okNavigate ? "ok（可并存）" : "初始化未完成";
        Check("多窗口场景：同数据目录二次初始化", okNavigate, envBehavior);
        wv2.Dispose();
    }
    catch (Exception ex)
    {
        envBehavior = "throw: " + ex.Message;
        Check("多窗口场景：同数据目录二次初始化", false, envBehavior);
    }


    // 极简 HTTP 服务：只用来喂「按网址打开」这条用例。
    // 不用 HttpListener —— 它要 URL ACL，非管理员跑测试常常直接被拒；
    // TcpListener 监听 127.0.0.1 的随机端口没有这个限制。
    static (System.Net.Sockets.TcpListener Server, int Port) StartTinyHttpServer(string html)
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var body = System.Text.Encoding.UTF8.GetBytes(html);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch { return; }                      // Stop() 之后退出
                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var ns = client.GetStream())
                    {
                        try
                        {
                            var buf = new byte[4096];
                            var head = new System.Text.StringBuilder();
                            while (!head.ToString().Contains("\r\n\r\n"))
                            {
                                int n = await ns.ReadAsync(buf, 0, buf.Length);
                                if (n <= 0) break;
                                head.Append(System.Text.Encoding.ASCII.GetString(buf, 0, n));
                            }
                            var resp = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n"
                                     + $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                            await ns.WriteAsync(System.Text.Encoding.ASCII.GetBytes(resp));
                            await ns.WriteAsync(body);
                            await ns.FlushAsync();
                        }
                        catch { /* 单个连接失败不影响用例 */ }
                    }
                });
            }
        });
        return (listener, port);
    }

    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "WEB_SMOKE PASS" : $"WEB_SMOKE FAIL（{failures} 项失败）");
    return failures == 0 ? 0 : 1;
    }

    private static string JsonEncode(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
