// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QScope.Arch.Html;

namespace QScope.Arch.Html;

/// <summary>
/// 网页模式控制器：非 UI 控件，复用主窗口的控件树 / 属性面板 / 底部状态栏，
/// 只额外驱动主窗口最右一列的内嵌浏览器（WebView2）。
/// 主窗口按工程类型路由按钮行为；本类只负责 DOM 树数据、属性面板渲染与源码回写。
/// </summary>
public class WebModeController : IWebModeController
{
    private readonly WebBridge _bridge = new();
    private readonly ObservableCollection<WebNode> _rootList = new();
    private WebNode? _selected;
    private bool _rendering;
    private bool _syncingFromPick;
    private bool _pickWanted;           // 拾取开关期望态（导航完成后重新下发）
    private string? _workdir;
    /// <summary>
    /// 按网址打开时非空（dev server / 远程页面）。这种会话**只读**：
    /// 页面能看、能实时改，但源码不在本地，所以一条改动都不记录、也不回写。
    /// </summary>
    private string? _url;
    private string? _pendingPickPath;
    // 待保存的改动（同页面同元素同属性取最新值），保存到源码成功后清空
    private readonly List<WebPatcher.Change> _changes = new();
    private string _currentPage = "index.html";
    // 浏览器进程故障日志节流器（同类故障按时间窗合并）
    private readonly BrowserFailureThrottle _failThrottle = new();

    /// <summary>
    /// React 19 产物行列 → JSX 源码行列的反解（按模块 URL 缓存映射表）。
    /// 换工程/换会话时整体重建（同 URL 的 dev server 可能是另一台/另一个工程）。
    /// </summary>
    private SourceMapResolver _reactResolver = new();

    private readonly IHostServices _host;
    private readonly Window _owner;
    private readonly System.Windows.Controls.TreeView _tree;
    private readonly ScrollViewer _propsScroll;
    private readonly StackPanel _propsPanel;
    // 浏览器由功能包自己创建：宿主只拿到 View 挂进布局，不再引用 WebView2 类型
    private readonly Microsoft.Web.WebView2.Wpf.WebView2 _browser = new()
    {
        DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x20, 0x20, 0x24),
    };

    private readonly System.Windows.Threading.DispatcherTimer _treeRefreshTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250),
    };

    // 元素预览截图使用 trailing debounce：连续输入/长按微调时不断后移，
    // 停手 250ms 后只截一次最终状态，避免每个 SET 都发 CDP 截图造成卡顿/闪烁。
    private readonly System.Windows.Threading.DispatcherTimer _previewRetryTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250),
    };
    private bool _previewPending;

    // 面板上每个输入框 → 它的属性键（"text"/"color"/"font-family"/"margin-top"…）。
    // 属性面板会在每次编辑提交后整体重建（树刷新 → PropsDirty → RenderProps），
    // 不记住焦点归属的话，重建会摧毁用户正在用的输入框：输入中途一停顿，
    // 回来就“打不进去”了。重建前后按这个表迁移焦点与光标。
    private readonly Dictionary<TextBox, string> _editorKeys = new();

    // ---------------- 对主窗口的事件接口 ----------------

    /// <summary>日志消息（主窗口写入日志区/状态栏）。</summary>
    public event Action<string>? Log;
    /// <summary>状态文字（主窗口状态点旁）。</summary>
    public event Action<string>? StateText;
    /// <summary>状态点颜色：true=正常（绿），false=异常。</summary>
    public event Action<bool>? StateOk;
    /// <summary>页面侧拾取开关变化（含 ESC 退出），主窗口同步开关 UI。</summary>
    public event Action<bool>? PickStateSync;
    /// <summary>未保存改动数变化（主窗口更新「保存修改」按钮文案）。</summary>
    public event Action? ChangesChanged;
    /// <summary>页面结构统计（标题 · 元素数），主窗口状态栏展示。</summary>
    public event Action<string>? StatsText;
    /// <summary>拾取目标被搜索过滤隐藏，请求主窗口清空搜索框。</summary>
    public event Action? SearchClearedByPick;
    /// <summary>内嵌浏览器进程致命故障（主窗口弹窗并复位按钮）。</summary>
    public event Action<string>? BrowserFatal;
    /// <summary>页面导航完成（主窗口用于重算视口缩放等布局相关状态）。</summary>
    public event Action? PageReady;
    /// <summary>选中元素的渲染截图（与 PyQt 模式的控件预览对称）。bytes=null 表示本次截图失败。</summary>
    /// <param name="partial">true = 元素有一部分在视口外，预览图只有可见部分。</param>
    public event Action<byte[]?, string, bool>? ElementPreview;

    /// <summary>浏览器控件：由宿主挂进右侧列，功能包负责它的生命周期。</summary>
    public FrameworkElement View => _browser;

    /// <summary>WebView2 内核是否就绪。</summary>
    public bool IsBrowserReady => _browser.CoreWebView2 != null;

    /// <summary>按视口预设缩放整幅预览；内核未就绪时忽略。</summary>
    public void SetZoom(double zoom)
    {
        try { _browser.ZoomFactor = zoom; } catch { /* 未就绪忽略 */ }
    }

    /// <summary>下发 CDP 设备模拟（宿主负责算参数，包负责调 CDP）。</summary>
    public async Task ApplyDeviceMetricsAsync(string json)
    {
        var core = _browser.CoreWebView2;
        if (core == null) return;
        await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", json);
    }

    /// <summary>网页模式是否已就绪（目录工程 或 网址会话）。按钮可用性用它判断。</summary>
    public bool IsActive => _workdir != null || _url != null;

    /// <summary>
    /// 这次会话能否把改动写回源码。只有「打开的是本地目录」才行；
    /// 按网址打开的会话里，页面和磁盘上的源码没有对应关系，写回就是瞎猜。
    /// </summary>
    /// <summary>映射目录（按网址打开时可选填）：非空 = dev server 会话可回写（OPT-052）。</summary>
    private string? _mappedDir;

    public bool CanRecordSourceChanges => (_workdir != null && _url == null) || _mappedDir != null;

    /// <summary>未保存的改动条数（更新前守门用：有改动就别让用户装完丢数据）。</summary>
    public int PendingChangeCount => _changes.Count;

    public int ChangesCount => _changes.Count;

    /// <summary>当前 DOM 树集合（主窗口切到网页模式时作为 Tree 的 ItemsSource）。</summary>
    public ObservableCollection<WebNode> RootList => _rootList;

    public WebModeController(IHostServices host, Window owner, System.Windows.Controls.TreeView tree,
        ScrollViewer propsScroll, StackPanel propsPanel)
    {
        _host = host;
        _owner = owner;
        _tree = tree;
        _propsScroll = propsScroll;
        _propsPanel = propsPanel;
        _treeRefreshTimer.Tick += async (_, _) =>
        {
            _treeRefreshTimer.Stop();
            // async void：异常若逃逸会变成调度器级未处理异常（弹全局错误框/崩宿主）
            try { await PullTreeAsync("set"); }
            catch (Exception ex) { Log?.Invoke("树刷新失败：" + ex.Message); }
        };

        // 修改过程采用 trailing debounce：每个 SET 都重置 250ms，停手后只补一张最终预览。
        _previewRetryTimer.Tick += async (_, _) =>
        {
            _previewRetryTimer.Stop();
            if (!_previewPending) return;
            _previewPending = false;
            try { await RefreshElementPreviewAsync(); }
            catch (Exception ex) { Log?.Invoke("元素预览刷新失败：" + ex.Message); }
        };

        _bridge.OnLog += msg => _owner.Dispatcher.Invoke(() => Log?.Invoke(msg));
        _bridge.OnPicked += path => _owner.Dispatcher.Invoke(() => SelectFromPick(path));
        _bridge.OnPickStateChanged += on => _owner.Dispatcher.Invoke(() => PickStateSync?.Invoke(on));
        _bridge.OnPageReady += () =>
        {
            // 已切离网页模式（Detach 后两者都为 null）：旧页面的导航完成事件
            // 不再驱动控制器，否则会把 PyQt 模式的状态栏/搜索框冲掉。
            if (!IsActive) return;
            PageReady?.Invoke();
            _owner.Dispatcher.InvokeAsync(async () =>
            {
                await PullTreeAsync("page");
                await ReplayHoverChangesAsync();
            });
        };
        _bridge.OnPageFailed += reason => _owner.Dispatcher.Invoke(() =>
        {
            if (!IsActive) return;
            _pickWanted = false;
            PickStateSync?.Invoke(false);
            StateOk?.Invoke(false);
            StateText?.Invoke("页面加载失败");
            Log?.Invoke("导航失败，未将页面标记为就绪：" + reason);
        });
        _bridge.OnBrowserFailed += (kind, fatal) => _owner.Dispatcher.Invoke(() =>
        {
            // 非致命故障（典型 UtilityProcessExited）在弱 GPU / 远程桌面环境会高频重复，
            // 逐条写日志会把日志区刷满。节流规则见 BrowserFailureThrottle。
            var (report, repeat) = _failThrottle.Register(kind, fatal, DateTime.UtcNow);
            if (report)
                Log?.Invoke(BrowserFailureThrottle.Format(kind, repeat));

            if (fatal)
            {
                StateOk?.Invoke(false);
                StateText?.Invoke("浏览器已崩溃");
                PickStateSync?.Invoke(false);
                BrowserFatal?.Invoke(kind);
            }
        });
    }

    /// <summary>整页截图，用作工程库首页的卡片缩略图。</summary>
    public Task<bool> CaptureThumbnailAsync(string outPath) => _bridge.CaptureThumbnailAsync(outPath);

    /// <summary>主窗口关闭时调用：停防抖计时器并释放内嵌浏览器进程。</summary>
    public void Shutdown()
    {
        _treeRefreshTimer.Stop();
        _previewRetryTimer.Stop();
        _previewPending = false;
        try { _browser.Dispose(); } catch { /* 忽略释放异常 */ }
    }

    /// <summary>
    /// 离开网页模式前的确认。有未保存改动时让用户显式选择去留，
    /// 返回 false 表示用户取消切换（不静默丢改动）。
    /// </summary>
    public bool ConfirmDetach()
    {
        if (_changes.Count == 0) return true;
        bool detach = _host.Confirm("QScope · 网页工程",
            $"当前网页工程有 {_changes.Count} 处未保存改动。\n" +
            "切换到其他工程会丢弃这些改动，源码不会被修改。\n\n" +
            "确定要放弃这些改动并切换吗？",
            okText: "放弃并切换", danger: true);
        return detach;
    }

    /// <summary>
    /// 切离网页模式：卸载页面、清空控制器状态并解除事件驱动。
    /// 只把 WebView2 移出可视树是不够的——旧页面仍在后台运行，其事件会继续
    /// 驱动本控制器（覆盖状态栏统计、清空搜索框），渲染进程也一直占内存。
    /// </summary>
    public void Detach()
    {
        _treeRefreshTimer.Stop();
        _previewRetryTimer.Stop();
        _previewPending = false;
        _bridge.ClosePage();
        _workdir = null;
        _url = null;
        _mappedDir = null;
        _pickWanted = false;
        _rootList.Clear();
        _selected = null;
        _pendingPickPath = null;
        _lastFilterKw = "";
        _lastShowHidden = false;
        _lastCategory = null;
        if (_changes.Count > 0)
            Log?.Invoke($"已丢弃 {_changes.Count} 处未保存改动（切换工程）");
        _changes.Clear();
        ClearUndo();   // 改动记录清空 → 撤销栈也一并作废
        ChangesChanged?.Invoke();
    }

    /// <summary>丢弃全部未保存改动（页面保持当前视觉状态，仅清空回写记录）。</summary>
    public void DiscardChanges()
    {
        if (_changes.Count == 0) return;
        int n = _changes.Count;
        _changes.Clear();
        ClearUndo();   // 改动记录清空 → 撤销栈也一并作废
        ChangesChanged?.Invoke();
        Log?.Invoke($"已丢弃 {n} 处未保存改动（页面显示不变，源码不会被修改）");
    }

    // ---------------- 工程打开（由 MainWindow 分型后调用） ----------------

    public async Task OpenProjectAsync(string folder, string? entryHint = null)
    {
        // 0) dev server 地址（Electron / Tauri dev 模式）：先接管。
        //    放在 React/Vue 判定之前——否则会被下面那条规则截走，去探 5173 之类的端口。
        if (!string.IsNullOrWhiteSpace(entryHint)
            && entryHint!.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            await OpenUrlAsync(entryHint.Trim(), folder);
            return;
        }

        // 1) 框架自己解析出的显式入口（Tauri dist/index.html、Electron renderer/index.html）
        //    优先用文件协议打开。Electron/Tauri + React 是最常见的组合，构建产物本来就是
        //    可直接运行的静态页面，不该被「React 必须走 dev server」这条规则拦住。
        bool explicitEntry = TryResolveExplicitEntry(folder, entryHint, out string relativeEntry);

        // React / Vue 工程识别：package.json 带 react/vue 依赖。这类工程用文件协议
        // 打开只会看到坏页面（JSX/SFC 没转译，浏览器不认识编译前的源码），正确姿势是
        // 映射会话——dev server 渲染 + 工程目录回写（React 行列反解 / Vue 模板特征匹配）。
        // dev server 已经在跑（常见端口）就自动接上；没跑给明确指导，不静默降级成坏页面。
        if (!explicitEntry && LooksLikeFrontendProject(folder))
        {
            // _reactResolver 在 OpenUrlAsync 里重置（唯一入口，不在这里重复做）
            var devUrl = await SourceMapResolver.ProbeDevServerAsync(folder, 5173, 5174, 3000, 3001, 4321, 8080);
            if (devUrl != null)
            {
                Log?.Invoke($"检测到 React / Vue 工程，dev server 在 {devUrl} —— 自动按映射会话打开（改动回写 {folder}）");
                await OpenUrlAsync(devUrl, folder);
                return;
            }
            _host.Warn("QScope · React / Vue 工程",
                "这个目录是 React / Vue 工程（package.json 里有 react 或 vue 依赖）。\n\n"
                + "它的源码必须经 dev server 转译才能运行，用文件协议直接打开是坏页面。\n\n"
                + "两条路：\n"
                + "1. 先在终端运行 npm run dev，再重新打开这个工程（会自动接上 dev server）；\n"
                + "2. 「工程 → 按网址打开」，填 dev server 地址（Vite 默认 http://localhost:5173），"
                + "并在「本地源码目录」里选这个目录——打开后就能改属性、保存回写源码。");
            return;
        }

        var entry = explicitEntry
            ? Path.Combine(folder, relativeEntry)
            : WebBridge.FindEntry(folder);
        if (entry == null)
        {
            _host.Warn("QScope · 网页工程",
                $"该文件夹内没有找到入口文件：\n{string.Join(" / ", WebBridge.EntryCandidates)}\n\n"
                + (entryHint != null ? $"（框架入口 {entryHint} 指向的文件不存在，可能还没构建）" : ""));
            return;
        }

        try
        {
            bool opened = await _bridge.OpenProjectAsync(_browser, folder, explicitEntry ? relativeEntry : null);
            if (!opened)
            {
                // 桥没导航成功时不能继续把状态写成「已打开」——那会让人以为页面只是白的
                _host.Warn("QScope · 网页工程",
                    $"入口文件没能打开：{relativeEntry}\n\n"
                    + "文件可能已被移动或删除；重新构建后再试一次。");
                StateOk?.Invoke(false);
                StateText?.Invoke("打开失败");
                return;
            }
            _workdir = folder;
            _mappedDir = null;   // 从映射会话切回目录工程：映射状态一并清掉
            _rootList.Clear();
            _selected = null;
            // 换工程必须清空上工程的改动记录：相对路径会在新工程目录下解析，
            // 否则会把 A 工程的改动写进 B 工程的同名文件（数据损坏级）
            _changes.Clear();
            ClearUndo();   // 改动记录清空 → 撤销栈也一并作废
            ChangesChanged?.Invoke();
            ClearProps("页面加载中…");
            StateOk?.Invoke(true);
            StateText?.Invoke("已打开");
        }
        catch (Exception ex)
        {
            StateOk?.Invoke(false);
            StateText?.Invoke("打开失败");
            _host.Error("QScope · 网页工程",
                "内嵌浏览器初始化失败。\n\n"
                + "请确认已安装 Microsoft WebView2 Runtime（多数 Windows 10/11 已内置）。",
                ex.Message);
            Log?.Invoke("打开失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 按网址打开（dev server / 远程页面）。**只读会话**：树、属性面板、实时改、拾取、
    /// 元素预览全都照常，唯独不记录源码改动、也不回写——页面是 HTTP 渲染出来的，
    /// 跟磁盘上哪个文件对应只能靠猜，猜错就是写坏别人的工程。
    ///
    /// 为什么要有这条路：Vite / Next 这类工程的源码必须经 dev server 转译才有意义，
    /// 用文件协议打开连样式和脚本都可能加载不出来。它们才是现在的主流工程形态。
    /// </summary>
    /// <summary>
    /// 目录是否是 React / Vue 工程：package.json 的 dependencies/devDependencies 里
    /// 有 react / react-dom / vue / vue3。Angular/Svelte 各有专属键不会误判；
    /// 解析失败（JSON 坏了/没这个文件）一律按"不是"，走原有静态网页路径。
    /// </summary>
    /// <summary>
    /// entryHint 是否指向工程内的显式入口（且不是根目录候选）。
    /// 根目录候选（index.html 等）不算：React/Vue 的源码壳仍是坏的，必须走 dev server。
    /// </summary>
    private static bool TryResolveExplicitEntry(string folder, string? hint, out string relative)
    {
        relative = "";
        if (string.IsNullOrWhiteSpace(hint)) return false;
        try
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(folder, hint!.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return false;
            string rel = Path.GetRelativePath(folder, full).Replace('\\', '/');
            // 根目录候选（index.html 等）不算显式入口：React/Vue 的源码壳仍然是坏的
            if (WebBridge.EntryCandidates.Any(c => string.Equals(c, rel, StringComparison.OrdinalIgnoreCase)))
                return false;
            relative = rel;
            return true;
        }
        catch { return false; }
    }

    private static bool LooksLikeFrontendProject(string folder)
    {
        try
        {
            var pkg = Path.Combine(folder, "package.json");
            if (!File.Exists(pkg)) return false;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pkg));
            foreach (var secName in new[] { "dependencies", "devDependencies" })
            {
                if (!doc.RootElement.TryGetProperty(secName, out var sec)) continue;
                if (sec.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                foreach (var dep in sec.EnumerateObject())
                {
                    if (dep.Name is "react" or "react-dom" or "vue" or "vue3") return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>按网址打开。<paramref name="localDir"/> 非空 = 映射会话（改动回写该目录）。</summary>
    public async Task<bool> OpenUrlAsync(string url, string? localDir = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        _reactResolver = new();   // 换会话：旧 dev server 的 sourcemap 缓存不可信（可能是另一个工程/另一台服务）
        try
        {
            await _bridge.OpenUrlAsync(_browser, url);
            _workdir = null;
            _url = url;
            // 映射目录：只在真实存在时生效，无效输入明确拒绝（静默吞掉会让用户以为能回写）
            if (!string.IsNullOrWhiteSpace(localDir) && Directory.Exists(localDir))
                _mappedDir = Path.GetFullPath(localDir);
            else
            {
                _mappedDir = null;
                if (!string.IsNullOrWhiteSpace(localDir))
                    Log?.Invoke("映射目录不存在，本次会话仍为只读：" + localDir);
            }
            _rootList.Clear();
            _selected = null;
            // 网址会话本来就不记录改动，这里再清一次，防止上一个目录工程的残留串过来
            _changes.Clear();
            ClearUndo();
            ChangesChanged?.Invoke();
            ClearProps("页面加载中…");
            StateOk?.Invoke(true);
            StateText?.Invoke(_mappedDir != null
                ? "已打开（映射会话：改动回写 " + _mappedDir + "）"
                : "已打开（只读会话：页面可改，源码不回写）");
            return true;
        }
        catch (Exception ex)
        {
            StateOk?.Invoke(false);
            StateText?.Invoke("打开失败");
            _host.Error("QScope · 打开网址",
                "内嵌浏览器初始化失败。\n\n"
                + "请确认已安装 Microsoft WebView2 Runtime（多数 Windows 10/11 已内置）。",
                ex.Message);
            Log?.Invoke("打开网址失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>当前选中的网页节点（主窗口「复制样式」用）。</summary>
    public WebNode? SelectedNode => _selected;

    IWebNode? IWebModeController.SelectedNode => _selected;
    System.Collections.IEnumerable IWebModeController.RootList => _rootList;

    /// <summary>
    /// 当前 DOM 树的节点总数（工程记录里的"规模"）。
    ///
    /// 放在控制器里而不是主窗口：主窗口一旦自己遍历 WebNode，就对网页节点类型
    /// 产生了编译期依赖，后面把 Web 拆成独立程序集时又得回来改一次。
    /// </summary>
    public int CountNodes()
    {
        int n = 0;
        void Walk(WebNode node)
        {
            n++;
            foreach (var k in node.Kids) Walk(k);
        }
        foreach (var r in _rootList) Walk(r);
        return n;
    }

    /// <summary>
    /// 让控制器尝试接管树选中项：是网页节点就选中并返回 true。
    ///
    /// 主窗口只传 object，不写 <c>is WebNode</c>——这样树控件的"选中 → 属性面板"
    /// 路由不必认识具体节点类型，HTML 功能包搬出去时这里零改动。
    /// </summary>
    public bool TrySelect(object? item)
    {
        if (item is not WebNode node) return false;
        SelectNode(node);
        return true;
    }

    /// <summary>
    /// 页面导航完成后，把本会话记录过的悬浮态（hover:）改动重新下发给探针。
    ///
    /// 为什么需要：:hover 的实时效果住在探针的内存记账表里，页面一刷新就没了；
    /// 而宿主的改动记录还在——不重放的话，用户会面对"页面上看不见、保存时却
    /// 会写进源码"的不一致。重放让三者（页面效果 / 面板回显 / 保存内容）重新对齐。
    ///
    /// 走 _bridge 直发而不是 ApplySet：改动已在 _changes 里，重放不能重复记录、
    /// 不能压撤销栈。失败（元素不存在、结构变了）静默跳过——记录保留，仍可保存。
    /// </summary>
    private async Task ReplayHoverChangesAsync()
    {
        var hoverChanges = _changes
            .Where(c => !c.IsAttribute && c.Prop.StartsWith("hover:", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (hoverChanges.Count == 0) return;
        int ok = 0;
        foreach (var c in hoverChanges)
        {
            try
            {
                if (await _bridge.SetPropAsync(c.ElementPath, c.Prop, c.Value)) ok++;
            }
            catch { /* 单条失败不影响其余重放 */ }
        }
        if (ok > 0)
        {
            Log?.Invoke($"已恢复 {ok}/{hoverChanges.Count} 条悬浮态改动（页面刷新会清掉预览，这里自动重放）");
            ScheduleTreeRefresh();
        }
    }

    /// <summary>
    /// 把一组样式套到当前选中的元素上（「粘贴样式」）。
    /// 走的是 ApplySet 同一条通道，所以每一项都会进改动记录 ——
    /// 网页模式下粘贴出来的样式一样能「保存修改」写回源码。
    /// </summary>
    public async Task<int> PasteStyleAsync(IReadOnlyList<KeyValuePair<string, string>> items)
    {
        var n = _selected;
        if (n == null || items.Count == 0) return 0;
        var identity = n.IdentityPath.ToList();
        int applied = 0;
        foreach (var kv in items)
        {
            try
            {
                await ApplySet(n.Path, n.IdAttr, n.ClassAttr, n.Tag, identity, kv.Key, kv.Value);
                applied++;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"粘贴样式失败（{kv.Key}）：{ex.Message}");
            }
        }
        return applied;
    }

    // ---------------- 刷新（由 MainWindow「重抓」按钮路由） ----------------
    /// <summary>重新加载页面。有未保存改动时先弹窗确认去留；返回是否真正执行了刷新。</summary>
    public bool ReloadPage()
    {
        if (!IsActive) return false;
        // 刷新会把页面恢复成源码状态：视觉上改动消失，但未保存改动记录仍在，
        // 此时点「保存」仍会把改动写进源码。必须让用户显式选择去留，防误写。
        if (_changes.Count > 0)
        {
            var choice = _host.Ask("QScope · 网页工程",
                $"页面即将刷新并恢复为源码中的状态。当前有 {_changes.Count} 处未保存改动：\n\n"
                + "「保留改动」—— 刷新后点「保存修改」仍会写回源码\n"
                + "「丢弃改动」—— 页面与源码保持一致",
                null,
                new AskOption("保留改动", AskResult.Yes, IsDefault: true),
                new AskOption("丢弃改动", AskResult.No),
                new AskOption("取消", AskResult.Cancel));
            if (choice == AskResult.Cancel) return false;
            if (choice == AskResult.No) DiscardChanges();
            else Log?.Invoke($"注意：已保留 {_changes.Count} 处改动记录，保存时将写入源码");
        }
        // 「刷新」= 重新加载页面（导航完成后自动重抓树），与用户直觉一致
        _bridge.Reload();
        Log?.Invoke("正在重新加载页面…");
        return true;
    }

    // ---------------- 拾取（由 MainWindow 拾取开关路由） ----------------

    public async void SetPick(bool on)
    {
        _pickWanted = on;
        if (on) Log?.Invoke("拾取模式：在页面里点击任意元素（点击会被拦截）");
        await _bridge.SetPickAsync(on);
    }

    // ---------------- 树拉取与合并 ----------------

    private async Task PullTreeAsync(string reason)
    {
        if (!IsActive) return;   // 已切离网页模式，忽略在途的拉取
        var snap = await _bridge.GetTreeAsync();
        if (snap?.Tree == null) return;
        if (!IsActive) return;   // await 期间被 Detach
        // 映射会话：URL 路径 → 映射目录内相对路径（index.html / style.css…）。
        // 工程会话保持原样（Page 本身就是相对工程的路径）。
        _currentPage = _mappedDir != null ? PagePathMapper.MapToSource(snap.Page) : snap.Page;

        // body 的直接子元素作为顶层（与 PyQt 模式的「顶层窗口列表」对称）
        var topLevel = snap.Tree.Children;
        WebTreeMerge.Merge(_rootList, topLevel);
        // 不在这里无条件展开顶层：那会把用户手动折叠的分支在每次 SET 后
        // 又弹开。新加入的顶层节点由 Merge 负责默认展开（见 WebTreeMerge）。

        // MCP：网页树也导出快照（同一个 tree.json，mode=web 区分；内部自判总开关）
        _host.ExportMcpSnapshot(snap.Tree, snap.Page ?? "", snap.Title ?? "");

        StatsText?.Invoke($"{snap.Title}  ·  元素 {snap.Count}" + (snap.Truncated ? "（已截断）" : ""));
        if (snap.Truncated)
            Log?.Invoke("⚠ 页面元素超过枚举上限，树已截断到前 4000 个节点；搜索/定位可能不全，可按 id/class 精确拾取");

        // 恢复选中 / 拾取待定位（容器生成后）
        var restoreId = _selected?.Path;
        var pickId = _pendingPickPath;
        _ = _owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (restoreId != null)
            {
                var again = WebTreeMerge.FindById(_rootList, restoreId);
                if (again != null)
                {
                    _syncingFromPick = true;
                    SelectNodeInView(again);
                    _syncingFromPick = false;
                    if (again.PropsDirty) RenderProps(again);
                }
                else
                {
                    // 该元素已从 DOM 消失：不能只清控制器里的引用，面板也要一起清，
                    // 否则属性面板会一直显示一个不存在的元素（与树里「无选中」矛盾）。
                    _selected = null;
                    ClearProps("未选中元素");
                    ElementPreview?.Invoke(null, "", false);
                }
            }
            if (pickId != null)
            {
                var pn = WebTreeMerge.FindById(_rootList, pickId);
                if (pn != null)
                {
                    _pendingPickPath = null;
                    _syncingFromPick = true;
                    SelectNodeInView(pn);
                    _syncingFromPick = false;
                    if (pn.PropsDirty) RenderProps(pn);
                }
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        // 合并后维持搜索过滤（用最近一次关键字与隐藏开关，
        // 避免 SET 防抖刷新把搜索状态/隐藏过滤冲掉）
        ApplyFilter(_lastFilterKw, _lastShowHidden, _lastCategory);

        // 导航/重载后页面脚本已重新初始化（拾取被重置为关闭），
        // 若开关仍处于选中态，重新下发保持状态一致
        if (_pickWanted)
            await _bridge.SetPickAsync(true);
    }

    private void ScheduleTreeRefresh()
    {
        // SET 后的防抖刷新：连续编辑合并为一次拉取
        _treeRefreshTimer.Stop();
        _treeRefreshTimer.Start();
    }

    // ---------------- 选择与联动（主窗口 Tree_SelectedItemChanged 分叉调用） ----------------

    /// <summary>网页模式下树选中变化：渲染属性面板 + 页面滚动定位描边 + 元素预览截图。</summary>
    private int _previewSeq;   // 快速切换时丢弃过期截图（乱序保护）

    public async void SelectNode(WebNode node)
    {
        _previewRetryTimer.Stop();
        _previewPending = false;  // 手动切换元素后立即截新选中项，不保留旧编辑的待办
        _selected = node;
        try
        {
            RenderProps(node);
            if (!_syncingFromPick && IsActive)
                await _bridge.LocateAsync(node.Path); // 点树 → 页面滚动定位 + 描边
            await CaptureAndPublishPreviewAsync(node.Path);
        }
        catch (Exception ex)
        {
            // async void：异常若逃出去会变成全局未处理异常（弹错误框），这里兜住。
            Log?.Invoke("选中元素处理失败：" + ex.Message);
        }
    }

    /// <summary>截取选中元素并发布预览（序号守卫防乱序）。</summary>
    private async Task CaptureAndPublishPreviewAsync(string path)
    {
        int seq = ++_previewSeq;
        var shot = await _bridge.CaptureElementExAsync(path);
        if (seq == _previewSeq)
            ElementPreview?.Invoke(shot.Bytes, path, shot.Partial);
    }

    /// <summary>
    /// 清空网页模式的选中状态：属性面板回到空态、元素预览清掉。
    /// 树里选中被清空（元素已从 DOM 消失、重抓后失配）时必须走这里，
    /// 否则面板会继续显示一个已经不存在的元素。
    /// </summary>
    public void ClearSelection()
    {
        _selected = null;
        _pendingPickPath = null;
        _previewSeq++;                 // 让在途的截图结果作废，避免它把预览又填回来
        ClearProps("未选中元素");
        ElementPreview?.Invoke(null, "", false);
    }

    /// <summary>改动生效后刷新当前选中元素的预览图。</summary>
    private async Task RefreshElementPreviewAsync()
    {
        var sel = _selected;
        if (sel == null) return;
        await CaptureAndPublishPreviewAsync(sel.Path);
    }

    /// <summary>编辑时后移预览任务：停手后只截一次，避免连续修改造成预览闪烁。</summary>
    private void ScheduleElementPreviewRefresh()
    {
        if (_selected == null) return;
        _previewPending = true;
        _previewRetryTimer.Stop();
        _previewRetryTimer.Start();
    }

    private void SelectFromPick(string path)
    {
        if (!IsActive) return;   // 已切离网页模式
        Log?.Invoke("◀ 拾取元素：" + path);
        // 拾取目标可能被搜索过滤隐藏（Collapsed 的项没有容器，选不中）——先清过滤
        SearchClearedByPick?.Invoke();
        var node = WebTreeMerge.FindById(_rootList, path);
        if (node == null)
        {
            _pendingPickPath = path;
            Log?.Invoke("树中暂无该元素，刷新后自动定位");
            _ = PullTreeAsync("pick");
            return;
        }
        var p = node.Parent;
        while (p != null) { p.IsExpanded = true; p = p.Parent; }
        _syncingFromPick = true;
        _owner.Dispatcher.BeginInvoke(new Action(() =>
        {
            SelectNodeInView(node);
            _syncingFromPick = false;
        }), System.Windows.Threading.DispatcherPriority.Loaded);
        _selected = node;
        RenderProps(node);
    }

    private void SelectNodeInView(WebNode node)
    {
        var p = node.Parent;
        while (p != null) { p.IsExpanded = true; p = p.Parent; }
        _tree.UpdateLayout();
        if (TrySelectInView(node)) return;

        // 树开了虚拟化（Recycling + CanContentScroll），滚出视口的项没有容器，
        // 一次查找常常落空。这里强制布局后多试几次（每次布局都会多realize一层祖先）。
        // 用 Loaded 优先级而不是 Background：Background 比 Input 低，回调会拖到用户
        // 下一次点击之后才跑，反而把选中「抢」回旧节点。
        int attempt = 0;
        void Retry()
        {
            // 用户已经改选别的节点：放弃，不要抢回来
            if (_tree.SelectedItem is WebNode current && !ReferenceEquals(current, node)) return;
            _tree.UpdateLayout();
            if (TrySelectInView(node)) return;
            if (++attempt < 4)
                _owner.Dispatcher.BeginInvoke(new Action(Retry), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        _owner.Dispatcher.BeginInvoke(new Action(Retry), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool TrySelectInView(WebNode node)
    {
        var tvi = GetTreeViewItem(_tree, node);
        if (tvi == null) return false;
        tvi.IsSelected = true;
        tvi.BringIntoView();
        return true;
    }

    private static TreeViewItem? GetTreeViewItem(ItemsControl ic, WebNode target)
    {
        foreach (var item in ic.Items)
        {
            if (ic.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem tvi)
                continue;
            if (ReferenceEquals(item, target)) return tvi;
            bool was = tvi.IsExpanded;
            tvi.IsExpanded = true;
            tvi.UpdateLayout();
            var hit = GetTreeViewItem(tvi, target);
            if (hit != null) return hit;
            tvi.IsExpanded = was;
        }
        return null;
    }

    // ---------------- 过滤（关键字由主窗口搜索框传入） ----------------

    private string _lastFilterKw = "";   // 记住当前过滤词：树刷新（SET 防抖）时保持搜索状态
    private bool _lastShowHidden;        // 记住「显示隐藏元素」：同上，刷新后不能丢
    private ElementCategory? _lastCategory;   // 记住「只看某类别」：同上，刷新后不能丢

    /// <summary>
    /// 过滤 DOM 树：关键字匹配 + 是否显示隐藏元素。
    ///
    /// 隐藏元素（display:none / visibility:hidden / 0×0，probe.js 会算成 Visible=false）
    /// 在真实页面里往往成片存在（各种 Modal / Overlay），默认不显示才看得清结构 ——
    /// 这一点必须由这里实现：主窗口的 隐藏/内部 勾选框以前只走 PyQt 的过滤逻辑，
    /// 在网页模式下是「点了没反应」的死控件。
    /// </summary>
    public void ApplyFilter(string keyword, bool showHidden = false,
        ElementCategory? category = null)
    {
        _lastFilterKw = keyword?.Trim() ?? "";
        _lastShowHidden = showHidden;
        _lastCategory = category;
        // UIVisible 是普通属性，WPF 绑定不会自动感知变化；可见性翻转过的节点
        // 必须手动触发绑定刷新，否则输入搜索词后树不更新（要等下一次树刷新）
        // （判定本身见 WebTreeFilter，WebSmoke 直接链接它做回归）
        var changed = new List<WebNode>();
        WebTreeFilter.Apply(_rootList, _lastFilterKw, showHidden, changed, category);
        foreach (var n in changed) n.RaiseChanged();
    }

    // ---------------- 属性面板（复用主窗口 PropsPanel） ----------------

    /// <summary>按 CSS/元素身份路径在入口 HTML 里找回源码位置（行号）。</summary>
    private (string File, int Line)? LocateSource(WebNode n)
    {
        if (_url != null || string.IsNullOrEmpty(_workdir)) return null;
        try
        {
            string file = Path.Combine(_workdir, _currentPage);
            if (!File.Exists(file)) return null;
            string html = File.ReadAllText(file);
            int? line = HtmlLocator.FindLine(html, n.Path, n.IdentityPath);
            return line is { } l ? (file, l) : null;
        }
        catch { return null; }
    }


    private void RenderProps(WebNode n)
    {
        // 面板重建会销毁正在编辑的输入框（WPF 中点树时 SelectedItemChanged 先于
        // LostFocus 触发，失焦提交来不及执行）——重建前强制提交焦点编辑器
        FlushFocusedEditor();
        n.PropsDirty = false;

        // 记住当前焦点归属与光标位置：下面整块重建后原样恢复。
        // 否则每次编辑提交后的树刷新都会把用户正打字的输入框连同焦点一起销毁。
        string? focusedKey = null;
        int caret = 0;
        if (Keyboard.FocusedElement is TextBox ftb && _editorKeys.TryGetValue(ftb, out var k))
        {
            focusedKey = k;
            try { caret = ftb.SelectionStart; } catch { caret = 0; }
        }

        double savedOffset = _propsScroll.VerticalOffset;
        _rendering = true;
        _editorKeys.Clear();
        try
        {
            RenderPropsCore(n);
        }
        finally
        {
            _rendering = false;
        }

        if (focusedKey != null)
        {
            var again = _editorKeys.FirstOrDefault(p => p.Value == focusedKey).Key;
            if (again != null)
            {
                again.Focus();   // 焦点回到同一个属性上，用户可以继续打字
                try
                {
                    again.SelectionStart = Math.Min(caret, again.Text?.Length ?? 0);
                    again.SelectionLength = 0;
                }
                catch { /* 光标恢复失败不影响焦点归属 */ }
            }
        }

        if (savedOffset > 0.5)
        {
            _owner.Dispatcher.BeginInvoke(new Action(() =>
                _propsScroll.ScrollToVerticalOffset(savedOffset)),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>把当前焦点的编辑器立即提交（编辑器把 Commit 挂在 TextBox.Tag 上）。</summary>
    private void FlushFocusedEditor()
    {
        if (Keyboard.FocusedElement is TextBox ftb &&
            _propsPanel.IsAncestorOf(ftb) && ftb.Tag is Action flush)
        {
            try { flush(); } catch { /* 提交失败不阻塞面板重建 */ }
        }
    }

    private void RenderPropsCore(WebNode n)
    {
        _propsPanel.Children.Clear();

        // ---- 元素分类 → 段落（OPT-001）----
        // 段落顺序由 ElementProfile.SectionsFor 决定。
        //
        // **不变式：每一行编辑器都会被加进某个分组**——要么进它所属的段落分组，
        // 要么进最后的「全部属性（高级）」兜底段。分类只决定"摆在哪、要不要显眼"，
        // 绝不决定"能不能改"。这样"兜底承诺"由构造成立，不依赖逐条记得补。
        var facts = WebNodeFacts.Of(n);
        var sections = ElementProfile.SectionsFor(facts);
        bool Has(PanelSection s) => sections.Contains(s);
        // append:false —— 兜底段必须**排在最后**（见方法末尾的添加）。
        // 以前它在方法开头就被加进面板，于是出现在最上面，与「说明」里写的
        // "在下方「全部属性」里仍可修改"自相矛盾，也不符合"兜底段不该抢注意力"的设计。
        var advanced = NewCollapsibleGroup("全部属性（高级）", append: false);

        // 标识
        var idGroup = NewGroup("元素");
        AddRow(idGroup, "标签", n.Tag);
        AddRow(idGroup, "id", string.IsNullOrEmpty(n.IdAttr) ? "（无）" : n.IdAttr);
        // class 可编辑（走 ApplyAttr 通道）：静态工程回写 HTML class 属性，
        // React 工程回写 JSX 的 className（JsxPatcher）。React 元素上实时改
        // class 会被组件重渲染覆盖，持久生效要保存回写——React 段里有说明。
        AddRow(idGroup, "class", MakeAttrEditor(n, "class", n.ClassAttr));
        AddRow(idGroup, "CSS 路径", n.Path);
        AddRow(idGroup, "位置尺寸", n.RectText);
        AddRow(idGroup, "显示", n.Visible ? "可见" : "隐藏");
        // 表单/媒体状态（探针 stateOf 上报）。PyQt 侧一直在「状态」组里显示这些，
        // 网页侧以前一条都没有 —— 于是"按钮为什么点不动""这张图是不是破的"
        // 这类问题在网页模式里根本查不出来。
        if (n.State.Disabled) AddRow(idGroup, "可用性", "已禁用（点不动、也不参与表单提交）");
        if (n.State.ReadOnly) AddRow(idGroup, "只读", "是（能选中但不能改）");
        if (n.State.Checked.HasValue)
            AddRow(idGroup, "勾选", n.State.Checked.Value ? "已勾选" : "未勾选");
        if (!string.IsNullOrEmpty(n.State.Value)) AddRow(idGroup, "当前值", n.State.Value);
        if (!string.IsNullOrEmpty(n.State.Selected)) AddRow(idGroup, "选中项", n.State.Selected);
        if (n.State.Open.HasValue) AddRow(idGroup, "展开状态", n.State.Open.Value ? "已展开" : "已收起");
        if (!string.IsNullOrEmpty(n.State.Src)) AddRow(idGroup, "资源地址", n.State.Src);
        if (n.State.Broken) AddRow(idGroup, "图片", "加载失败（破图：有 src，却解码不出尺寸）");

        // 源码定位：本地静态页才可能定位；动态/压缩 HTML 给出明确解释，不假装有
        var srcGroup = NewCollapsibleGroup("源码定位");
        var srcLoc = LocateSource(n);
        if (srcLoc is { } loc)
        {
            AddRow(srcGroup, "创建位置", $"{loc.File}:{loc.Line}");
            var copySrc = new Button
            {
                Content = "复制路径", Style = (Style)Application.Current.FindResource("Btn"),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0),
            };
            string srcPath = loc.File;
            copySrc.Click += (_, _) => { try { Clipboard.SetText(srcPath); } catch { } };
            AddRow(srcGroup, "", copySrc);
        }
        else
        {
            AddRow(srcGroup, "创建位置", _url != null
                ? "未找到（通过网址打开，源码不在本地）"
                : "未找到（页面是动态生成/压缩 HTML，或元素不在入口文件里）");
        }

        // 文字与颜色（文本 / 字体 / 颜色 三段在网页侧合成一组）
        bool textish = Has(PanelSection.Text) || Has(PanelSection.Font) || Has(PanelSection.Color);
        var textGroup = textish ? NewGroup("文字与颜色（输入停顿即实时生效）") : advanced;
        // 可含文本的标签才给「文本」编辑器（IMG/BR/… 一律不给）
        if (Has(PanelSection.Text))
        {
            if (!string.IsNullOrEmpty(n.Text))
                AddRow(textGroup, "文本", MakeEditor(n, n.Text, "text"));
            else if (!string.IsNullOrEmpty(n.DescendantText))
            {
                // 文字写在子元素里（`<button><span>保存</span></button>` 是最常见的写法）。
                // setText 改的是**直接**文本节点，所以这段改不了 —— 这里只读展示，
                // 并写明来源，避免用户改完发现"文本没变"。
                AddRow(textGroup, "文本（来自子元素，只读）", new TextBlock
                {
                    Text = n.DescendantText,
                    Foreground = WhiteBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
        // 字体类行：进正文段或兜底段（同一份代码，只是目标分组不同）
        var fontTarget = Has(PanelSection.Font) ? textGroup : advanced;
        AddColorRow(fontTarget, n, "文字颜色", n.Style.Color, "color");
        AddColorRow(fontTarget, n, "背景颜色", n.Style.Background, "background-color");
        // 背景图：渐变是这块最常见的需求（渐变色块、半透明遮罩）。
        // url() 也能写，但图片路径不会自动改写 —— 只能按页面相对位置填，所以提示里说清楚。
        var bgImageBox = MakeEditor(n,
            string.Equals(n.Style.BackgroundImage, "none", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(n.Style.BackgroundImage)
                ? "" : n.Style.BackgroundImage,
            "background-image");
        bgImageBox.ToolTip = "填 linear-gradient(...) / url(图片路径) / none 清除。"
            + "图片路径按页面相对位置填，本工具不会改写它。";
        AddRow(fontTarget, "背景图", bgImageBox);
        AddRow(fontTarget, "字号", MakeNum(n, n.Style.FontSize > 0 ? ((int)n.Style.FontSize).ToString() : "", "font-size", min: 1, max: 300));
        AddRow(fontTarget, "字体", MakeFontBox(n, n.Style.FontFamily));
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal };
        styleRow.Children.Add(MakeCheck(n, "加粗", n.Style.Bold, "font-weight", "bold", "normal"));
        styleRow.Children.Add(MakeCheck(n, "斜体", n.Style.Italic, "font-style", "italic", "normal"));
        AddRow(fontTarget, "字形", styleRow);
        AddRow(fontTarget, "对齐", MakeAlignCombo(n, n.Style.TextAlign));

        // 盒模型：html/body 不给盒模型段（给了只会误导），但行仍要能改到 → 进兜底段
        var boxTarget = Has(PanelSection.BoxModel)
            ? NewGroup("盒模型与外观（px，▲▼ 微调 / 停顿即生效）")
            : advanced;
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        sizeRow.Children.Add(MakeNum(n, RectAt(n, 2) > 0 ? RectAt(n, 2).ToString() : "", "width", min: 0, max: 8000, width: 70));
        sizeRow.Children.Add(new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
        sizeRow.Children.Add(MakeNum(n, RectAt(n, 3) > 0 ? RectAt(n, 3).ToString() : "", "height", min: 0, max: 8000, width: 70));
        AddRow(boxTarget, "宽 × 高", sizeRow);
        AddFour(boxTarget, n, "外边距", "margin", n.Style);
        AddFour(boxTarget, n, "内边距", "padding", n.Style);
        AddRow(boxTarget, "圆角", MakeNum(n,
            n.Style.BorderRadius > 0 ? n.Style.BorderRadius.ToString("0.#") : "",
            "border-radius", min: 0, max: 500, width: 70));

        // ---- 边框 / 透明度 / 层级 / 指针（OPT-028 网页侧补齐）----
        // 这四项以前只读不到也改不了，而它们恰恰是"看一眼才有判断"的东西：
        // 半透明遮罩、被压住的弹层、点不动的按钮，光看颜色和字号看不出来。
        // CSS 的 border-width/style/color 是四边简写，所以这里就是「四边统一」。
        var borderRow = new StackPanel { Orientation = Orientation.Horizontal };
        borderRow.Children.Add(MakeNum(n,
            n.Style.BorderWidth > 0 ? n.Style.BorderWidth.ToString("0.#") : "",
            "border-width", min: 0, max: 50, width: 52));
        borderRow.Children.Add(new TextBlock
        {
            Text = " px ",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = DimBrush,
            FontSize = 11,
        });
        borderRow.Children.Add(MakeChoiceCombo(n, "border-style", "边框线型（四边统一）",
            labels: new[] { "无", "实线", "虚线", "点线", "双线" },
            values: new[] { "none", "solid", "dashed", "dotted", "double" },
            current: n.Style.BorderStyle));
        AddRow(boxTarget, "边框", borderRow);
        AddColorRow(boxTarget, n, "边框颜色", n.Style.BorderColor, "border-color");
        AddRow(boxTarget, "透明度", MakeChoiceCombo(n, "opacity",
            "整体透明度（0 = 全透明，1 = 不透明）",
            labels: new[] { "100%", "90%", "75%", "50%", "25%", "0%（全透明）" },
            values: new[] { "1", "0.9", "0.75", "0.5", "0.25", "0" },
            current: n.Style.Opacity.ToString("0.##")));
        AddRow(boxTarget, "层级 z-index", MakeNum(n, n.Style.ZIndex, "z-index",
            min: -99, max: 9999, unit: ""));
        AddRow(boxTarget, "鼠标指针", MakeChoiceCombo(n, "cursor", "鼠标悬停时的指针形状",
            labels: new[] { "默认", "手型（可点）", "文本", "移动", "禁止", "等待", "十字", "抓手" },
            values: new[] { "default", "pointer", "text", "move", "not-allowed", "wait", "crosshair", "grab" },
            current: n.Style.Cursor));

        // ---- 悬浮态（:hover）----
        // 内联 style 表达不了伪类，所以悬浮态是"改了立即生效（注入 <style>）+
        // 保存时写进 CSS 文件的 #id:hover 规则"两条路。折叠组是因为不是每个元素
        // 都要调它，但按钮/卡片这类高频对象值得一个明确的入口。
        var hoverGroup = NewCollapsibleGroup("悬浮态（:hover）——鼠标移上去的样子", append: true);
        AddColorRow(hoverGroup, n, "悬浮文字",
            n.Hover != null && n.Hover.TryGetValue("color", out var hfg) ? hfg : "",
            "hover:color");
        AddColorRow(hoverGroup, n, "悬浮背景",
            n.Hover != null && n.Hover.TryGetValue("background-color", out var hbg) ? hbg : "",
            "hover:background-color");

        // React 定位信息（有 fiber 的元素才有）：组件名 + 源码位置。
        // React 18 直出行号直接显示；React 19 是产物行号，反解是网络请求，
        // 放在面板渲染之后异步补——反解回来时面板可能已重建，用代际号丢弃过期更新。
        AddReactRows(n);

        // 说明
        var note = NewGroup("说明");
        AddRow(note, "修改方式", "所有修改立即在页面生效；源码回写在保存时统一进行。"
            + "数值可 ▲▼ 微调（长按连续）；字体可下拉选择或直接输入");
        // 「元素类别」这行的后半句取决于兜底段最后到底有没有内容，先留个可更新的引用
        var categoryLine = new TextBlock { Foreground = DimBrush, TextWrapping = TextWrapping.Wrap };
        AddRow(note, "元素类别", categoryLine);

        // ---- 类别专属段（OPT-001 第 3 步）----
        // 这些是**HTML 属性**而不是样式：placeholder / alt / href / target。
        // 走 ApplyAttr 通道（探针 setAttr + 回写进标签），与样式属性的 ApplySet 分开。
        AddCategoryAttrRows(n, advanced);

        // 兜底段：**只有真有属性落进来才显示**。
        //
        // 以前它无条件挂在最后，而像 <h1> 这种元素的每个属性都有固定归属，兜底段
        // 就是个空壳：标题能点、展开后一片空白——用户只会觉得"这个点不开"。
        // 空的兜底段没有存在价值（它本来是为了"够不到"的属性），不如不显示。
        bool hasAdvanced = advanced.Content is Panel { Children.Count: > 0 };
        categoryLine.Text = ElementProfile.CategoryLabel(ElementProfile.Dominant(facts))
            + (hasAdvanced
                ? "（段落按元素类型组织；本例没有固定归属的属性在下方「全部属性」里仍可修改）"
                : "（段落按元素类型组织；这个元素的属性都在上方段落里，没有需要兜底的）");
        if (hasAdvanced && advanced.Parent == null) _propsPanel.Children.Add(advanced);
    }

    private int _propsSeq;   // 面板渲染代际：React 源码位置异步反解回来时防过期更新

    /// <summary>属性面板里的 React 段：组件名与源码位置（面板渲染时调用，UI 线程）。</summary>
    private void AddReactRows(WebNode n)
    {
        var jx = n.Jsx;
        if (jx == null) return;
        if (string.IsNullOrEmpty(jx.ComponentName) && string.IsNullOrEmpty(jx.SourceFile) && string.IsNullOrEmpty(jx.ModuleUrl))
            return;
        var gb = NewGroup("React");
        if (!string.IsNullOrEmpty(jx.ComponentName)) AddRow(gb, "组件", jx.ComponentName);
        var posText = new TextBlock { Foreground = WhiteBrush, TextWrapping = TextWrapping.Wrap };
        AddRow(gb, "源码位置", posText);
        AddRow(gb, "说明", "本元素由 React 组件渲染：实时改动在组件重渲染时可能被还原，"
            + "保存回写 JSX 源码后才是持久的。");
        if (!string.IsNullOrEmpty(jx.SourceFile))
        {
            // React 18 及以下：fileName 就是源文件，行号即源码行号
            posText.Text = System.IO.Path.GetFileName(jx.SourceFile) + ":" + jx.Line;
            posText.ToolTip = jx.SourceFile;
        }
        else if (!string.IsNullOrEmpty(jx.ModuleUrl))
        {
            posText.Text = "反解中…（向 dev server 拉 sourcemap）";
            int seq = ++_propsSeq;
            _ = UpdateReactPosAsync(posText, jx, seq);
        }
    }

    private async Task UpdateReactPosAsync(TextBlock tb, WebJsxInfo jx, int seq)
    {
        try
        {
            var pos = await _reactResolver.ResolveAsync(jx.ModuleUrl!, jx.Line, jx.Col);
            if (seq != _propsSeq) return;   // 面板已重建：这个 TextBlock 已经不在面板里了
            if (pos != null)
            {
                jx.ResolvedFile = pos.File;
                jx.ResolvedLine = pos.Line;
                jx.ResolvedCol = pos.Col;
                tb.Text = System.IO.Path.GetFileName(pos.File) + ":" + pos.Line;
                tb.ToolTip = pos.File;
            }
            else
            {
                tb.Text = "无法反解（dev server sourcemap 拉取失败）——定位信息保存时会按 Skipped 处理";
            }
        }
        catch { /* 网络异常：保持"反解中"提示不变，不阻塞面板 */ }
    }

    /// <summary>属性名 → 是否走属性通道（而不是样式通道）。</summary>
    private static bool IsAttrProp(string prop)
        => prop is "placeholder" or "alt" or "href" or "target" or "title" or "name" or "class";

    /// <summary>
    /// 按元素类别补属性编辑器。放在主段落之后，避免打断既有顺序；
    /// 元素没有的属性（如普通 div 没有 placeholder）直接不出现。
    /// </summary>
    private void AddCategoryAttrRows(WebNode n, GroupBox advanced)
    {
        string tag = n.Tag.ToUpperInvariant();
        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string Attr(string k) => n.Attrs.TryGetValue(k, out var v) ? v : "";

        // 输入表单：占位符（input/textarea 才有意义）
        if (tag is "INPUT" or "TEXTAREA")
            AddRow(NewGroup("输入表单"), "占位符", MakeAttrEditor(n, "placeholder", Attr("placeholder")));

        // 图片媒体：alt 替代文本（img 才有）
        if (tag == "IMG")
            AddRow(NewGroup("图片与媒体"), "替代文本 alt", MakeAttrEditor(n, "alt", Attr("alt")));

        // 链接：href 与 target
        if (tag == "A")
        {
            var link = NewGroup("链接");
            AddRow(link, "地址 href", MakeAttrEditor(n, "href", Attr("href")));
            AddRow(link, "打开方式 target", MakeAttrEditor(n, "target", Attr("target")));
        }

        // 只读信息：input 的类型（不允许改——改类型会改变控件语义）
        if (tag == "INPUT" && !string.IsNullOrEmpty(n.InputType))
            AddRow(advanced, "type（只读）", n.InputType);
    }

    private TextBox MakeAttrEditor(WebNode n, string attr, string current)
    {
        var tb = MakeField(current);
        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string _original = tb.Text ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = tb.Text ?? "";
            if (v == _original) return;
            _ = ApplyAttr(elPath, idAttr, classAttr, tagAttr, identityPath, attr, v);
            _original = v;
        }
        // 停顿 300ms 自动提交（+ 回车立即 + 失焦兜底），与样式属性同一套节奏
        tb.Tag = DebouncedCommit.Bind(tb, () => !_rendering, Commit);
        _editorKeys[tb] = EditorKeys.Of(attr);   // 面板重建后按属性键恢复焦点/光标
        return tb;
    }

    /// <summary>属性改动的统一入口：先落页面，再记录（带 IsAttribute 标记供回写分流）。</summary>
    private async Task ApplyAttr(string elPath, string idAttr, string classAttr, string tagAttr,
        List<HtmlLocator.ElementIdentity> identityPath, string attr, string value)
    {
        if (!IsActive) return;
        // 网址会话（dev server）只改页面、不记录源码改动：页面来自 HTTP，
        // 跟磁盘上的哪个文件对应是猜的，不写。
        bool record = CanRecordSourceChanges;
        if (record && string.IsNullOrWhiteSpace(_currentPage))
        {
            Log?.Invoke("当前页面 URL 路径无法安全解码，已拒绝记录源码改动");
            return;
        }
        string page = _currentPage;
        var prev = ResolveUndo(elPath, attr);   // 属性旧值从快照的 at 里取
        bool ok = await _bridge.SetAttrAsync(elPath, attr, value);
        if (!ok) return;
        if (record)
        {
            var jsx = await ResolveJsxForRecordAsync(elPath);
            _changes.RemoveAll(c => c.PagePath == page && c.ElementPath == elPath && c.Prop == attr);
            _changes.Add(new WebPatcher.Change
            {
                PagePath = page,
                ElementPath = elPath,
                Prop = attr,
                Value = value,
                IdAttr = idAttr,
                ClassAttr = classAttr,
                TagAttr = tagAttr,
                HasIdentitySnapshot = true,
                IdentityPath = identityPath,
                IsAttribute = true,
                JsxResolvedFile = jsx?.File,
                JsxResolvedLine = jsx?.Line ?? 0,
                JsxResolvedCol = jsx?.Col ?? 0,
                ComponentName = jsx?.Component,
                JsxModuleUrl = jsx?.ModuleUrl,
                JsxKind = jsx?.Kind ?? "react",
            });
        }
        PushUndo(prev, elPath, attr, idAttr, classAttr, tagAttr, identityPath);
        ChangesChanged?.Invoke();
        ScheduleTreeRefresh();
        ScheduleElementPreviewRefresh();
    }

    /// <summary>
    /// 可折叠分组：默认收起，标题点击展开。用于「全部属性（高级）」兜底段——
    /// 它必须存在（保证没有属性被藏起来），但不该抢走正常段落的注意力。
    /// </summary>
    private GroupBox NewCollapsibleGroup(string header, bool expanded = false, bool append = true)
    {
        var body = new StackPanel();
        var toggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = (expanded ? "▾ " : "▸ ") + header,
            IsChecked = expanded,
            Foreground = WhiteBrush,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 0, 2, 0),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
        };
        void Sync()
        {
            toggle.Content = (toggle.IsChecked == true ? "▾ " : "▸ ") + header;
            body.Visibility = toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        toggle.Checked += (_, _) => Sync();
        toggle.Unchecked += (_, _) => Sync();
        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        var gb = new GroupBox
        {
            Header = toggle,
            Style = (Style)Application.Current.FindResource("GroupBoxStyle"),
            Content = body,
        };
        if (append) _propsPanel.Children.Add(gb);
        return gb;
    }

    private static int RectAt(WebNode n, int idx)
        => n.Rect is { Count: 4 } r && idx >= 0 && idx < 4 ? r[idx] : 0;

    private void AddFour(GroupBox gb, WebNode n, string label, string prefix, WebStyleInfo style)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        string[] suffixes = { "top", "right", "bottom", "left" };
        string[] marks = { " 上", " 右", " 下", " 左" };
        double[] current = prefix == "margin"
            ? new[] { style.MarginTop, style.MarginRight, style.MarginBottom, style.MarginLeft }
            : new[] { style.PaddingTop, style.PaddingRight, style.PaddingBottom, style.PaddingLeft };
        for (int i = 0; i < 4; i++)
        {
            string shown = current[i] > 0 ? current[i].ToString("0.##") : "";
            // 60 而不是 52：扣掉 18px 的 ▲▼ 按钮列后还能完整显示 4 位数
            // （2000 这类大边距值以前会被裁/出横向滚动条）
            row.Children.Add(MakeNum(n, shown, $"{prefix}-{suffixes[i]}", min: 0, max: 2000, width: 60));
            row.Children.Add(new TextBlock { Text = marks[i], VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush, FontSize = 11 });
        }
        AddRow(gb, label, row);
    }

    /// <summary>可包含文本的标签（与 HtmlLocator 的 void 集合保持一致）。</summary>
    private static bool CanHaveText(string tag) => tag.ToUpperInvariant() switch
    {
        "IMG" or "BR" or "HR" or "INPUT" or "AREA" or "BASE" or "COL" or "EMBED"
            or "LINK" or "META" or "PARAM" or "SOURCE" or "TRACK" or "WBR"
            or "IFRAME" or "CANVAS" or "VIDEO" or "AUDIO" or "OBJECT" or "SVG" => false,
        _ => true,
    };

    // ---------------- 编辑器工厂 ----------------

    private TextBox MakeField(string value)
    {
        return new TextBox
        {
            Text = value ?? "",
            Padding = new Thickness(4, 2, 4, 2),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            AcceptsReturn = false,
        };
    }

    /// <summary>
    /// 文本编辑器：输入停顿即实时提交（无需回车/失焦），回车立即提交，失焦兜底提交。
    /// 元素身份（CSS 路径/id/class）在创建时快照绑定——点击树会让面板重建，
    /// WPF 中 SelectedItemChanged 先于 LostFocus 触发，若提交时再读当前选中
    /// 会把改动落到新元素上；快照归属保证改动永远落在编辑的那一个元素。
    /// </summary>
    private TextBox MakeEditor(WebNode n, string value, string prop)
    {
        var tb = MakeField(value);
        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string original = tb.Text ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = tb.Text ?? "";
            if (v == original) return;
            original = v;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, v);
        }
        // 停顿 300ms 自动提交（+ 回车立即 + 失焦兜底），见 DebouncedCommit
        tb.Tag = DebouncedCommit.Bind(tb, () => !_rendering, Commit);
        _editorKeys[tb] = EditorKeys.Of(prop);   // 面板重建后按属性键恢复焦点/光标
        return tb;
    }

    /// <summary>
    /// 数值编辑器：输入框 + ▲▼ 微调按钮（类 PyQt 侧 MakeNumericEditor；
    /// RepeatButton 长按连续调整）。校验数字、夹取范围、补 CSS 单位（px）。
    /// 输入停顿即实时提交（能解析出数值才排定；半成品不打断输入）；
    /// 回车立即提交；失焦时非法值还原并提示。
    /// CSS 对 font-size/width/margin 等纯数字是无效值（浏览器静默忽略），
    /// 必须带单位；回写记录同样使用带单位的值，保证源码有效。
    /// </summary>
    private FrameworkElement MakeNum(WebNode n, string value, string prop,
        double min, double max, double width = 70, string unit = "px")
    {
        var grid = new Grid { Width = width, Height = 22 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

        var tb = MakeField(value);
        tb.ToolTip = string.IsNullOrEmpty(unit)
            ? $"数值范围 {min:0.##}–{max:0.##}（无单位），可用右侧 ▲▼ 微调（长按连续）"
            : $"数值范围 {min:0.##}–{max:0.##}（单位 {unit}），可用右侧 ▲▼ 微调（长按连续）";
        Grid.SetColumn(tb, 0);
        grid.Children.Add(tb);

        var btnGrid = new Grid();
        btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(btnGrid, 1);
        var btnUp = MakeStepButton("▲", new Thickness(0, 1, 1, 0));
        var btnDown = MakeStepButton("▼", new Thickness(0, 0, 1, 1));
        Grid.SetRow(btnUp, 0);
        Grid.SetRow(btnDown, 1);
        btnGrid.Children.Add(btnUp);
        btnGrid.Children.Add(btnDown);
        grid.Children.Add(btnGrid);

        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string original = tb.Text ?? "";

        // 微调连点合并：每次 ApplySet 都会让探针重抓树，连点会形成命令洪流；
        // 120ms 合并窗内只发最后一次值（本地显示立即跟随，语义不变）。
        var stepTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        string? pending = null;
        void SendPending()
        {
            if (pending == null) return;
            var pv = pending;
            pending = null;
            stepTimer.Stop();
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, pv);
        }
        stepTimer.Tick += (_, _) => SendPending();

        void Commit()
        {
            SendPending();   // 有待发的微调值时优先立即发出，保证「保存修改」不漏最后一次点击
            if (_rendering) return;
            string raw = tb.Text?.Trim() ?? "";
            if (raw == original) return;
            if (!NumericStep.IsNumber(raw))
            {
                // 只在回车/失焦显式提交时才还原；实时路径不会走到非法值
                // （注意：.NET Core 3.0+ 的 TryParse 认 "NaN"/"Infinity"，
                //   这两个值会顺着 SET 到探针才被拒、还会把 original 污染成 NaN，
                //   所以这里必须先挡掉）
                tb.Text = original;
                Log?.Invoke($"“{raw}”不是有效数值，已还原");
                return;
            }
            // CSS 数值一律按不变文化解析/输出：逗号小数区域（de-DE 等）下
            // double.Parse("12.5") 会读成 125，ToString("0.##") 会写出 "12,5"（非法 CSS）。
            double num = Math.Clamp(double.Parse(raw, System.Globalization.CultureInfo.InvariantCulture), min, max);
            string shown = num.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (tb.Text != shown) tb.Text = shown;  // 规范化回显（TextChanged 重触发后 original 已更新，无死循环）
            original = shown;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, shown + unit);
        }
        void Step(double delta)
        {
            if (_rendering) return;
            // Shift 加档：长按/点按都能以 10 为步长快速逼近目标值
            bool big = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            string shown = NumericStep.Next(tb.Text, big ? delta * 10 : delta, min, max);
            if (shown == tb.Text) return;   // 已在边界：不产生无效 SET
            tb.Text = shown;
            original = shown;
            pending = shown + unit;
            stepTimer.Stop();
            stepTimer.Start();
        }
        btnUp.Click += (_, _) => Step(1);
        btnDown.Click += (_, _) => Step(-1);
        // 数值框聚焦时 ↑/↓ 也能微调（标准 spinner 行为；Shift 加档）
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Up) { Step(1); e.Handled = true; }
            else if (e.Key == Key.Down) { Step(-1); e.Handled = true; }
        };

        // 停顿 300ms 自动提交（能解析出数值才排定；半成品不打断输入）；
        // 回车立即提交；失焦时非法值还原并提示。见 DebouncedCommit
        tb.Tag = DebouncedCommit.Bind(
            tb, () => !_rendering && NumericStep.IsNumber(tb.Text), Commit);
        _editorKeys[tb] = EditorKeys.Of(prop);   // 面板重建后按属性键恢复焦点/光标
        // 面板重建（卸载）时把待发微调值落地，并停表（旧编辑器不再补刀）
        tb.Unloaded += (_, _) => SendPending();
        return grid;
    }

    /// <summary>▲/▼ 微调按钮（RepeatButton：长按连续调整）。</summary>
    private System.Windows.Controls.Primitives.RepeatButton MakeStepButton(
        string glyph, Thickness borderThickness)
    {
        return new System.Windows.Controls.Primitives.RepeatButton
        {
            Content = glyph,
            FontSize = 8,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)),
            Foreground = DimBrush,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = borderThickness,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            ToolTip = "微调（长按连续调整）",
        };
    }

    /// <summary>
    /// 深色字体下拉项样式。抽出来是为了让 InitFontEditor 也能复用同一套视觉，
    /// 避免两处各写一份、以后改漂。
    /// </summary>
    private static Style MakeFontItemStyle()
    {
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24))));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, WhiteBrush));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 3, 6, 3)));
        itemStyle.Setters.Add(new Setter(Control.MinHeightProperty, 18d));
        var hl = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
        hl.Setters.Add(new Setter(Control.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0x33, 0x38, 0x44))));
        itemStyle.Triggers.Add(hl);
        return itemStyle;
    }

    /// <summary>
    /// 字体选择器（类 PS）：可编辑下拉 + 输入即时过滤 + 选中/输入即提交。
    /// 列表取系统字体族；也允许输入本机未安装的字体名（页面可能内嵌该字体，
    /// CSS 合法）——提交的是原文，与旧的文本框编辑器语义一致。
    ///
    /// 宽度自适应面板剩余空间（不再写死 200）：属性面板被拖窄/拉宽时输入框跟着
    /// 伸缩，长字体名不会露出一截；同时 MaxWidth 兜住超宽面板。
    /// </summary>
    private FrameworkElement MakeFontBox(WebNode n, string value)
    {
        var cb = new ComboBox
        {
            IsEditable = true,
            MinWidth = 120,               // 极窄面板下也留得下完整短字体名
            MaxWidth = 260,               // 超宽面板下别把整行拉散
            MaxDropDownHeight = 320,      // 约 18 项，超出滚动（PS 的长列表体验）
            IsTextSearchEnabled = false,  // 自行过滤，不用内置前缀匹配
            Padding = new Thickness(5, 3, 5, 3),   // 与其它编辑器一致的松紧度
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            ToolTip = "选择或输入字体（输入可过滤列表）",
            // 下拉打开时给足纵向空间：系统默认项高略挤，18px 更接近 PS 的呼吸感
            ItemContainerStyle = MakeFontItemStyle(),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,  // 不把整行撑满（颜色/数值行也都是收缩宽度）
            VerticalAlignment = VerticalAlignment.Center,
            Height = 22,                       // 与 TextBox 行高一致，视觉齐平
        };

        var all = FontCatalog.SystemFamilies();
        cb.ItemsSource = all;
        cb.Text = value ?? "";

        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        bool syncing = false;   // 选中回写 Text 时不要再触发过滤/重复提交
        bool filtering = false; // 替换候选列表会触发 SelectionChanged；不能把第一个匹配项误应用到页面
        string lastApplied = value ?? "";

        void CommitFont(string font)
        {
            font = font.Trim();
            if (font.Length == 0 || string.Equals(font, lastApplied, StringComparison.OrdinalIgnoreCase)) return;
            lastApplied = font;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, "font-family", font);
        }

        void CommitText() => CommitFont(cb.Text ?? "");

        cb.SelectionChanged += (_, _) =>
        {
            if (_rendering || cb.SelectedItem is not string f
                || !FontCatalog.ShouldCommitSelection(filtering, f, lastApplied)) return;
            syncing = true;
            try { cb.Text = f; } finally { syncing = false; }
            CommitFont(f);
        };

        // 打开下拉时复位为全量列表：否则上次输入的过滤词会一直留着，
        // 下次点开只看到几项，用户会以为系统里只有这些字体。
        cb.DropDownOpened += (_, _) =>
        {
            cb.ItemsSource = all;
            // 把当前字体重新选中（与 lastApplied 相同，不会触发提交）
            var cur = cb.Text?.Trim();
            if (!string.IsNullOrEmpty(cur))
                cb.SelectedItem = all.FirstOrDefault(
                    f => string.Equals(f, cur, StringComparison.OrdinalIgnoreCase));
        };

        void WireInner(TextBox inner)
        {
            inner.Tag = (Action)CommitText;
            // 让内嵌输入框跟 ComboBox 的字号/内边距一致（默认模板略大、文字会被挤紧）
            inner.Padding = new Thickness(2, 1, 2, 1);
            inner.VerticalContentAlignment = VerticalAlignment.Center;
            inner.MinHeight = 18;
            _editorKeys[inner] = EditorKeys.Of("font-family");   // 面板重建后据此恢复焦点/光标
            inner.TextChanged += (_, _) =>
            {
                if (syncing || _rendering) return;
                var filtered = FontCatalog.Filter(all, inner.Text);
                filtering = true;
                try { cb.ItemsSource = filtered; }
                finally { filtering = false; }
                cb.IsDropDownOpen = true;   // 边打边出候选（PS 体验）
            };
            inner.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { CommitText(); e.Handled = true; }
            };
            inner.LostFocus += (_, _) => CommitText();
        }

        // 可编辑框的 PART：手动输入的提交走它（回车/失焦/面板重建前 Flush）。
        // 用 ApplyTemplate 立即拿而不是等 Loaded——Loaded 要到布局才触发，
        // 那时 RenderProps 的焦点迁移已经跑完，寄存器还是空的。
        TextBox? innerBox = null;
        try { cb.ApplyTemplate(); } catch { /* 模板没就绪就退回 Loaded 兜底 */ }
        if (cb.Template?.FindName("PART_EditableTextBox", cb) is TextBox innerNow)
        {
            innerBox = innerNow;
            WireInner(innerNow);
        }
        cb.Loaded += (_, _) =>
        {
            if (innerBox is { IsLoaded: true }) return;   // 已经接过线
            if (cb.Template?.FindName("PART_EditableTextBox", cb) is TextBox inner)
                WireInner(inner);
        };
        return cb;
    }

    /// <summary>
    /// 文字对齐下拉（左 / 居中 / 右 / 两端）。
    /// 探针的 SETTABLE 与 WebPatcher 的回写本来就不区分属性，所以这里只补 UI：
    /// 选中即 ApplySet("text-align")，回显由 computed 值归一到四档（见 TextAlign）。
    /// </summary>
    /// <summary>
    /// 通用「标签 → CSS 值」下拉：用于 cursor / border-style / opacity 这类
    /// 「取值是固定几档、但 CSS 值不是人话」的属性。
    ///
    /// 当前值不在列表里（页面上写了 `cursor: zoom-in` 之类）时追加一项
    /// 「当前：xxx」并选中它——否则下拉会显示空白，用户以为这个属性没有值，
    /// 一动就把它覆盖掉了。
    /// </summary>
    private FrameworkElement MakeChoiceCombo(WebNode n, string prop, string tooltip,
        string[] labels, string[] values, string current)
    {
        var cb = new ComboBox
        {
            Width = 112,
            Height = 22,
            MaxDropDownHeight = 200,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(5, 3, 5, 3),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            ItemContainerStyle = MakeFontItemStyle(),
            ToolTip = tooltip,
        };
        var map = new List<(string Label, string Value)>();
        for (int i = 0; i < labels.Length && i < values.Length; i++)
            map.Add((labels[i], values[i]));
        int sel = map.FindIndex(m => string.Equals(m.Value, current, StringComparison.OrdinalIgnoreCase));
        if (sel < 0 && !string.IsNullOrEmpty(current))
        {
            map.Add(($"当前：{current}", current));
            sel = map.Count - 1;
        }
        foreach (var (label, _) in map) cb.Items.Add(label);
        if (sel >= 0) cb.SelectedIndex = sel;

        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string applied = sel >= 0 ? map[sel].Value : "";
        cb.SelectionChanged += (_, _) =>
        {
            if (_rendering) return;
            int idx = cb.SelectedIndex;
            if (idx < 0 || idx >= map.Count) return;
            string v = map[idx].Value;
            if (string.Equals(v, applied, StringComparison.Ordinal)) return;
            applied = v;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, v);
        };
        return cb;
    }

    private FrameworkElement MakeAlignCombo(WebNode n, string computed)
    {        var cb = new ComboBox
        {
            Width = 96,
            Height = 22,
            MaxDropDownHeight = 160,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(5, 3, 5, 3),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            ItemContainerStyle = MakeFontItemStyle(),   // 与字体下拉同一套深色项样式
            ToolTip = "文字水平对齐（左 / 居中 / 右 / 两端）",
        };
        foreach (var label in TextAlign.Labels) cb.Items.Add(label);
        cb.SelectedIndex = TextAlign.IndexFromComputed(computed);

        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        int applied = cb.SelectedIndex;
        cb.SelectionChanged += (_, _) =>
        {
            if (_rendering) return;
            int idx = cb.SelectedIndex;
            if (idx < 0 || idx == applied) return;
            applied = idx;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath,
                "text-align", TextAlign.ToCss(idx));
        };
        return cb;
    }

    private CheckBox MakeCheck(WebNode n, string label, bool initial, string prop, string onValue, string offValue)
    {
        var chk = new CheckBox
        {
            Content = label,
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        chk.Checked += (_, _) => { if (!_rendering) _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, onValue); };
        chk.Unchecked += (_, _) => { if (!_rendering) _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, offValue); };
        return chk;
    }

    private void AddColorRow(GroupBox gb, WebNode n, string label, string hex, string prop)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var tb = MakeEditor(n, string.IsNullOrWhiteSpace(hex) ? "" : hex.ToUpperInvariant(), prop);
        tb.Width = 90;
        try
        {
            var color = string.IsNullOrWhiteSpace(hex)
                ? Colors.Transparent
                : (Color)ColorConverter.ConvertFromString(hex);
            var swatch = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand, ToolTip = "点击选取颜色",
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                if (_host.PickColor(color) is not { } chosen) return;
                swatch.Background = new SolidColorBrush(chosen);
                tb.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
                tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            };
            panel.Children.Add(swatch);
        }
        catch { /* 颜色解析失败：只留输入框 */ }
        panel.Children.Add(tb);
        AddRow(gb, label, panel);
    }

    /// <summary>
    /// 为一条要记录的改动反解前端框架源码定位（React/Vue）。
    /// React：sourcemap 反解（18 直出 / 19 反解）；Vue：__file 已是绝对路径，
    /// 工程内存在即用（组件级定位，元素位置由回写器特征匹配）。失败返回 null——
    /// 改动照常记录，只是回写走静态 HTML/CSS 路径或最终 Skipped。
    /// </summary>
    private async Task<(string File, int Line, int Col, string Component, string? ModuleUrl, string Kind)?> ResolveJsxForRecordAsync(string elPath)
    {
        var jx = WebTreeMerge.FindById(_rootList, elPath)?.Jsx;
        if (jx == null) return null;
        try
        {
            // Vue：__file 已是绝对路径（spike 实测）；个别配置给相对路径时拼工程根
            if (jx.IsVue)
            {
                var vueFile = jx.SourceFile;
                if (!string.IsNullOrEmpty(vueFile) && !Path.IsPathRooted(vueFile))
                {
                    var root = _workdir ?? _mappedDir;
                    if (root != null) vueFile = Path.GetFullPath(Path.Combine(root, vueFile));
                }
                if (!string.IsNullOrEmpty(vueFile) && File.Exists(vueFile))
                    return (vueFile, 0, 0, jx.ComponentName, null, "vue");
                return null;
            }
            // React 18：fileName 就是源文件，无需反解
            if (!string.IsNullOrEmpty(jx.SourceFile) && File.Exists(jx.SourceFile))
                return (jx.SourceFile, jx.Line, jx.Col, jx.ComponentName, null, "react");
            // React 19：产物行列 → sourcemap 反解
            if (!string.IsNullOrEmpty(jx.ModuleUrl))
            {
                var pos = await _reactResolver.ResolveAsync(jx.ModuleUrl, jx.Line, jx.Col);
                if (pos != null) return (pos.File, pos.Line, pos.Col, jx.ComponentName, jx.ModuleUrl, "react");
                Log?.Invoke($"⚠ 无法反解 React 源码位置（{jx.ComponentName}，dev server 的 sourcemap 拉取失败）——"
                    + "这条改动保存时会按普通网页路径处理");
            }
        }
        catch { /* 反解失败按无定位处理，不阻塞实时修改 */ }
        return null;
    }

    private async Task ApplySet(string elPath, string idAttr, string classAttr, string tagAttr,
        List<HtmlLocator.ElementIdentity> identityPath, string prop, string value)
    {
        if (!IsActive) return;
        // 网址会话（dev server）只改页面、不记录源码改动（见 CanRecordSourceChanges）
        bool record = CanRecordSourceChanges;
        if (record && string.IsNullOrWhiteSpace(_currentPage))
        {
            Log?.Invoke("当前页面 URL 路径无法安全解码，已拒绝记录源码改动");
            return;
        }
        string page = _currentPage;

        // 先算好"这一改怎么撤"（必须在改动生效前取旧值），生效后再压栈
        var prev = ResolveUndo(elPath, prop);

        bool ok = await _bridge.SetPropAsync(elPath, prop, value);
        if (!ok) return;
        // 记录改动（同元素同属性保留最新值），供「保存修改」生成补丁
        if (record)
        {
            var jsx = await ResolveJsxForRecordAsync(elPath);
            _changes.RemoveAll(c => c.PagePath == page && c.ElementPath == elPath && c.Prop == prop);
            _changes.Add(new WebPatcher.Change
            {
                PagePath = page,
                ElementPath = elPath,
                Prop = prop,
                Value = value,
                IdAttr = idAttr,
                ClassAttr = classAttr,
                TagAttr = tagAttr,
                HasIdentitySnapshot = true,
                IdentityPath = identityPath,
                JsxResolvedFile = jsx?.File,
                JsxResolvedLine = jsx?.Line ?? 0,
                JsxResolvedCol = jsx?.Col ?? 0,
                ComponentName = jsx?.Component,
                JsxModuleUrl = jsx?.ModuleUrl,
                JsxKind = jsx?.Kind ?? "react",
            });
        }
        PushUndo(prev, elPath, prop, idAttr, classAttr, tagAttr, identityPath);
        ChangesChanged?.Invoke();
        ScheduleTreeRefresh();
        ScheduleElementPreviewRefresh();   // 连续编辑合并后再截当前元素预览
    }

    // ---------------- 撤销（网页模式；Ctrl+Z 由主窗口路由） ----------------

    /// <summary>一条可撤销的改动：怎么撤 + 撤销后要写回哪个元素。</summary>
    private sealed record UndoEntry(
        UndoPlan.Decision Decision,
        string ElementPath, string Prop,
        string IdAttr, string ClassAttr, string TagAttr,
        List<HtmlLocator.ElementIdentity> IdentityPath,
        bool HadPrevChange, string? PrevChangeValue);

    private const int UndoCapacity = 100;
    private readonly List<UndoEntry> _undo = new();

    /// <summary>当前可撤销步数（主窗口/日志展示）。</summary>
    public int UndoCount => _undo.Count;

    /// <summary>
    /// 取"这一改之前的旧值"并决定撤销方式。必须在改动生效**之前**调用：
    /// 快照里的内联声明与文本都还是旧状态。
    /// </summary>
    private (bool isText, bool truncated, bool hadPrevChange, string? prevValue, bool wasInline)
        ResolveUndo(string elPath, string prop)
    {
        bool isText = prop == "text";
        // 会话内已改过同一元素同一属性：上一条记录里的值就是准确的旧值
        var prevChange = _changes.FirstOrDefault(
            c => c.PagePath == _currentPage && c.ElementPath == elPath && c.Prop == prop);

        var node = WebTreeMerge.FindById(_rootList, elPath);
        bool wasInline = false;
        string? inlineValue = null;
        if (node != null && !isText)
        {
            if (IsAttrProp(prop))
            {
                // 属性通道：旧值在快照的 at 里；原本没有该属性 → null（撤销时移除）
                wasInline = node.Attrs.TryGetValue(prop, out var av);
                inlineValue = av;
            }
            else
            {
                wasInline = node.InlineStyle.TryGetValue(prop.ToLowerInvariant(), out var iv);
                inlineValue = iv;
            }
        }
        string? prevValue = prevChange != null ? prevChange.Value
            : isText ? node?.Text
            : inlineValue;
        return (isText, node?.TextTruncated == true, prevChange != null, prevValue, wasInline);
    }

    private void PushUndo((bool isText, bool truncated, bool hadPrevChange, string? prevValue, bool wasInline) prev,
        string elPath, string prop, string idAttr, string classAttr, string tagAttr,
        List<HtmlLocator.ElementIdentity> identityPath)
    {
        var d = UndoPlan.Decide(prev.isText, prev.truncated, prev.hadPrevChange, prev.prevValue, prev.wasInline);
        if (d.Action == UndoPlan.Action.Skip) return;   // 不可安全撤销（如文本被截断）：不记录
        if (_undo.Count >= UndoCapacity) _undo.RemoveAt(0);
        _undo.Add(new UndoEntry(d, elPath, prop, idAttr, classAttr, tagAttr, identityPath,
            prev.hadPrevChange, prev.hadPrevChange ? prev.prevValue : null));
    }

    /// <summary>
    /// 撤销上一条改动（网页模式）。返回是否真的撤销了一步。
    /// 撤销会同步维护 `_changes`：撤销掉的那条记录要么还原成上一条的值，
    /// 要么整条删除，保证「保存修改」不会把撤销掉的东西又写进源码。
    /// </summary>
    public async Task<bool> UndoLastChangeAsync()
    {
        if (!IsActive) return false;
        if (_undo.Count == 0)
        {
            Log?.Invoke("没有可撤销的改动");
            return false;
        }
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        bool ok = e.Decision.Action == UndoPlan.Action.Unset
            ? await _bridge.UnsetPropAsync(e.ElementPath, e.Prop)
            : await _bridge.SetPropAsync(e.ElementPath, e.Prop, e.Decision.Value ?? "");
        if (!ok)
        {
            Log?.Invoke($"撤销失败（元素可能已不存在）：{e.Prop}");
            return false;
        }

        _changes.RemoveAll(c => c.PagePath == _currentPage
            && c.ElementPath == e.ElementPath && c.Prop == e.Prop);
        if (e.HadPrevChange && e.PrevChangeValue != null)
        {
            _changes.Add(new WebPatcher.Change
            {
                PagePath = _currentPage,
                ElementPath = e.ElementPath,
                Prop = e.Prop,
                Value = e.PrevChangeValue,
                IdAttr = e.IdAttr,
                ClassAttr = e.ClassAttr,
                TagAttr = e.TagAttr,
                HasIdentitySnapshot = true,
                IdentityPath = e.IdentityPath,
            });
        }

        string what = e.Decision.Action == UndoPlan.Action.Unset
            ? "回到默认" : $"还原为 {e.Decision.Value}";
        Log?.Invoke($"已撤销：{e.Prop} → {what}（剩 {_undo.Count} 步）");
        ChangesChanged?.Invoke();
        ScheduleTreeRefresh();
        ScheduleElementPreviewRefresh();
        return true;
    }

    /// <summary>清空撤销栈（换工程 / 丢弃改动 / 重载页面时调用：那些改动已经不算数了）。</summary>
    private void ClearUndo()
    {
        if (_undo.Count == 0) return;
        _undo.Clear();
    }

    // ---------------- 保存到源码（由 MainWindow「保存修改」路由） ----------------

    public void SaveAll()
    {
        // 网址会话没有可写的源码：明说一句，别让「保存」按钮看起来只是坏了
        if (!CanRecordSourceChanges)
        {
            Log?.Invoke(_url != null
                ? "这是按网址打开的只读会话：页面能实时改，但源码不在本地，无法回写"
                : "没有可保存的改动");
            return;
        }
        if (_changes.Count == 0)
        {
            Log?.Invoke("没有待保存的改动");
            return;
        }
        // CanRecordSourceChanges 已保证 _workdir 或 _mappedDir 至少一个非空；
        // 这里取一次局部量，免得编译器对着可空字段一路告警
        string root = _workdir ?? _mappedDir!;
        var patch = WebPatcher.Build(root, _changes);
        if (patch.TotalEdits == 0 && patch.Skipped.Count == 0)
        {
            Log?.Invoke("没有检测到可回写的改动");
            return;
        }
        var dlg = new WebPatchDialog(_host, patch, root) { Owner = _host.Owner };
        dlg.ShowDialog();
        if (dlg.Applied)
        {
            // 保存涉及的 React 模块 URL：必须在 _changes 清空**之前**收集
            var jsxUrls = _changes.Where(c => !string.IsNullOrEmpty(c.JsxModuleUrl))
                .Select(c => c.JsxModuleUrl!).Distinct().ToList();
            Log?.Invoke("源码回写成功：" + dlg.ResultMessage);
            _changes.Clear();
            // 已写进源码：页面的内联声明现在是"新基线"，再撤销会按旧基线还原成错的，
            // 所以撤销栈一并清空（要改回去就再改一次，别给用户假的"能撤回保存"）。
            ClearUndo();
            ChangesChanged?.Invoke();
            // JSX 改动的转译校验：dev server 对写坏的源码会转译失败（HTTP 非 200），
            // 这是 C# 侧没有 JSX 解析器时最可靠的语法闸门。异步做不阻塞 UI，
            // 失败只告警——源码已落盘，回退走「改动历史」（每次保存前都有备份）。
            if (jsxUrls.Count > 0) _ = ValidateJsxTranspileAsync(jsxUrls);
        }
        else if (!string.IsNullOrEmpty(dlg.ResultMessage))
        {
            Log?.Invoke("源码回写未完成：" + dlg.ResultMessage);
        }
    }

    /// <summary>保存成功后对本次涉及的 JSX 模块做转译校验；转译失败（HTTP 非 200）告警。</summary>
    private async Task ValidateJsxTranspileAsync(List<string> moduleUrls)
    {
        foreach (var url in moduleUrls)
        {
            if (await SourceMapResolver.TranspileOkAsync(url)) continue;
            Log?.Invoke($"⚠ React 转译校验失败（{System.IO.Path.GetFileName(url)}）：dev server 转译报错。"
                + "刚写入的 JSX 可能存在语法错误——请用首页「最近改动」回退这次保存。");
        }
    }

    // ---------------- 小工具 ----------------

    private GroupBox NewGroup(string header)
    {
        var gb = new GroupBox
        {
            Header = header,
            Style = (Style)Application.Current.FindResource("GroupBoxStyle"),
            Content = new StackPanel(),
        };
        _propsPanel.Children.Add(gb);
        return gb;
    }

    private static void AddRow(GroupBox gb, string label, string? value)
    {
        var panel = (StackPanel)gb.Content;
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, Foreground = DimBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 6, 1) };
        var v = new TextBlock { Text = value ?? "", Foreground = WhiteBrush, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(l, 0);
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
        panel.Children.Add(grid);
    }

    private static void AddRow(GroupBox gb, string label, UIElement element)
    {
        var panel = (StackPanel)gb.Content;
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, Foreground = DimBrush, Margin = new Thickness(0, 1, 6, 1) };
        Grid.SetColumn(l, 0);
        Grid.SetColumn(element, 1);
        grid.Children.Add(l);
        grid.Children.Add(element);
        panel.Children.Add(grid);
    }

    private void ClearProps(string hint)
    {
        _editorKeys.Clear();   // 面板清空后旧的输入框引用不再有效
        _propsPanel.Children.Clear();
        _propsPanel.Children.Add(new TextBlock
        {
            Text = hint, Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
        });
    }

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");
}
