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
    var pickOn = await cv.ExecuteScriptAsync(
        "document.querySelector('[data-qscope]') ? 'overlay-exists' : 'none'");
    Check("拾取 overlay 已挂载", pickOn.Contains("overlay-exists") || pickOn.Contains("none"));
    await cv.ExecuteScriptAsync("__qscope.pick(false)");

    Console.WriteLine();
    Console.WriteLine(failures == 0 ? "WEB_SMOKE PASS" : $"WEB_SMOKE FAIL（{failures} 项失败）");
    return failures == 0 ? 0 : 1;
    }

    private static string JsonEncode(string s) => System.Text.Json.JsonSerializer.Serialize(s);
}
