using System.IO;
using System.Windows;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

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
            : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "demo-web");
        root = Path.GetFullPath(root!);

        if (!Directory.Exists(root) || !File.Exists(Path.Combine(root, "index.html")))
        {
            Console.Error.WriteLine($"[websmoke] 未找到 demo 工程：{root}");
            return 64;
        }

        string probePath = Path.Combine(root, "..", "host", "QScope.Host", "Web", "inject", "probe.js");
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

    var wv = new Microsoft.Web.WebView2.Wpf.WebView2();
    ((System.Windows.Controls.Grid)window.Content).Children.Add(wv);

    // 独立临时数据目录 + 禁用 GPU：冒烟环境（远程/虚拟会话）中 GPU 进程易崩溃
    var dataDir = Path.Combine(Path.GetTempPath(), "qscope_websmoke_" + Guid.NewGuid().ToString("N"));
    var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox" };
    var env = await CoreWebView2Environment.CreateAsync(
        userDataFolder: dataDir, options: options);
    await wv.EnsureCoreWebView2Async(env);
    var cv = wv.CoreWebView2;

    string? crashInfo = null;
    cv.ProcessFailed += (_, e) =>
    {
        crashInfo = $"{e.ProcessFailedKind}";
        Console.WriteLine($"[websmoke] !! 浏览器进程崩溃：{crashInfo}");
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
            tree = treeEl;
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

    // 4) 定位 + 拾取开关
    var loc = await cv.ExecuteScriptAsync($"__qscope.locate({JsonEncode(h1Path)}).ok");
    Check("定位（scrollIntoView + 描边）", loc.Contains("true"));
    await cv.ExecuteScriptAsync("__qscope.pick(true)");
    // locate 会触发 showOverlay（惰性挂载）；overlay 属于我们自己的标记元素，枚举应排除
    var pickOn = await cv.ExecuteScriptAsync(
        "document.querySelector('[data-qscope]') ? 'overlay-exists' : 'none'");
    Check("拾取/定位 overlay 已挂载", pickOn.Contains("overlay-exists"), pickOn);
    await cv.ExecuteScriptAsync("__qscope.pick(false)");

    // 5) 源码回写链路（纯逻辑：HtmlLocator + WebPatcher，对 demo 副本操作）
    Console.WriteLine("---- 源码回写 ----");
    var demoCopy = Path.Combine(Path.GetTempPath(), "qscope_ws_patch_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(demoCopy);
    foreach (var f in Directory.GetFiles(root))
        File.Copy(f, Path.Combine(demoCopy, Path.GetFileName(f)));
    string indexFile = Path.Combine(demoCopy, "index.html");

    var changes = new List<QScope.Host.Web.WebPatcher.Change>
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
    var patch = QScope.Host.Web.WebPatcher.Build(demoCopy, changes);
    Check("补丁生成（4 处改动 + 未命中提示 + 2 个文件）",
        patch.TotalEdits == 4 && patch.Skipped.Count >= 2 && patch.Files.Count == 2,
        $"edits={patch.TotalEdits} skipped={patch.Skipped.Count} files={patch.Files.Count}");
    Check("tag 漂移被拦截（span ≠ section）",
        patch.Skipped.Any(s => s.Contains("标签") && s.Contains("span")),
        string.Join(" | ", patch.Skipped));
    foreach (var s in patch.Skipped) Console.WriteLine("    skipped: " + s);

    var (applyOk, applyMsg) = QScope.Host.Web.WebPatcher.Apply(patch);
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

    var (apply2, _) = QScope.Host.Web.WebPatcher.Apply(patch);
    Check("写前校验（同一补丁二次应用被拒绝）", !apply2);

    var reparse = QScope.Host.Web.HtmlLocator.FindByPath(
        QScope.Host.Web.HtmlLocator.Parse(after), "body > header > h1");
    Check("修改后 HTML 仍可解析定位", reparse != null);

    try { Directory.Delete(demoCopy, recursive: true); } catch { }

    // 6) 浏览器进程故障日志节流（纯逻辑，不需要真实浏览器）
    Console.WriteLine("---- 故障日志节流 ----");
    {
        var t = new QScope.Host.Web.BrowserFailureThrottle(TimeSpan.FromSeconds(10), everyNth: 50);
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
            QScope.Host.Web.BrowserFailureThrottle.Format("UtilityProcessExited", c50).Contains("50"),
            QScope.Host.Web.BrowserFailureThrottle.Format("UtilityProcessExited", c50));

        // 换一种故障类型：立即汇报（计数重置）
        var (rNew, cNew) = t.Register("RenderProcessExited", fatal: false, t0.AddMilliseconds(60));
        Check("不同类型的故障立即汇报", rNew && cNew == 1, $"report={rNew} repeat={cNew}");

        // 同类但已超出时间窗：也立即汇报
        var (rWin, cWin) = t.Register("UtilityProcessExited", fatal: false, t0.AddSeconds(30));
        Check("超出时间窗后立即汇报", rWin && cWin == 1, $"report={rWin} repeat={cWin}");

        // 致命故障永远立即汇报（即使同类且频率很高）
        var t2 = new QScope.Host.Web.BrowserFailureThrottle(TimeSpan.FromSeconds(10), everyNth: 50);
        t2.Register("BrowserProcessExited", fatal: true, t0);
        var (rFatal, cFatal) = t2.Register("BrowserProcessExited", fatal: true, t0.AddMilliseconds(1));
        Check("致命故障不被节流（每次都汇报）", rFatal && cFatal == 2, $"report={rFatal} repeat={cFatal}");
    }

    // 7) 树合并逻辑（暴露 WebStudioWindow 空树问题的证据测试）
    Console.WriteLine("---- 树合并 ----");    var rootList = new System.Collections.ObjectModel.ObservableCollection<QScope.Host.Web.WebNode>();
    var incoming = new List<QScope.Host.Web.WebNode>
    {
        new() { Path = "body > header", Tag = "HEADER" },
        new() { Path = "body > main", Tag = "MAIN" },
        new() { Path = "body > footer", Tag = "FOOTER" },
    };
    QScope.Host.Web.WebTreeMerge.Merge(rootList, incoming);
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

    // 9) 同一 user data folder 二次初始化（多窗口打开两个网页面板的场景）
    string udf = Path.Combine(Path.GetTempPath(), "qscope_ws_udf_" + Guid.NewGuid().ToString("N"));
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

    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "WEB_SMOKE PASS" : $"WEB_SMOKE FAIL（{failures} 项失败）");
    return failures == 0 ? 0 : 1;
    }

    private static string JsonEncode(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
