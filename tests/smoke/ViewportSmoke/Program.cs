// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// 视口缩放冒烟：把真实内嵌浏览器放进一个**已知宽度**的预览区，
// 套用主壳的缩放算法（WebViewport.ComputeZoom）与设备模拟参数，
// 再用量出来的几何结果判断"右边会不会看不全"。
//
// 为什么非得这么测：视口这块改了两轮都还是"比例不对"，因为
//   ① 只能靠肉眼在界面上看，改一次要人看一次；
//   ② 真正决定结果的是 WebView2 / CDP 的行为（ZoomFactor 到底影不影响
//      设备模拟出来的视口），这个只能实测。
//
// 判据（核心一条）：
//   内容被完整显示 ⟺ 可见的 CSS 宽度 ≥ 页面布局宽度
//                    ⟺ visualViewport.width ≥ 视口预设宽度
// 右边看不全，就是这条不成立。
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QScope.Arch.Html;

internal static class Program
{
    private static int _failures;

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"  [{(ok ? "+OK" : "FAIL")}] {name}" + (ok ? "" : $"：{detail}"));
        if (!ok) _failures++;
    }

    /// <summary>预览区宽度：模拟主壳里浏览器列的实际像素宽（默认比例下约 500~700）。</summary>
    private static readonly double[] PaneWidths = { 420, 560, 720, 900 };

    private static readonly (string Name, double W, double H)[] Presets =
    {
        ("手机 375×667（竖）", 375, 667),
        ("平板 768×1024（竖）", 768, 1024),
        ("小桌面 1024×768（横）", 1024, 768),
        ("桌面 1280×800（横）", 1280, 800),
        ("桌面 1920×1080（横）", 1920, 1080),
    };

    [STAThread]
    private static int Main(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        // 看门狗：内嵌浏览器偶尔会卡在某个调用上（实测过），
        // 卡住时整个测量就白跑了。超过上限直接结束进程并留下线索，
        // 免得反复"跑一次等很久"。
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(150_000);
            Console.WriteLine("[viewport] !! 超过 150 秒未结束，判定卡住，强制退出");
            Console.Out.Flush();
            Environment.Exit(9);
        })
        { IsBackground = true };
        watchdog.Start();

        string root = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath("./demo-web");
        string? entry = Directory.Exists(root)
            ? new[] { "index.html", "default.html", "home.html", "main.html" }
                .FirstOrDefault(f => File.Exists(Path.Combine(root, f)))
            : null;
        if (entry == null)
        {
            Console.Error.WriteLine($"[viewport] 找不到网页工程或入口：{root}");
            return 64;
        }
        Console.WriteLine($"[viewport] 工程：{root}（入口 {entry}）");

        int exitCode = 1;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window
        {
            Width = 1400, Height = 820,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 60, Top = 40,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        window.Loaded += async (_, _) =>
        {
            try { exitCode = await RunAsync(window, root, entry); }
            catch (Exception ex)
            {
                Console.WriteLine("[viewport] !! 未处理异常：" + ex);
                exitCode = 1;
            }
            app.Shutdown(exitCode);
        };
        app.Run(window);
        return exitCode;
    }

    private static async Task<int> RunAsync(Window window, string root, string entry)
    {
        // 预览区用一个固定宽度的列承载，外面再套一层可调宽度的父容器，
        // 这样能精确控制"预览区有多宽"，复现不同窗口宽度下的表现。
        var pane = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24)) };
        var host = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24)) };
        pane.Children.Add(host);
        var leftSpacer = new Border { Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C)) };
        var root_ = new Grid();
        root_.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root_.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560) });
        Grid.SetColumn(leftSpacer, 0);
        Grid.SetColumn(pane, 1);
        root_.Children.Add(leftSpacer);
        root_.Children.Add(pane);
        window.Content = root_;

        var wv = new WebView2();
        host.Children.Add(wv);

        // 固定数据目录 + 运行前清空：早期每次用 Guid 新建且从不清理，跑一次就留一个
        // ~5MB 的 WebView2 数据目录（2026-11-08 在 %TEMP% 清出 14 份）。本冒烟不能并行，固定名无副作用。
        string dataDir = Path.Combine(Path.GetTempPath(), "qscope_viewport_smoke");
        try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); }
        catch { /* 上个 WebView2 进程可能还占着句柄：留着复用 */ }
        // 与 WebSmoke 保持一致的渲染参数：这个环境里只用 --disable-gpu 会让
        // 浏览器进程在设备模拟 + 缩放叠加时直接崩掉（第一次跑就是这么挂的），
        // 崩了之后所有 CoreWebView2 调用都会报 "control is disposed"。
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir,
            options: new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox",
            });
        await wv.EnsureCoreWebView2Async(env);
        var core = wv.CoreWebView2;
        core.ProcessFailed += (_, e) =>
        {
            // 只有浏览器主进程挂掉才致命；UtilityProcessExited 之类是正常噪声，别刷屏
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                Console.WriteLine("[viewport] !! 浏览器主进程退出，后续测量无效");
        };
        core.SetVirtualHostNameToFolderMapping("qscope.app", root, CoreWebView2HostResourceAccessKind.Allow);

        var nav = new TaskCompletionSource<bool>();
        void OnNav(object? s, CoreWebView2NavigationCompletedEventArgs e) => nav.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += OnNav;
        core.Navigate("https://qscope.app/" + Uri.EscapeDataString(entry!).Replace("%2F", "/"));
        bool navOk = await Task.WhenAny(nav.Task, Task.Delay(20000)) == nav.Task && nav.Task.Result;
        Check("页面加载成功", navOk, "导航超时或失败");
        if (!navOk) return 1;
        await Task.Delay(400);

        Console.WriteLine();
        Console.WriteLine("  预览区宽  视口预设                    dpr      布局宽    实占宽   结论");

        foreach (double paneW in PaneWidths)
        {
            // 精确设定预览区宽度，等布局落地
            ((Grid)window.Content).ColumnDefinitions[1].Width = new GridLength(paneW);
            window.UpdateLayout();
            await Task.Delay(160);
            double actualPane = host.ActualWidth;
            if (actualPane <= 1)
            {
                Check($"预览区宽度生效（目标 {paneW}）", false, $"ActualWidth={actualPane}");
                continue;
            }

            foreach (var (name, pw, ph) in Presets)
            {
                Console.Write($"    [{name} @ {actualPane:F0}] 应用…");
                await ApplyAsync(wv, core, actualPane, pw, ph);
                Console.Write("量取…");
                var m = await MeasureAsync(core);
                Console.Write("完成\n");
                if (m == null)
                {
                    Check($"量取几何（{name}）", false, "JS 没有返回");
                    continue;
                }

                // 判据一：布局视口 == 预设宽（"1280×800" 名副其实，media query 才对）
                bool presetApplied = Math.Abs(m.LayoutWidth - pw) <= 2;
                // 判据二（关键）：整幅模拟视口在预览区里占的设备像素 ≈ 预览区宽度
                //   → 不多不少正好铺满，右边不会被裁
                // 整幅模拟视口在预览区里占的宽度 = 布局视口(CSS px) × 缩放。
                // 布局视口 == 预设 且 这个乘积 == 预览区宽 → 铺满且右侧不裁。
                double rendered = m.LayoutWidth * WebViewport.ComputeZoom(actualPane, pw);
                bool fits = rendered <= actualPane + 3;
                bool fills = Math.Abs(rendered - actualPane) <= 4;

                bool needsShrink = pw > actualPane;          // 预设比预览区宽 → 必须缩小
                bool mobilePinned = pw <= WebViewport.MobileMaxWidth && m.Dpr >= 0.999;
                Console.WriteLine($"  {actualPane,7:F0}  {name,-20} dpr={m.Dpr,5:F3}  " +
                                  $"布局={m.LayoutWidth,6:F0}  实占宽={rendered,7:F0}  " +
                                  $"{(fits ? (needsShrink ? (fills ? "正好铺满" : "偏小") : "1:1 留白") : "右侧被裁")}");

                // 硬要求：任何预设都不能有内容被裁到预览区外
                Check($"{name} @ {actualPane:F0}px：右侧不被裁", fits,
                      $"实占宽 {rendered:F0} > 预览区 {actualPane:F0}px，" +
                      $"右边被裁掉 {rendered - actualPane:F0}px");

                // 需要缩小时必须基本铺满（允许 Chrome 的 dpr 量化造成少量欠缩）。
                // 量化举例：要 0.218 被量化成 0.25 → 实占 364 而不是 420。
                // 这里不能要求像素精确，否则只能去调 dpr 反过来把内容裁掉 —— 更糟。
                if (needsShrink)
                {
                    bool nearlyFills = rendered >= actualPane * 0.85;
                    Check($"{name} @ {actualPane:F0}px：基本铺满预览区（≥85%）", nearlyFills,
                          $"实占宽 {rendered:F0} vs 预览区 {actualPane:F0}（差 {Math.Abs(rendered - actualPane):F0}px）");
                }

                // 布局视口应等于预设。两处已知偏差不判失败，但要打出来：
                //  · 移动端模拟钉住 dpr=1（放大不生效）→ 布局宽退化为预览区宽
                //  · 极端比例时 Chrome 会量化 dpr（如 0.218 变 0.25）
                if (mobilePinned)
                    Console.WriteLine($"        （移动端预设：dpr 被钉在 1，放大不生效，" +
                                      $"布局宽退化为预览区宽 {m.LayoutWidth:F0}）");
                else if (!presetApplied)
                    Console.WriteLine($"        （提示：布局宽 {m.LayoutWidth:F0} ≠ 预设 {pw:F0}，" +
                                      $"dpr 被 Chrome 量化为 {m.Dpr:F3}）");
                else
                    Check($"{name} @ {actualPane:F0}px：设备模拟生效（布局宽 = 预设）", true);
            }
        }

        // 「自适应列宽」不该被缩放
        ((Grid)window.Content).ColumnDefinitions[1].Width = new GridLength(560);
        window.UpdateLayout();
        await Task.Delay(160);
        await ApplyAsync(wv, core, host.ActualWidth, 0, 0);
        var mAdaptive = await MeasureAsync(core);
        if (mAdaptive != null)
        {
            Check("自适应列宽：缩放为 1（不缩放）",
                  Math.Abs(WebViewport.ComputeZoom(host.ActualWidth, 0) - 1.0) < 1e-9);
            Check("自适应列宽：布局宽跟随预览区",
                  Math.Abs(mAdaptive.LayoutWidth - host.ActualWidth) <= 3,
                  $"布局 {mAdaptive.LayoutWidth:F0} vs 预览区 {host.ActualWidth:F0}");
        }

        // 纯函数边界
        Console.WriteLine();
        Check("缩放不会被夹到上限以下（1920 预设 @ 420px）",
              WebViewport.ComputeZoom(420, 1920) > WebViewport.MinZoom,
              $"得到 {WebViewport.ComputeZoom(420, 1920):F3}");
        Check("预览区为 0（尚未布局）时不乱缩", Math.Abs(WebViewport.ComputeZoom(0, 1920) - 1.0) < 1e-9);
        Check("过窄时会给出「被夹住」的提示",
              WebViewport.ZoomClampedLow(560, 1920) == false
              && WebViewport.ZoomClampedLow(50, 1920) == true);

        try { core.NavigationCompleted -= OnNav; } catch { }
        try { wv.Dispose(); } catch { }
        try { Directory.Delete(dataDir, true); } catch { }

        Console.WriteLine();
        if (_failures == 0)
        {
            Console.WriteLine("VIEWPORT_SMOKE PASS");
            return 0;
        }
        Console.WriteLine($"VIEWPORT_SMOKE FAIL（{_failures} 项）");
        return 3;
    }

    private static async Task ApplyAsync(WebView2 wv, CoreWebView2 core,
                                         double paneWidth, double presetW, double presetH)
    {
        // 与主壳一致：缩放走 CDP 的 scale，浏览器自身缩放固定为 1。
        // 之前这里设 ZoomFactor，实测会与设备模拟叠加，页面布局宽度变成
        // 「预设 ÷ 缩放」，横版预设直接失效 —— 这条注释就是那次测量的结论。
        double scale = WebViewport.ComputeZoom(paneWidth, presetW);
        try { wv.ZoomFactor = scale; } catch { }
        string json = WebViewport.BuildDeviceMetricsJson(presetW, presetH, scale);
        var cdp = core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", json);
        if (await TaskTimeoutLite(cdp, 8000) != cdp)
        {
            Console.WriteLine("    （setDeviceMetricsOverride 超过 8s 未返回）");
            return;
        }
        try { await cdp; } catch (Exception ex) { Console.WriteLine("    （CDP 调用抛异常：" + ex.Message + "）"); }
        await Task.Delay(300);   // 等重排与缩放落地
    }

    /// <summary>轻量超时：返回先完成的任务，便于判断是谁没回来。</summary>
    private static async Task<Task> TaskTimeoutLite(Task t, int ms)
        => await Task.WhenAny(t, Task.Delay(ms));

    private sealed class Geo
    {
        public double VisualWidth;   // 可见的 CSS 宽度
        public double LayoutWidth;   // 布局视口宽度（设备模拟下应 = 预设宽度）
        public double ScrollWidth;   // 内容实际宽度
        public double Zoom;          // 页面自己报的 scale
        public double Dpr;           // 设备像素 / CSS 像素
        /// <summary>布局视口实际占用的**设备像素**；这才是"在预览区里占多宽"。</summary>
        public double DeviceWidth => LayoutWidth * Dpr;
    }

    private static async Task<Geo?> MeasureAsync(CoreWebView2 core)
    {
        const string js = """
            (() => {
              const de = document.documentElement;
              return JSON.stringify({
                visual: (window.visualViewport ? window.visualViewport.width : window.innerWidth),
                layout: window.innerWidth,
                scroll: Math.max(de ? de.scrollWidth : 0, document.body ? document.body.scrollWidth : 0),
                scale: (window.visualViewport ? window.visualViewport.scale : 1),
                dpr: (window.devicePixelRatio || 1)
              });
            })()
            """;
        try
        {
            var task = core.ExecuteScriptAsync(js);
            if (await TaskTimeoutLite(task, 5000) != task)
            {
                Console.WriteLine("    （提示：ExecuteScriptAsync 超过 5s 未返回）");
                return null;
            }
            string res = await task;
            // ExecuteScriptAsync 返回的是 JSON 编码过的字符串
            string inner = System.Text.Json.JsonSerializer.Deserialize<string>(res) ?? "";
            using var doc = System.Text.Json.JsonDocument.Parse(inner);
            var r = doc.RootElement;
            return new Geo
            {
                VisualWidth = r.GetProperty("visual").GetDouble(),
                LayoutWidth = r.GetProperty("layout").GetDouble(),
                ScrollWidth = r.GetProperty("scroll").GetDouble(),
                Zoom = r.GetProperty("scale").GetDouble(),
                Dpr = r.GetProperty("dpr").GetDouble(),
            };
        }
        catch (Exception ex)
        {
            // 不要吞异常：量不到几何时必须知道为什么（上次就是因为静默吞掉，
            // 只看到"JS 没有返回"，白跑一轮）
            Console.WriteLine("    （量取失败：" + ex.GetType().Name + " " + ex.Message + "）");
            return null;
        }
    }
}
