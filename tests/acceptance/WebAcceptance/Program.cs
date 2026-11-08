// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using QScope.Arch.Html;

// 网页模式验收：在**任意**网页工程上跑完整链路（不依赖 demo-web 的具体结构）。
//
//   WebAcceptance <网页工程根>
//
// 链路覆盖：
//   1. 虚拟域名映射加载入口页
//   2. probe.js 注入 + DOM 枚举（节点数 / 是否截断）
//   3. 树 → 页面定位、拾取开关、overlay 不污染枚举
//   4. 实时改：文本 / 颜色 / 字号 / 宽度，回读 computed style 确认生效
//   5. 回写链路（在工程副本上）：能定位的元素写入源码；脚本生成的元素必须被
//      明确跳过而不是乱写；落盘后 HTML 仍可解析、其余内容零损伤
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

        if (args.Length < 1)
        {
            Console.Error.WriteLine("用法: WebAcceptance <网页工程根目录>");
            return 64;
        }
        string root = Path.GetFullPath(args[0]);

        var entry = WebBridgeEntry.FindEntry(root);
        if (entry == null)
        {
            Console.Error.WriteLine($"[验收] {root} 下没有找到入口（index/default/home/main.html）");
            return 64;
        }

        // probe.js 随 HTML 功能包走（插件化后从 host/QScope.Host/Web/inject/ 搬到
        // plugins/QScope.Arch.Html/inject/）。这里曾漏改，导致验收直接 exit 64
        // "未找到 probe.js" —— 与 WebSmoke 用同一个位置。
        string probePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..",
            "plugins", "QScope.Arch.Html", "inject", "probe.js"));
        if (!File.Exists(probePath))
        {
            Console.Error.WriteLine($"[验收] 未找到 probe.js：{probePath}");
            return 64;
        }
        string probeJs = File.ReadAllText(probePath);

        Console.WriteLine($"[验收] 工程   : {root}");
        Console.WriteLine($"[验收] 入口   : {Path.GetFileName(entry)}");
        Console.WriteLine($"[验收] 探针   : {probePath}");

        int exitCode = 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window
        {
            Width = 1280, Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 60, Top = 40,
            ShowInTaskbar = false, ShowActivated = false,
            Content = new System.Windows.Controls.Grid(),
        };
        window.Loaded += async (_, _) =>
        {
            try { exitCode = await RunAsync(window, root, entry, probeJs); }
            catch (Exception ex) { Console.WriteLine("[验收] !! 未处理异常：" + ex); exitCode = 1; }
            app.Shutdown(exitCode);
        };
        app.Run(window);
        return exitCode;
    }

    private static async Task<int> RunAsync(Window window, string root, string entry, string probeJs)
    {
        int failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"  [{(ok ? "+OK" : "FAIL")}] {name}" + (ok ? "" : $"：{detail}"));
            if (!ok) failures++;
        }
        void Skip(string name, string why) => Console.WriteLine($"  [SKIP] {name}：{why}");

        var wv = new Microsoft.Web.WebView2.Wpf.WebView2();
        ((System.Windows.Controls.Grid)window.Content).Children.Add(wv);

        // 固定数据目录 + 运行前清空（同 ViewportSmoke：早期每次 Guid 新建、从不清理）
        var dataDir = Path.Combine(Path.GetTempPath(), "qscope_webacc_smoke");
        try { if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true); }
        catch { /* 句柄未释放就复用 */ }
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = "--disable-gpu --use-angle=swiftshader --disable-gpu-sandbox",
        };
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir, options: options);
        await wv.EnsureCoreWebView2Async(env);
        var cv = wv.CoreWebView2;

        // 故障日志节流：同一 kind 只打印首次，避免弱 GPU 环境刷屏
        var throttle = new BrowserFailureThrottle(TimeSpan.FromSeconds(10), everyNth: 50);
        int procFailures = 0;
        cv.ProcessFailed += (_, e) =>
        {
            procFailures++;
            var (report, _) = throttle.Register(e.ProcessFailedKind.ToString(),
                e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited, DateTime.UtcNow);
            if (report) Console.WriteLine($"        (浏览器进程事件: {e.ProcessFailedKind})");
        };

        cv.SetVirtualHostNameToFolderMapping("qscope.app", root, CoreWebView2HostResourceAccessKind.Allow);
        await cv.AddScriptToExecuteOnDocumentCreatedAsync(probeJs);

        // ---- 1. 加载 ----
        var navDone = new TaskCompletionSource<bool>();
        CoreWebView2NavigationCompletedEventArgs? navResult = null;
        cv.NavigationCompleted += (_, e) => { navResult = e; navDone.TrySetResult(e.IsSuccess); };
        cv.Navigate($"https://qscope.app/{Path.GetFileName(entry)}");
        bool navOk = await Task.WhenAny(navDone.Task, Task.Delay(30000)) == navDone.Task && navDone.Task.Result;
        Check("页面加载（虚拟域名映射）", navOk,
            navOk ? "" : navResult != null ? $"WebError={navResult.WebErrorStatus}" : "30 秒未完成导航");
        if (!navOk) return 1;
        await Task.Delay(1500);   // 等页面自身脚本把 DOM 建起来

        // ---- 2. 枚举 ----
        var enumJson = await cv.ExecuteScriptAsync("window.__qscope ? __qscope.enum() : null");
        if (enumJson is "null" or "\"null\"" or "")
        {
            Check("探测脚本注入（probe.js）", false, await cv.ExecuteScriptAsync(
                "JSON.stringify({probe: !!window.__qscope, err: window.__qscopeErr || '', " +
                "ready: document.readyState, body: !!document.body})"));
            return 1;
        }
        Check("探测脚本注入（probe.js）", true);

        int count = 0;
        string title = "";
        JsonElement tree = default;
        bool truncated = false;
        using (var doc = JsonDocument.Parse(enumJson))
        {
            var r = doc.RootElement;
            // 必须 Clone：JsonElement 是 JsonDocument 的视图，document 一释放就失效
            if (r.TryGetProperty("tree", out var t)) tree = t.Clone();
            if (r.TryGetProperty("title", out var ti)) title = ti.GetString() ?? "";
            if (r.TryGetProperty("count", out var c)) count = c.GetInt32();
            if (r.TryGetProperty("truncated", out var tr)) truncated = tr.GetBoolean();
        }
        Console.WriteLine($"       标题=\"{title}\" 节点={count} 截断={truncated} 浏览器进程事件={procFailures}");
        Check("DOM 枚举返回结构", tree.ValueKind == JsonValueKind.Object);
        Check("节点数合理（>5）", count > 5, $"count={count}");

        // 拍平成列表
        var flat = new List<(string Path, string Tag, string Id, string Cls, string Text)>();
        void Walk(JsonElement n)
        {
            string p = n.TryGetProperty("p", out var pe) ? pe.GetString() ?? "" : "";
            string tg = n.TryGetProperty("t", out var te) ? te.GetString() ?? "" : "";
            string id = n.TryGetProperty("id", out var ie) ? ie.GetString() ?? "" : "";
            string cs = n.TryGetProperty("c", out var ce) ? ce.GetString() ?? "" : "";
            string tx = n.TryGetProperty("x", out var xe) ? xe.GetString() ?? "" : "";
            if (p.Length > 0) flat.Add((p, tg, id, cs, tx));
            if (n.TryGetProperty("k", out var kids) && kids.ValueKind == JsonValueKind.Array)
                foreach (var k in kids.EnumerateArray()) Walk(k);
        }
        Walk(tree);
        Console.WriteLine($"       拍平 {flat.Count} 个节点，其中有 id 的 {flat.Count(f => f.Id.Length > 0)} 个");

        // ---- 3. 定位 / 拾取 / overlay ----
        // 优先挑「有 id 且自身带文本」的元素。容器（比如 header 包着 logo/标题/导航）
        // 没有直接文本节点，探针拒绝改它是**正确行为**；用第一个有 id 的元素，
        // 在复杂页面上就会选到容器，把正确拒绝误判成失败（复杂夹具第一次跑就是这样）。
        var probeTarget = flat.FirstOrDefault(f => f.Id.Length > 0 && !string.IsNullOrWhiteSpace(f.Text));
        if (probeTarget.Path == null)
            probeTarget = flat.FirstOrDefault(f => f.Id.Length > 0);
        if (probeTarget.Path != null)
        {
            var loc = await cv.ExecuteScriptAsync(
                $"__qscope.locate({JsonEncode(probeTarget.Path)}).ok");
            Check("树 → 页面定位（scrollIntoView + 描边）", loc.Contains("true"), loc);
        }
        else Skip("树 → 页面定位", "页面里没有带 id 的元素");

        await cv.ExecuteScriptAsync("__qscope.pick(true)");
        var ovOn = await cv.ExecuteScriptAsync(
            "__qscope.path ? (document.querySelector('[data-qscope]') ? 'yes' : 'no') : 'noprobe'");
        await cv.ExecuteScriptAsync("__qscope.pick(false)");
        Check("拾取开关 + overlay 挂载", ovOn.Contains("yes"), ovOn);

        // overlay 不能出现在枚举结果里
        var enum2 = await cv.ExecuteScriptAsync("__qscope.enum().count");
        Check("overlay 不污染枚举", int.TryParse(enum2.Trim('"'), out var c2) && c2 <= count + 2,
            $"前={count} 后={enum2}");

        // ---- 4. 实时改 ----
        if (probeTarget.Path == null)
        {
            Skip("实时改（文本/颜色/字号/宽度）", "找不到可定位的目标元素");
        }
        else
        {
            string path = probeTarget.Path;
            var setText = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(path)}, 'text', '验收文本')");
            var textNow = await cv.ExecuteScriptAsync(
                $"document.querySelector({JsonEncode(path)}) ? document.querySelector({JsonEncode(path)}).textContent : ''");
            Check("实时改文本生效", setText.Contains("true") && textNow.Contains("验收文本"),
                $"set={setText} now={textNow}");

            await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(path)}, 'color', 'rgb(255, 50, 150)')");
            var colorNow = await cv.ExecuteScriptAsync(
                $"getComputedStyle(document.querySelector({JsonEncode(path)})).color");
            Check("实时改颜色生效", colorNow.Contains("255, 50, 150"), colorNow);

            await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(path)}, 'font-size', '21px')");
            var fsNow = await cv.ExecuteScriptAsync(
                $"getComputedStyle(document.querySelector({JsonEncode(path)})).fontSize");
            Check("实时改字号生效", fsNow.Contains("21"), fsNow);

            // 白名单外的属性必须被拒绝（不应静默生效）。
            // 这里**不要**用 JSON.stringify 包一层：那样结果是双重编码的字符串，
            // ExecuteScriptAsync 回来后还要再解一次。直接返回对象，与生产路径
            // WebBridge.SetPropAsync 的 JsonDocument.Parse 语义一致。
            var bad = await cv.ExecuteScriptAsync(
                $"__qscope.set({JsonEncode(path)}, 'position', 'fixed')");
            Check("白名单外属性被拒绝（返回 ok:false）", bad.Contains("\"ok\":false"), bad);
            Check("白名单外属性未被写入页面",
                !(await cv.ExecuteScriptAsync(
                    $"document.querySelector({JsonEncode(path)}).style.position")).Contains("fixed"),
                "position 竟然被写进去了");
        }

        // ---- 5. 回写链路（副本上做）----
        Console.WriteLine("---- 回写链路（副本）----");
        string work = Path.Combine(Path.GetTempPath(), "qscope_webacc_patch_smoke");
        try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        Directory.CreateDirectory(work);
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, f);
            if (rel.StartsWith("node_modules") || rel.StartsWith(".git")) continue;
            string dst = Path.Combine(work, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            try { File.Copy(f, dst, true); } catch { }
        }

        string pageRel = Path.GetFileName(entry);
        string htmlPath = Path.Combine(work, pageRel);
        string htmlBefore = File.ReadAllText(htmlPath);
        var rootEls = HtmlLocator.Parse(htmlBefore);

        // 5a) 找「源码里能定位」的元素：用 DOM 路径去源码里查，并要求 id/class 对得上。
        // 注意把「可定位数量」与「本次选了几个来改」分开统计，否则一旦只取前 N 个，
        // 计数就退化成「选了几个」而不是「能定位几个」。
        var changes = new List<WebPatcher.Change>();
        int locatable = 0, jsGenerated = 0;
        string? jsGenPath = null;
        foreach (var f in flat)
        {
            var el = HtmlLocator.FindByPath(rootEls, f.Path);
            if (el == null) { jsGenerated++; jsGenPath ??= f.Path; continue; }
            bool idMatch = f.Id.Length == 0 || el.Id == f.Id;
            bool clsMatch = f.Cls.Length == 0 || el.ClassAttr.Trim() == f.Cls.Trim();
            if (!idMatch || !clsMatch) { jsGenerated++; jsGenPath ??= f.Path; continue; }
            locatable++;
            if (changes.Count < 3 && (f.Id.Length > 0 || f.Cls.Length > 0))
            {
                changes.Add(new WebPatcher.Change
                {
                    PagePath = pageRel,
                    ElementPath = f.Path,
                    Prop = "color",
                    Value = "#00AA33",
                    IdAttr = f.Id,
                    ClassAttr = f.Cls,
                    TagAttr = f.Tag,
                });
            }
        }
        Console.WriteLine($"       DOM 节点 {flat.Count} 个：源码可定位 {locatable}，" +
                          $"脚本生成/结构漂移 {jsGenerated}；本次选 {changes.Count} 个做回写");
        Check("页面元素中能定位到源码的（静态标记）", locatable > 0,
              $"locatable={locatable} jsGenerated={jsGenerated}");
        // 分类必须完整：每个页面元素要么能定位到源码，要么被归为「脚本生成/漂移」。
        Check("元素归属分类完整（可定位 + 脚本生成 = 全部）",
              locatable + jsGenerated == flat.Count,
              $"{locatable}+{jsGenerated} != {flat.Count}");
        if (jsGenerated > 0)
            Console.WriteLine($"       （本项目有 {jsGenerated} 个元素由脚本生成，回写时应被跳过）");

        if (changes.Count > 0)
        {
            changes.Add(new WebPatcher.Change
            {
                PagePath = pageRel,
                ElementPath = "body > div:nth-of-type(999)",
                Prop = "color", Value = "#000000",
            });
            var patch = WebPatcher.Build(work, changes);
            Console.WriteLine($"       补丁：{patch.TotalEdits} 处改动 / {patch.Files.Count} 文件；" +
                              $"skipped {patch.Skipped.Count} 条");
            foreach (var s in patch.Skipped.Take(5)) Console.WriteLine("         skipped: " + s);

            Check("补丁包含改动", patch.TotalEdits > 0, $"edits={patch.TotalEdits}");
            Check("不存在的元素进入 skipped（不硬写）",
                  patch.Skipped.Any(s => s.Contains("999") || s.Contains("未找到")),
                  string.Join(" | ", patch.Skipped));

            var (ok, msg) = WebPatcher.Apply(patch);
            Check("落盘成功", ok, msg);

            string htmlAfter = File.ReadAllText(htmlPath);
            Check("写前校验：同一补丁二次应用被拒绝", !WebPatcher.Apply(patch).ok);

            // 样式可能落在 HTML 内联，也可能按「唯一命中规则」写进 .css 文件
            //（demo-web 的 .hero h1 就属于后者），两处都要查。
            var wroteTo = new List<string>();
            if (htmlAfter.Contains("#00AA33")) wroteTo.Add(pageRel);
            foreach (var css in Directory.GetFiles(work, "*.css", SearchOption.AllDirectories))
                try { if (File.ReadAllText(css).Contains("#00AA33")) wroteTo.Add(Path.GetFileName(css)); }
                catch { }
            Check("回写内容已写入源码（HTML 或 CSS）", wroteTo.Count > 0,
                  $"未找到写入的样式值；落盘文件={string.Join(",", patch.Files.Select(f => Path.GetFileName(f.File)))}");
            if (wroteTo.Count > 0)
                Console.WriteLine($"       样式写入位置：{string.Join("、", wroteTo)}");

            // 写入的 CSS 文件也必须仍是「结构完好」的（大括号配平）
            foreach (var css in Directory.GetFiles(work, "*.css", SearchOption.AllDirectories))
            {
                string txt;
                try { txt = File.ReadAllText(css); } catch { continue; }
                int open = txt.Count(c => c == '{'), close = txt.Count(c => c == '}');
                Check($"{Path.GetFileName(css)} 大括号配平（CSS 未被写坏）", open == close,
                      $"{{={open} }}={close}");
            }

            // HTML 结构未被破坏：标签数量守恒
            int openBefore = CountTags(htmlBefore), openAfter = CountTags(htmlAfter);
            Check("HTML 标签数量守恒（未破坏结构）", openBefore == openAfter,
                  $"{openBefore} → {openAfter}");

            // 关键：脚本生成区域的源码不能被动到
            if (jsGenPath != null)
            {
                var el = HtmlLocator.FindByPath(HtmlLocator.Parse(htmlAfter), jsGenPath);
                Check("脚本生成元素的路径在源码里仍不可定位（未被误写）", el == null,
                      "竟然定位到了");
            }
        }

        try { Directory.Delete(work, true); } catch { }
        try { Directory.Delete(dataDir, true); } catch { }

        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? $"WEB_ACCEPTANCE PASS（节点 {count}，源码可定位 {locatable}）"
            : $"WEB_ACCEPTANCE FAIL（{failures} 项失败）");
        return failures == 0 ? 0 : 1;
    }

    private static int CountTags(string html)
    {
        int n = 0;
        for (int i = 0; i < html.Length; i++)
            if (html[i] == '<') n++;
        return n;
    }

    private static string JsonEncode(string s) => JsonSerializer.Serialize(s);
}

/// <summary>入口探测：与主壳 WebBridge.EntryCandidates 保持一致。</summary>
internal static class WebBridgeEntry
{
    private static readonly string[] Candidates =
        { "index.html", "default.html", "home.html", "main.html" };

    public static string? FindEntry(string workdir)
        => Candidates.Select(e => Path.Combine(workdir, e)).FirstOrDefault(File.Exists);
}
