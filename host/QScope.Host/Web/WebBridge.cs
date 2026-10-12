using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace QScope.Host.Web;

/// <summary>
/// 网页模式的浏览器通信桥。
/// 封装 WebView2 生命周期：独立用户数据目录（与用户 Edge 完全隔离、不弹外部窗口）、
/// 工程目录虚拟域名映射（免自建 HTTP 服务器）、探测脚本注入、树拉取与事件推送。
/// 网页探测的全部浏览器交互经由本桥，WebStudioWindow 不直接触碰 WebView2 API。
/// </summary>
public class WebBridge
{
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
    public event Action? OnPageReady;               // 页面导航完成，可拉树

    public bool IsInitialized => _initialized;
    public string Workdir => _workdir;

    /// <summary>入口候选：与 PyQt 模式「选含 main.py 的工程」的体验对称。</summary>
    public static readonly string[] EntryCandidates =
        { "index.html", "default.html", "home.html", "main.html" };

    public static string? FindEntry(string workdir)
        => EntryCandidates.Select(e => Path.Combine(workdir, e)).FirstOrDefault(File.Exists);

    /// <summary>读取打包进程序集的注入脚本（Resource Include）。</summary>
    public static string LoadProbeScript()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Web/inject/probe.js");
            using var stream = System.Windows.Application.GetResourceStream(uri)?.Stream;
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
        }
        catch { /* 落到散文件兜底 */ }
        var fallback = Path.Combine(AppContext.BaseDirectory, "Web", "inject", "probe.js");
        if (File.Exists(fallback)) return File.ReadAllText(fallback);
        throw new FileNotFoundException("probe.js 未找到（资源与输出目录均不存在）");
    }

    /// <summary>
    /// 初始化浏览器并打开工程。首次调用完成 WebView2 初始化；
    /// 再次调用仅更新虚拟域名映射并重新导航（复用同一实例）。
    /// </summary>
    public async Task OpenProjectAsync(Microsoft.Web.WebView2.Wpf.WebView2 webView, string workdir)
    {
        _workdir = workdir ?? throw new ArgumentNullException(nameof(workdir));
        _webView = webView ?? throw new ArgumentNullException(nameof(webView));

        if (!_initialized)
        {
            // 独立用户数据目录：与用户自己的 Edge 配置（Cookie/插件/历史）彻底隔离
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "webview");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir);
            await webView.EnsureCoreWebView2Async(env);
            var cv = webView.CoreWebView2;

            cv.SetVirtualHostNameToFolderMapping(
                VirtualHost, workdir, CoreWebView2HostResourceAccessKind.Allow);
            cv.WebMessageReceived += OnWebMessage;
            cv.NavigationCompleted += OnNavigationCompleted;
            cv.NewWindowRequested += OnNewWindowRequested;   // 禁止页面弹出新窗口
            await cv.AddScriptToExecuteOnDocumentCreatedAsync(LoadProbeScript());
            _initialized = true;
            OnLog?.Invoke("内嵌浏览器已就绪（独立数据目录，与用户浏览器隔离）");
        }
        else
        {
            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                VirtualHost, workdir, CoreWebView2HostResourceAccessKind.Allow);
        }

        var entry = FindEntry(workdir);
        if (entry == null)
        {
            OnLog?.Invoke($"工程内未找到入口文件（{string.Join(" / ", EntryCandidates)}）");
            return;
        }
        var relative = Path.GetRelativePath(workdir, entry).Replace('\\', '/');
        OnLog?.Invoke($"打开工程：{workdir}");
        OnLog?.Invoke($"入口：{relative}");
        _webView.CoreWebView2.Navigate($"https://{VirtualHost}/{relative}");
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
            OnLog?.Invoke($"页面加载失败：{e.WebErrorStatus}");
        OnPageReady?.Invoke();
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // 网页模式铁律：绝不弹出外部窗口（target=_blank 一律拦截），避免"乱套"
        e.Handled = true;
        OnLog?.Invoke("已拦截页面弹窗请求");
    }
}
