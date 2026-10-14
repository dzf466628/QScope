using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QScope.Host.Services;
using QScope.Host.Views;

namespace QScope.Host.Web;

/// <summary>
/// 网页模式控制器：非 UI 控件，复用主窗口的控件树 / 属性面板 / 底部状态栏，
/// 只额外驱动主窗口最右一列的内嵌浏览器（WebView2）。
/// 主窗口按工程类型路由按钮行为；本类只负责 DOM 树数据、属性面板渲染与源码回写。
/// </summary>
public class WebModeController
{
    private readonly WebBridge _bridge = new();
    private readonly ObservableCollection<WebNode> _rootList = new();
    private WebNode? _selected;
    private bool _rendering;
    private bool _syncingFromPick;
    private bool _pickWanted;           // 拾取开关期望态（导航完成后重新下发）
    private string? _workdir;
    private string? _pendingPickPath;
    // 待保存的改动（同页面同元素同属性取最新值），保存到源码成功后清空
    private readonly List<WebPatcher.Change> _changes = new();
    private string _currentPage = "index.html";
    // 浏览器进程故障日志节流器（同类故障按时间窗合并）
    private readonly BrowserFailureThrottle _failThrottle = new();

    private readonly Window _owner;
    private readonly System.Windows.Controls.TreeView _tree;
    private readonly ScrollViewer _propsScroll;
    private readonly StackPanel _propsPanel;
    private readonly Microsoft.Web.WebView2.Wpf.WebView2 _browser;

    private readonly System.Windows.Threading.DispatcherTimer _treeRefreshTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250),
    };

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
    public event Action<byte[]?, string>? ElementPreview;

    public bool HasWorkdir => _workdir != null;
    public int ChangesCount => _changes.Count;

    /// <summary>当前 DOM 树集合（主窗口切到网页模式时作为 Tree 的 ItemsSource）。</summary>
    public ObservableCollection<WebNode> RootList => _rootList;

    public WebModeController(Window owner, System.Windows.Controls.TreeView tree,
        ScrollViewer propsScroll, StackPanel propsPanel,
        Microsoft.Web.WebView2.Wpf.WebView2 browser)
    {
        _owner = owner;
        _tree = tree;
        _propsScroll = propsScroll;
        _propsPanel = propsPanel;
        _browser = browser;
        _treeRefreshTimer.Tick += async (_, _) =>
        {
            _treeRefreshTimer.Stop();
            await PullTreeAsync("set");
        };

        _bridge.OnLog += msg => _owner.Dispatcher.Invoke(() => Log?.Invoke(msg));
        _bridge.OnPicked += path => _owner.Dispatcher.Invoke(() => SelectFromPick(path));
        _bridge.OnPickStateChanged += on => _owner.Dispatcher.Invoke(() => PickStateSync?.Invoke(on));
        _bridge.OnPageReady += () =>
        {
            // 已切离网页模式（Detach 后 _workdir 为 null）：旧页面的导航完成事件
            // 不再驱动控制器，否则会把 PyQt 模式的状态栏/搜索框冲掉。
            if (_workdir == null) return;
            PageReady?.Invoke();
            _owner.Dispatcher.InvokeAsync(async () => await PullTreeAsync("page"));
        };
        _bridge.OnPageFailed += reason => _owner.Dispatcher.Invoke(() =>
        {
            if (_workdir == null) return;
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
        try { _browser.Dispose(); } catch { /* 忽略释放异常 */ }
    }

    /// <summary>
    /// 离开网页模式前的确认。有未保存改动时让用户显式选择去留，
    /// 返回 false 表示用户取消切换（不静默丢改动）。
    /// </summary>
    public bool ConfirmDetach()
    {
        if (_changes.Count == 0) return true;
        var r = MessageBox.Show(_owner,
            $"当前网页工程有 {_changes.Count} 处未保存改动。\n" +
            "切换到其他工程会丢弃这些改动，源码不会被修改。\n\n" +
            "确定要放弃这些改动并切换吗？",
            "QScope · 网页工程", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        return r == MessageBoxResult.OK;
    }

    /// <summary>
    /// 切离网页模式：卸载页面、清空控制器状态并解除事件驱动。
    /// 只把 WebView2 移出可视树是不够的——旧页面仍在后台运行，其事件会继续
    /// 驱动本控制器（覆盖状态栏统计、清空搜索框），渲染进程也一直占内存。
    /// </summary>
    public void Detach()
    {
        _treeRefreshTimer.Stop();
        _bridge.ClosePage();
        _workdir = null;
        _pickWanted = false;
        _rootList.Clear();
        _selected = null;
        _pendingPickPath = null;
        _lastFilterKw = "";
        if (_changes.Count > 0)
            Log?.Invoke($"已丢弃 {_changes.Count} 处未保存改动（切换工程）");
        _changes.Clear();
        ChangesChanged?.Invoke();
    }

    /// <summary>丢弃全部未保存改动（页面保持当前视觉状态，仅清空回写记录）。</summary>
    public void DiscardChanges()
    {
        if (_changes.Count == 0) return;
        int n = _changes.Count;
        _changes.Clear();
        ChangesChanged?.Invoke();
        Log?.Invoke($"已丢弃 {n} 处未保存改动（页面显示不变，源码不会被修改）");
    }

    // ---------------- 工程打开（由 MainWindow 分型后调用） ----------------

    public async Task OpenProjectAsync(string folder)
    {
        var entry = WebBridge.FindEntry(folder);
        if (entry == null)
        {
            MessageBox.Show(_owner,
                $"该文件夹内没有找到入口文件：\n{string.Join(" / ", WebBridge.EntryCandidates)}",
                "QScope · 网页工程", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            await _bridge.OpenProjectAsync(_browser, folder);
            _workdir = folder;
            _rootList.Clear();
            _selected = null;
            // 换工程必须清空上工程的改动记录：相对路径会在新工程目录下解析，
            // 否则会把 A 工程的改动写进 B 工程的同名文件（数据损坏级）
            _changes.Clear();
            ChangesChanged?.Invoke();
            ClearProps("页面加载中…");
            StateOk?.Invoke(true);
            StateText?.Invoke("已打开");
        }
        catch (Exception ex)
        {
            StateOk?.Invoke(false);
            StateText?.Invoke("打开失败");
            MessageBox.Show(_owner,
                "内嵌浏览器初始化失败：" + ex.Message +
                "\n\n请确认已安装 Microsoft WebView2 Runtime（多数 Windows 10/11 已内置）。",
                "QScope · 网页工程", MessageBoxButton.OK, MessageBoxImage.Error);
            Log?.Invoke("打开失败：" + ex.Message);
        }
    }

    // ---------------- 刷新（由 MainWindow「重抓」按钮路由） ----------------

    /// <summary>重新加载页面。有未保存改动时先弹窗确认去留；返回是否真正执行了刷新。</summary>
    public bool ReloadPage()
    {
        if (_workdir == null) return false;
        // 刷新会把页面恢复成源码状态：视觉上改动消失，但未保存改动记录仍在，
        // 此时点「保存」仍会把改动写进源码。必须让用户显式选择去留，防误写。
        if (_changes.Count > 0)
        {
            var r = MessageBox.Show(_owner,
                $"页面即将刷新并恢复为源码中的状态。当前有 {_changes.Count} 处未保存改动：\n\n" +
                "是 —— 保留改动记录（刷新后点「保存修改」仍会写回源码）\n" +
                "否 —— 丢弃这些改动（页面与源码保持一致）",
                "QScope · 网页工程", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.No) DiscardChanges();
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
        if (_workdir == null) return;   // 已切离网页模式，忽略在途的拉取
        var snap = await _bridge.GetTreeAsync();
        if (snap?.Tree == null) return;
        if (_workdir == null) return;   // await 期间被 Detach
        _currentPage = snap.Page;

        // body 的直接子元素作为顶层（与 PyQt 模式的「顶层窗口列表」对称）
        var topLevel = snap.Tree.Children;
        WebTreeMerge.Merge(_rootList, topLevel);
        foreach (var r in _rootList) r.IsExpanded = true;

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
                    ElementPreview?.Invoke(null, "");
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

        // 合并后维持搜索过滤（用最近一次关键字，避免 SET 防抖刷新把搜索状态冲掉）
        ApplyFilter(_lastFilterKw);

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
        _selected = node;
        try
        {
            RenderProps(node);
            if (!_syncingFromPick && _workdir != null)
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
        var bytes = await _bridge.CaptureElementAsync(path);
        if (seq == _previewSeq)
            ElementPreview?.Invoke(bytes, path);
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
        ElementPreview?.Invoke(null, "");
    }

    /// <summary>改动生效后刷新当前选中元素的预览图。</summary>
    private async Task RefreshElementPreviewAsync()
    {
        var sel = _selected;
        if (sel == null) return;
        await CaptureAndPublishPreviewAsync(sel.Path);
    }

    private void SelectFromPick(string path)
    {
        if (_workdir == null) return;   // 已切离网页模式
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

    public void ApplyFilter(string keyword)
    {
        _lastFilterKw = keyword?.Trim() ?? "";
        string kw = _lastFilterKw;
        // UIVisible 是普通属性，WPF 绑定不会自动感知变化；可见性翻转过的节点
        // 必须手动触发绑定刷新，否则输入搜索词后树不更新（要等下一次树刷新）
        var changed = new List<WebNode>();
        bool Eval(WebNode n)
        {
            bool kidVisible = false;
            foreach (var k in n.Kids)
                if (Eval(k)) kidVisible = true;
            bool self = kw.Length == 0
                || n.Tag.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || n.IdAttr.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || n.ClassAttr.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || n.Text.Contains(kw, StringComparison.OrdinalIgnoreCase);
            bool visible = self || kidVisible;
            var newVis = visible ? Visibility.Visible : Visibility.Collapsed;
            if (n.UIVisible != newVis)
            {
                n.UIVisible = newVis;
                changed.Add(n);
            }
            if (kidVisible && kw.Length > 0) n.IsExpanded = true;
            return visible;
        }
        foreach (var r in _rootList) Eval(r);
        foreach (var n in changed) n.RaiseChanged();
    }

    // ---------------- 属性面板（复用主窗口 PropsPanel） ----------------

    private void RenderProps(WebNode n)
    {
        // 面板重建会销毁正在编辑的输入框（WPF 中点树时 SelectedItemChanged 先于
        // LostFocus 触发，失焦提交来不及执行）——重建前强制提交焦点编辑器
        FlushFocusedEditor();
        n.PropsDirty = false;
        double savedOffset = _propsScroll.VerticalOffset;
        _rendering = true;
        try
        {
            RenderPropsCore(n);
        }
        finally
        {
            _rendering = false;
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

        // 标识
        var idGroup = NewGroup("元素");
        AddRow(idGroup, "标签", n.Tag);
        AddRow(idGroup, "id", string.IsNullOrEmpty(n.IdAttr) ? "（无）" : n.IdAttr);
        AddRow(idGroup, "class", string.IsNullOrEmpty(n.ClassAttr) ? "（无）" : n.ClassAttr);
        AddRow(idGroup, "CSS 路径", n.Path);
        AddRow(idGroup, "位置尺寸", n.RectText);
        AddRow(idGroup, "显示", n.Visible ? "可见" : "隐藏");

        // 文字与颜色
        var textGroup = NewGroup("文字与颜色（输入停顿即实时生效）");
        // 空元素也可添加文本（可含文本的标签才显示编辑器）
        if (CanHaveText(n.Tag))
            AddRow(textGroup, "文本", MakeEditor(n, n.Text, "text"));
        AddColorRow(textGroup, n, "文字颜色", n.Style.Color, "color");
        AddColorRow(textGroup, n, "背景颜色", n.Style.Background, "background-color");
        AddRow(textGroup, "字号", MakeNum(n, n.Style.FontSize > 0 ? ((int)n.Style.FontSize).ToString() : "", "font-size", min: 1, max: 300));
        AddRow(textGroup, "字体", MakeEditor(n, n.Style.FontFamily, "font-family"));
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal };
        styleRow.Children.Add(MakeCheck(n, "加粗", n.Style.Bold, "font-weight", "bold", "normal"));
        styleRow.Children.Add(MakeCheck(n, "斜体", n.Style.Italic, "font-style", "italic", "normal"));
        AddRow(textGroup, "字形", styleRow);

        // 盒模型
        var box = NewGroup("盒模型（px，输入停顿即实时生效）");
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        sizeRow.Children.Add(MakeNum(n, RectAt(n, 2) > 0 ? RectAt(n, 2).ToString() : "", "width", min: 0, max: 8000, width: 70));
        sizeRow.Children.Add(new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
        sizeRow.Children.Add(MakeNum(n, RectAt(n, 3) > 0 ? RectAt(n, 3).ToString() : "", "height", min: 0, max: 8000, width: 70));
        AddRow(box, "宽 × 高", sizeRow);
        AddFour(box, n, "外边距", "margin", n.Style);
        AddFour(box, n, "内边距", "padding", n.Style);

        // 说明
        var note = NewGroup("说明");
        AddRow(note, "修改方式", "所有修改立即在页面生效；源码回写在保存时统一进行");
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
            row.Children.Add(MakeNum(n, shown, $"{prefix}-{suffixes[i]}", min: 0, max: 2000, width: 52));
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
        var debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        void Commit()
        {
            debounce.Stop();
            if (_rendering) return;
            string v = tb.Text ?? "";
            if (v == original) return;
            original = v;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, v);
        }
        tb.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            debounce.Stop();
            debounce.Start();   // 输入停顿 300ms 自动提交 = 实时显示
        };
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        tb.LostFocus += (_, _) => Commit();
        tb.Tag = (Action)Commit;   // 供面板重建前强制提交（FlushFocusedEditor）
        return tb;
    }

    /// <summary>
    /// 数值编辑器：校验数字、夹取范围、并补 CSS 单位（px）。
    /// 输入停顿即实时提交（合法数值才提交，半成品如 "1." 不打断输入）；
    /// 回车立即提交；失焦时非法值才还原并提示。
    /// CSS 对 font-size/width/margin 等纯数字是无效值（浏览器静默忽略），
    /// 必须带单位；回写记录同样使用带单位的值，保证源码有效。
    /// </summary>
    private TextBox MakeNum(WebNode n, string value, string prop, double min, double max, double width = 70)
    {
        var tb = MakeField(value);
        tb.Width = width;
        tb.ToolTip = $"数值范围 {min:0.##}–{max:0.##}（单位 px）";
        string elPath = n.Path, idAttr = n.IdAttr, classAttr = n.ClassAttr, tagAttr = n.Tag;
        var identityPath = n.IdentityPath.ToList();
        string original = tb.Text ?? "";
        var debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        void Commit()
        {
            debounce.Stop();
            if (_rendering) return;
            string raw = tb.Text?.Trim() ?? "";
            if (raw == original) return;
            if (!double.TryParse(raw, out double num))
            {
                // 只在回车/失焦显式提交时才还原；实时路径不会走到非法值
                tb.Text = original;
                Log?.Invoke($"“{raw}”不是有效数值，已还原");
                return;
            }
            num = Math.Clamp(num, min, max);
            string shown = num.ToString("0.##");
            if (tb.Text != shown) tb.Text = shown;  // 规范化回显（TextChanged 重触发后 original 已更新，无死循环）
            original = shown;
            _ = ApplySet(elPath, idAttr, classAttr, tagAttr, identityPath, prop, shown + "px");
        }
        tb.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            // 实时路径：能解析出数值就排定提交（clamp/规范化在 Commit 里做）；
            // 半成品（"1." / "-" / 空串）不排定也不打断输入
            if (double.TryParse(tb.Text?.Trim(), out _))
            {
                debounce.Stop();
                debounce.Start();
            }
            else
            {
                debounce.Stop();
            }
        };
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        tb.LostFocus += (_, _) => Commit();
        tb.Tag = (Action)Commit;   // 供面板重建前强制提交（FlushFocusedEditor）
        return tb;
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
                var dlg = new ColorPickerDialog(color) { Owner = _owner };
                if (dlg.ShowDialog() == true)
                {
                    var chosen = dlg.Selected;
                    swatch.Background = new SolidColorBrush(chosen);
                    tb.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
                    tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                }
            };
            panel.Children.Add(swatch);
        }
        catch { /* 颜色解析失败：只留输入框 */ }
        panel.Children.Add(tb);
        AddRow(gb, label, panel);
    }

    private async Task ApplySet(string elPath, string idAttr, string classAttr, string tagAttr,
        List<HtmlLocator.ElementIdentity> identityPath, string prop, string value)
    {
        if (_workdir == null) return;
        if (string.IsNullOrWhiteSpace(_currentPage))
        {
            Log?.Invoke("当前页面 URL 路径无法安全解码，已拒绝记录源码改动");
            return;
        }
        string page = _currentPage;
        bool ok = await _bridge.SetPropAsync(elPath, prop, value);
        if (!ok) return;
        // 记录改动（同元素同属性保留最新值），供「保存修改」生成补丁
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
        });
        ChangesChanged?.Invoke();
        ScheduleTreeRefresh();
        _ = RefreshElementPreviewAsync();   // 改动生效后同步刷新元素预览图
    }

    // ---------------- 保存到源码（由 MainWindow「保存修改」路由） ----------------

    public void SaveAll()
    {
        if (_workdir == null) return;
        if (_changes.Count == 0)
        {
            Log?.Invoke("没有待保存的改动");
            return;
        }
        var patch = WebPatcher.Build(_workdir, _changes);
        if (patch.TotalEdits == 0 && patch.Skipped.Count == 0)
        {
            Log?.Invoke("没有检测到可回写的改动");
            return;
        }
        var dlg = new WebPatchDialog(patch, _workdir) { Owner = _owner };
        dlg.ShowDialog();
        if (dlg.Applied)
        {
            Log?.Invoke("源码回写成功：" + dlg.ResultMessage);
            _changes.Clear();
            ChangesChanged?.Invoke();
        }
        else if (!string.IsNullOrEmpty(dlg.ResultMessage))
        {
            Log?.Invoke("源码回写未完成：" + dlg.ResultMessage);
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
        _propsPanel.Children.Clear();
        _propsPanel.Children.Add(new TextBlock
        {
            Text = hint, Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
        });
    }

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");
}
