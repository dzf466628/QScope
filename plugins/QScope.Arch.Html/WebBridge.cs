// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using QScope.Arch.Html;

namespace QScope.Arch.Html;

/// <summary>
/// 网页模式的浏览器通信桥。
/// 封装 WebView2 生命周期：独立用户数据目录（与用户 Edge 完全隔离、不弹外部窗口）、
/// 工程目录虚拟域名映射（免自建 HTTP 服务器）、探测脚本注入、树拉取与事件推送。
/// 网页探测的全部浏览器交互经由本桥，WebStudioWindow 不直接触碰 WebView2 API。
/// </summary>
public class WebBridge
{
    /// <summary>
    /// 第一次碰这个类型时补上 native 探测路径：WebView2 的 loader 只随包走，
    /// 不补就会在 CreateAsync 里 DllNotFoundException（详见 NativePathBootstrap）。
    /// </summary>
    static WebBridge() => NativePathBootstrap.Ensure();

    private const string VirtualHost = "qscope.app";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private Microsoft.Web.WebView2.Wpf.WebView2? _webView;
    private string _workdir = "";
    private bool _initialized;

    public event Action<string>? OnLog;
    public event Action<string>? OnPicked;          // 拾取到元素的 CSS 路径
    public event Action<bool>? OnPickStateChanged;  // 页面侧拾取开关确认（含 ESC 退出）
    public event Action? OnPageReady;               // 页面导航成功，可拉树
    public event Action<string>? OnPageFailed;
    public event Action<string, bool>? OnBrowserFailed; // 浏览器进程故障（描述, 是否致命）

    public bool IsInitialized => _initialized;
    public string Workdir => _workdir;

    /// <summary>入口候选：与 PyQt 模式「选含 main.py 的工程」的体验对称。
    /// 定义在 EntryProbe 里，工程库那边也要用同一份，避免两处候选列表走偏。</summary>
    public static readonly string[] EntryCandidates = EntryProbe.WebEntries;

    public static string? FindEntry(string workdir)
        => EntryCandidates.Select(e => Path.Combine(workdir, e)).FirstOrDefault(File.Exists);

    /// <summary>只返回入口文件名（工程记录里存这个，比绝对路径更耐搬移）。</summary>
    public static string? FindEntryName(string workdir)
        => EntryProbe.FindWebEntry(workdir);

    /// <summary>
    /// 前置检测 WebView2 运行时是否存在。缺失时抛出带安装指引的异常，
    /// 避免 EnsureCoreWebView2Async 抛出无指引的底层错误（COMException）。
    /// </summary>
    private static void EnsureRuntimeAvailable()
    {
        string? version = null;
        try
        {
            version = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch { /* 探测失败按缺失处理 */ }
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidOperationException(
                "未检测到 Microsoft WebView2 Runtime，内嵌浏览器无法启动。" +
                "\n请下载安装：https://developer.microsoft.com/microsoft-edge/webview2/" +
                "\n（Windows 10/11 多数已内置，安装后重启本工具即可）");
        }
    }

    /// <summary>
    /// 读取注入脚本。
    ///
    /// 优先级：① 本程序集的嵌入资源（功能包自带，删包即删脚本）；
    /// ② 输出目录的散文件（开发期替换脚本不用重编译）；③ 旧的 Web/inject 布局（兼容）。
    /// 不再走 `pack://application` —— 那是主壳的资源 URI，功能包独立加载后不再成立。
    /// </summary>
    public static string LoadProbeScript()
    {
        const string resourceName = "QScope.Arch.Html.inject.probe.js";
        try
        {
            using var stream = typeof(WebBridge).Assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
        catch { /* 落到散文件兜底 */ }

        foreach (var rel in new[]
                 {
                     Path.Combine("inject", "probe.js"),
                     Path.Combine("Web", "inject", "probe.js"),
                 })
        {
            var fallback = Path.Combine(AppContext.BaseDirectory, rel);
            if (File.Exists(fallback)) return File.ReadAllText(fallback);
        }
        throw new FileNotFoundException(
            "probe.js 未找到（嵌入资源与输出目录均不存在）");
    }

    /// <summary>
    /// 初始化浏览器并打开工程。首次调用完成 WebView2 初始化；
    /// 再次调用仅更新虚拟域名映射并重新导航（复用同一实例）。
    /// </summary>
    public async Task<bool> OpenProjectAsync(Microsoft.Web.WebView2.Wpf.WebView2 webView, string workdir, string? entryHint = null)
    {
        _workdir = workdir ?? throw new ArgumentNullException(nameof(workdir));
        await EnsureInitializedAsync(webView);

        _webView!.CoreWebView2.SetVirtualHostNameToFolderMapping(
            VirtualHost, workdir, CoreWebView2HostResourceAccessKind.Allow);

        // entryHint 是框架自己解析出的入口（Electron 的 renderer/index.html、Tauri 的
        // dist/index.html）。以前这里只查根目录四个候选，把 hint 丢掉，导致这类工程
        // 打开空白却显示「已打开」。
        var entry = ResolveEntry(workdir, entryHint);
        if (entry == null)
        {
            OnLog?.Invoke($"工程内未找到入口文件（{string.Join(" / ", EntryCandidates)}）"
                + (string.IsNullOrEmpty(entryHint) ? "" : $"；框架入口 {entryHint} 也不存在"));
            return false;
        }
        var relative = Path.GetRelativePath(workdir, entry).Replace('\\', '/');
        OnLog?.Invoke($"打开工程：{workdir}");
        OnLog?.Invoke($"入口：{relative}");
        _webView.CoreWebView2.Navigate($"https://{VirtualHost}/{relative}");
        return true;
    }

    /// <summary>优先用框架给的入口（必须落在工程目录内），否则退回根目录候选。</summary>
    private static string? ResolveEntry(string workdir, string? hint)
    {
        if (!string.IsNullOrWhiteSpace(hint)
            && !hint!.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string root = Path.GetFullPath(workdir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                              + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(workdir, hint.Replace('/', Path.DirectorySeparatorChar)));
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                    return full;
            }
            catch { /* 非法路径：退回候选清单 */ }
        }
        return FindEntry(workdir);
    }

    /// <summary>
    /// 按网址打开（dev server / 远程页面）。**不做目录映射**，页面来自 HTTP，
    /// 与磁盘上的源码没有对应关系，所以这种会话只做"看 + 实时改"，不回写。
    ///
    /// 存在的理由：Vite / Next 这类工程的源码要经 dev server 转译才有意义，
    /// 用文件协议打开连样式和脚本都可能加载不出来——而它们才是现在的主流。
    /// </summary>
    public async Task OpenUrlAsync(Microsoft.Web.WebView2.Wpf.WebView2 webView, string url)
    {
        _workdir = "";
        await EnsureInitializedAsync(webView);
        OnLog?.Invoke($"打开网址（只读会话）：{url}");
        _webView!.CoreWebView2.Navigate(url);
    }

    /// <summary>首次初始化：环境、独立数据目录、事件挂接、探测脚本注入。</summary>
    private async Task EnsureInitializedAsync(Microsoft.Web.WebView2.Wpf.WebView2 webView)
    {
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));
        if (_initialized) return;

        // 前置检测：运行时缺失时给出可操作的安装指引，而不是底层 COM 异常
        EnsureRuntimeAvailable();
        // 独立用户数据目录：与用户自己的 Edge 配置（Cookie/插件/历史）彻底隔离。
        // 两个环境变量覆盖是给两类场景留的（不是测试专用后门）：
        //   QSCOPE_WEBVIEW_DATA —— 绿色版把配置随身携带，或把缓存放到别的盘；
        //   QSCOPE_WEBVIEW_ARGS —— 远程桌面/虚拟机里 GPU 进程会反复崩，
        //                          需要 --disable-gpu --use-angle=swiftshader 这类参数。
        var dataDir = Environment.GetEnvironmentVariable("QSCOPE_WEBVIEW_DATA");
        if (string.IsNullOrWhiteSpace(dataDir))
            dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "webview");
        Directory.CreateDirectory(dataDir);
        var browserArgs = Environment.GetEnvironmentVariable("QSCOPE_WEBVIEW_ARGS");
        var options = string.IsNullOrWhiteSpace(browserArgs)
            ? null
            : new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = browserArgs };
        var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir, options: options);
        await webView.EnsureCoreWebView2Async(env);
        var cv = webView.CoreWebView2;

        cv.WebMessageReceived += OnWebMessage;
        cv.NavigationCompleted += OnNavigationCompleted;
        cv.NewWindowRequested += OnNewWindowRequested;   // 禁止页面弹出新窗口
        // 浏览器进程级故障必须显式上报：否则崩溃后界面无任何反馈（空白面板）
        cv.ProcessFailed += (_, e) =>
        {
            bool fatal = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
            OnBrowserFailed?.Invoke(e.ProcessFailedKind.ToString(), fatal);
        };
        var probeJs = LoadProbeScript();
        await cv.AddScriptToExecuteOnDocumentCreatedAsync(probeJs);
        _initialized = true;
        OnLog?.Invoke($"内嵌浏览器已就绪（独立数据目录；探测脚本 {probeJs.Length} 字符）");
    }

    // ---------------- 树与命令 ----------------

    /// <summary>拉取整页 DOM 快照（probe.js enum()）。</summary>
    public async Task<WebDomSnapshot?> GetTreeAsync()
    {
        if (_webView?.CoreWebView2 == null) return null;
        try
        {
            var json = await _webView.CoreWebView2.ExecuteScriptAsync(
                "window.__qscope ? __qscope.enum() : null");
            if (string.IsNullOrEmpty(json) || json == "null") return null;
            return JsonSerializer.Deserialize<WebDomSnapshot>(json, JsonOpts);
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("拉取 DOM 树失败：" + ex.Message);
            return null;
        }
    }

    public Task SetPickAsync(bool on)
        => EvalAsync($"window.__qscope && __qscope.pick({(on ? "true" : "false")})");

    /// <summary>
    /// 整页截图，用作工程库首页的卡片缩略图。切离工程前调用。
    /// 与「元素预览」不同：这个是整页，不需要先选中元素。
    ///
    /// **必须带超时**：WebView2 的 CapturePreviewAsync 在浏览器进程出问题
    ///（崩溃、被外部结束、页面卡在加载）时可能一直不返回。这里是
    /// 「回工程库」流程的前置步骤，没有超时就会把整个回首页永久卡死 ——
    /// 窗口还在、界面还在，但点什么都没反应。
    /// </summary>
    public async Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 3000)
    {
        try
        {
            var core = _webView?.CoreWebView2;
            if (core == null) return false;

            // 超时路径下不销毁这个流：截图任务可能仍在后台写它，
            // 提前 Dispose 会让它在后台抛异常（而且没人观察）。
            var ms = new MemoryStream();
            var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            if (!await TaskTimeout.WaitAsync(capture, timeoutMs))
            {
                OnLog?.Invoke($"缩略图抓取超时（{timeoutMs} ms），跳过（不影响打开工程）");
                return false;
            }
            await capture;   // 让可能的异常走下面的 catch

            var bytes = ms.ToArray();
            if (bytes.Length == 0) return false;
            var tmp = outPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes);
            File.Move(tmp, outPath, true);
            return true;
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("缩略图抓取失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>重新加载当前页面（导航完成后会自动触发树刷新）。</summary>
    public void Reload()
    {
        try
        {
            _webView?.CoreWebView2?.Reload();
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("重新加载失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 卸载当前页面：导航到空白页，页面侧探测脚本随之销毁。
    /// 用于切离网页模式——只把 WebView2 移出可视树不够，旧页面仍在后台跑，
    /// 它推送的 ready/pick/pickstate 事件会继续驱动控制器（覆盖状态栏统计、
    /// 清空搜索框），并且渲染进程一直占着内存。
    /// </summary>
    public void ClosePage()
    {
        try
        {
            var core = _webView?.CoreWebView2;
            if (core == null) return;
            core.Navigate("about:blank");
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("卸载页面失败：" + ex.Message);
        }
    }

    /// <summary>树 → 页面定位：滚动到元素并短暂描边。</summary>
    public Task LocateAsync(string path)
        => EvalAsync($"window.__qscope && __qscope.locate({JsonEncode(path)})");

    /// <summary>实时修改元素（文本 / CSS 属性）。失败返回 false 并带日志。</summary>
    public async Task<bool> SetPropAsync(string path, string prop, string value)
    {
        var json = await EvalAsync(
            $"window.__qscope ? __qscope.set({JsonEncode(path)}, {JsonEncode(prop)}, {JsonEncode(value)}) : null");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("ok", out var ok))
            {
                if (ok.GetBoolean()) return true;
                var err = doc.RootElement.TryGetProperty("err", out var e) ? e.GetString() : "未知原因";
                OnLog?.Invoke($"修改失败：{err}");
                return false;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("修改结果解析失败：" + ex.Message);
        }
        return false;
    }

    /// <summary>
    /// 移除元素自身的某条内联声明（撤销用）。失败返回 false 并带日志。
    /// 只对探针 SETTABLE 里的属性开放，避免变成"随便删页面属性"的后门。
    /// </summary>
    public async Task<bool> UnsetPropAsync(string path, string prop)
    {
        var json = await EvalAsync(
            $"window.__qscope ? __qscope.unset({JsonEncode(path)}, {JsonEncode(prop)}) : null");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("ok", out var ok))
            {
                if (ok.GetBoolean()) return true;
                var err = doc.RootElement.TryGetProperty("err", out var e) ? e.GetString() : "未知原因";
                OnLog?.Invoke($"移除内联属性失败：{err}");
                return false;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("移除内联属性结果解析失败：" + ex.Message);
        }
        return false;
    }

    /// <summary>
    /// 设置元素的 HTML 属性（如 placeholder / alt / href）。失败返回 false 并带日志。
    /// 与 <see cref="SetPropAsync"/> 的区别：属性写进标签，回写时也要写进标签（见 WebPatcher）。
    /// </summary>
    public async Task<bool> SetAttrAsync(string path, string attr, string value)
    {
        var json = await EvalAsync(
            $"window.__qscope ? __qscope.setattr({JsonEncode(path)}, {JsonEncode(attr)}, {JsonEncode(value)}) : null");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("ok", out var ok))
            {
                if (ok.GetBoolean()) return true;
                var err = doc.RootElement.TryGetProperty("err", out var e) ? e.GetString() : "未知原因";
                OnLog?.Invoke($"设置属性失败：{err}");
                return false;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("设置属性结果解析失败：" + ex.Message);
        }
        return false;
    }

    /// <summary>执行页面内脚本，返回结果的 JSON 文本（异常时 "null"）。</summary>
    public async Task<string> EvalAsync(string js)
    {
        if (_webView?.CoreWebView2 == null) return "null";
        try
        {
            return await _webView.CoreWebView2.ExecuteScriptAsync(js);
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("脚本执行失败：" + ex.Message);
            return "null";
        }
    }

    /// <summary>
    /// 取元素文档坐标（含滚动偏移）的脚本，同时带回滚动量与视口尺寸
    /// （截取计划需要它们判断元素是否在视口内，见 ElementCapturePolicy）。
    ///
    /// **必须返回对象，不能返回 JSON.stringify 的字符串。** ExecuteScriptAsync 会把
    /// 返回值再序列化成 JSON：返回字符串时 C# 拿到的是「被引号包住、内部引号被转义」
    /// 的 JSON 文本，随后 GetProperty("x") 必然抛异常被 catch 吞掉 → 元素预览永远拿不到图，
    /// 界面上只剩一句「暂无预览」。这个坑曾让整条预览链路静默失效。
    /// </summary>
    public static string BuildElementRectScript(string cssPath) =>
        // 定位优先走 __qscope.resolve：它认识 shadow DOM / 同源 iframe 的 " >>> " 跨文档路径；
        // 探针还没就绪（罕见）时回退主文档 querySelector
        "(function(){var q=window.__qscope&&window.__qscope.resolve;" +
        "var el=q?q(" + JsonEncode(cssPath) + "):document.querySelector(" + JsonEncode(cssPath) + ");" +
        "if(!el)return null;var r=el.getBoundingClientRect();" +
        "return {x:r.x+window.scrollX,y:r.y+window.scrollY,w:r.width,h:r.height," +
        "sx:window.scrollX,sy:window.scrollY,vw:window.innerWidth,vh:window.innerHeight};})()";

    /// <summary>元素矩形（文档坐标）+ 页面滚动量 + 视口尺寸。</summary>
    public readonly record struct ElementRect(double X, double Y, double W, double H,
        double ScrollX, double ScrollY, double ViewW, double ViewH);

    /// <summary>
    /// 解析坐标脚本的返回值。兼容「返回对象」与「返回 JSON 字符串」两种形态，
    /// 并对 null / 非对象 / 非法 JSON 一律返回 null（调用方据此放弃截图）。
    /// 缺失 sx/sy/vw/vh（旧形态）时按「视口未知」处理，走 captureBeyondViewport 老路。
    /// </summary>
    public static ElementRect? TryParseElementRectEx(string? json)
    {
        if (string.IsNullOrEmpty(json) || json == "null") return null;

        // 形态 A：脚本返回了 JSON 字符串 —— ExecuteScriptAsync 会给出带转义的字符串
        string text = json;
        try
        {
            using (var probe = JsonDocument.Parse(json))
            {
                if (probe.RootElement.ValueKind == JsonValueKind.String)
                    text = probe.RootElement.GetString() ?? "";
            }
        }
        catch { return null; }
        if (string.IsNullOrEmpty(text) || text == "null") return null;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("x", out var jx) || !root.TryGetProperty("y", out var jy)
                || !root.TryGetProperty("w", out var jw) || !root.TryGetProperty("h", out var jh))
                return null;
            double sx = root.TryGetProperty("sx", out var jsx) ? jsx.GetDouble() : 0;
            double sy = root.TryGetProperty("sy", out var jsy) ? jsy.GetDouble() : 0;
            double vw = root.TryGetProperty("vw", out var jvw) ? jvw.GetDouble() : 0;
            double vh = root.TryGetProperty("vh", out var jvh) ? jvh.GetDouble() : 0;
            return new ElementRect(jx.GetDouble(), jy.GetDouble(), jw.GetDouble(), jh.GetDouble(),
                sx, sy, vw, vh);
        }
        catch { return null; }
    }

    /// <summary>
    /// 向后兼容旧测试与调用方：只读取元素矩形四元组。
    /// </summary>
    public static (double x, double y, double w, double h)? TryParseElementRect(string? json)
    {
        var r = TryParseElementRectEx(json);
        return r is { } x ? (x.X, x.Y, x.W, x.H) : null;
    }

    /// <summary>按可见交集/越界回退策略生成 CDP 截图参数（独立出来以便回归测试）。</summary>
    public static string BuildElementScreenshotParams(ElementRect r)
    {
        var plan = ElementCapturePolicy.BuildPlan(
            new ElementCapturePolicy.Rect(r.X, r.Y, r.W, r.H),
            r.ScrollX, r.ScrollY, r.ViewW, r.ViewH);
        var clip = plan.Clip;
        return JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = plan.FromSurface,
            captureBeyondViewport = plan.CaptureBeyondViewport,
            clip = new
            {
                x = clip.X,
                y = clip.Y,
                width = Math.Min(clip.W, 4000),
                height = Math.Min(clip.H, 4000),
                scale = 1,
            },
        });
    }

    /// <summary>
    /// 截取指定元素的当前渲染图像（PNG 字节）。元素不存在/过小/浏览器未就绪返回 null。
    ///
    /// 截取计划见 <see cref="ElementCapturePolicy"/>：元素在视口内（或部分在）时从
    /// **当前合成表面**截（fromSurface=true，不触发 Chromium 重光栅化，页面不闪、
    /// 可见表面也不会被截图顶掉——那条 captureBeyondViewport 老路在叠加了视口模拟
    /// (Emulation.setDeviceMetricsOverride) 时会让浏览器「只剩截到的元素」）；
    /// 元素完全在视口外时才退回老路，否则什么都截不到。
    /// </summary>
    public async Task<byte[]?> CaptureElementAsync(string cssPath)
        => (await CaptureElementExAsync(cssPath)).Bytes;

    /// <summary>
    /// 同 <see cref="CaptureElementAsync"/>，但额外报告「是否只截到了可见的一部分」
    /// （元素部分在视口外）。上层据此在预览标签上提示，免得用户以为页面坏了。
    /// </summary>
    public async Task<ElementShot> CaptureElementExAsync(string cssPath)
    {
        var cv = _webView?.CoreWebView2;
        if (cv == null) return default;
        try
        {
            // 1) 取元素矩形（文档坐标）+ 滚动量 + 视口尺寸
            var rectJson = await EvalAsync(BuildElementRectScript(cssPath));
            var rect = TryParseElementRectEx(rectJson);
            if (rect is not { } r) return default;
            if (r.W < 2 || r.H < 2) return default;

            // 2) 根据可见交集选取当前合成表面；完全在视口外时才退回越界捕获
            var plan = ElementCapturePolicy.BuildPlan(
                new ElementCapturePolicy.Rect(r.X, r.Y, r.W, r.H),
                r.ScrollX, r.ScrollY, r.ViewW, r.ViewH);
            bool partial = plan.FromSurface && plan.Clip.W < r.W - 0.01;
            string clipJson = BuildElementScreenshotParams(r);
            string result = await cv.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", clipJson);
            using var rdoc = JsonDocument.Parse(result);
            string b64 = rdoc.RootElement.GetProperty("data").GetString() ?? "";
            if (b64.Length == 0) return default;
            return new ElementShot(Convert.FromBase64String(b64), partial);
        }
        catch
        {
            return default;   // 截图失败不影响主流程（预览保持上一张/空）
        }
    }

    /// <summary>一次元素截图的结果。</summary>
    /// <param name="Bytes">PNG 字节；null 表示没截到。</param>
    /// <param name="Partial">true = 元素有一部分在视口外，图里只有可见部分。</param>
    public readonly record struct ElementShot(byte[]? Bytes, bool Partial);

    /// <summary>C# 字符串 → JS 字符串字面量（JSON 字符串编码，非 ASCII 自动转义）。</summary>
    private static string JsonEncode(string s) => JsonSerializer.Serialize(s ?? "");

    // ---------------- 事件 ----------------

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<WebEvent>(e.WebMessageAsJson, JsonOpts);
            if (evt == null) return;
            switch (evt.Type)
            {
                case "pick":
                    if (!string.IsNullOrEmpty(evt.Path)) OnPicked?.Invoke(evt.Path);
                    break;
                case "pickstate":
                    OnPickStateChanged?.Invoke(evt.On == true);
                    break;
                case "ready":
                    OnLog?.Invoke("探测脚本已注入，正在拉取页面结构…");
                    break;
                case "log":
                    OnLog?.Invoke("[page] " + evt.Message);
                    break;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke("页面消息解析失败：" + ex.Message);
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess)
        {
            string message = e.WebErrorStatus.ToString();
            OnLog?.Invoke($"页面加载失败：{message}");
            OnPageFailed?.Invoke(message);
            return;
        }
        OnPageReady?.Invoke();
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // 网页模式铁律：绝不弹出外部窗口（target=_blank 一律拦截），避免"乱套"
        e.Handled = true;
        OnLog?.Invoke("已拦截页面弹窗请求");
    }
}
