// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Input;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QScope.Host.Models;
using QScope.Host.Services;

namespace QScope.Host;

public partial class MainWindow : Window
{
    private readonly ProbeSession _session = new();
    private readonly ObservableCollection<UiNode> _rootList = new();
    private bool _showHidden = false; // 默认不显示隐藏控件（灰色节点）
    private bool _showInternal = false;
    /// <summary>展开状态记忆（按 id + 稳定身份）：只按 id 记会让重建后的控件"展开又关上"。</summary>
    private readonly UiTreeExpansion _expansion = new();
    private readonly AppSettings _settings = AppSettings.Load();

    private string? _workdir;
    private string? _pythonExe;
    private string _entry = "main.py";
    private string? _agentDir;
    private UiNode? _selected;
    private readonly List<Action> _propertyCommitters = new();

    // 属性面板上每个输入框 → 它的属性键（"text"/"fontSize"/"marginTop"…）。
    // 面板在每次编辑提交后整体重建（树刷新 → PropsDirty → RenderProps），不记住
    // 焦点归属就会摧毁用户正在用的输入框：输入中途一停顿，回来就「打不进去」。
    // 与网页侧 WebModeController._editorKeys 同一套办法。
    private readonly Dictionary<TextBox, string> _editorKeys = new();
    private bool _syncingFromProbe;
    /// <summary>树过滤：只看某类别的元素（null = 全部）。网页与 PyQt 共用这一个下拉。</summary>
    private QScope.Host.Services.ElementCategory? _selectedCategory;
    /// <summary>PyQt 模式的撤销栈：(控件 hexid, 属性名)。改动由探针记原值，
    /// 这里只记"改了哪个控件的哪个属性"的顺序，Ctrl+Z 时按序发 UNSET。</summary>
    private readonly List<(string Id, string Prop)> _pyqtUndo = new();
    private const int PyQtUndoCapacity = 100;
    private bool _rendering;
    private bool _starting;   // 启动流程在途（跨 await 的重复点击保护）
    // 每次进入/离开工程递增。跨 await 的旧任务只能使用它启动时的快照，不能回写新工程 UI。
    private long _projectGeneration;
    // ProbeSession 是单例；切工程后先撤销其 UI 归属，旧进程迟到的事件不会串到新工程。
    private long _sessionProjectGeneration = -1;
    private string? _pendingPickId;  // 拾取后待树刷新完成再选中
    // 当前模式："pyqt"（桌面工程注入）| "web"（网页工程，同一棵树/属性面板 + 最右内嵌浏览器）
    private string _mode = "pyqt";
    private readonly Web.WebModeController _web;
    // WebView2 打开无法取消；用完成序号确保旧打开在新打开之后返回时，会重新确认当前工程。
    private long _webOpenOperation;
    private long _webSettledOperation;

    // ---- 工程库（首页）----
    /// <summary>首页卡片数据源。</summary>
    private readonly ObservableCollection<ProjectCard> _cards = new();
    /// <summary>首页「最近改动」数据源（跨全部工程的最近若干次保存）。</summary>
    private readonly ObservableCollection<ChangeEntry> _history = new();
    /// <summary>当前打开的工程记录；停在首页时保留引用，方便切回。</summary>
    private ProjectRecord? _current;
    /// <summary>是否停在首页（首页时窗口尺寸用 settings.Home*，工程布局不动）。</summary>
    private bool _inLibrary = true;
    /// <summary>本次打开工程是否还需要抓一张缩略图（抓一次就够）。</summary>
    private bool _thumbPending;
    /// <summary>目标程序里未回写到源码的控件数（探针每次收树上报）。</summary>
    private int _changedCount;
    /// <summary>最近一次 PyQt 收树的规模，写进工程记录供首页卡片显示。</summary>
    private int _lastTreeWindows, _lastTreeWidgets;

    /// <summary>
    /// 内嵌浏览器（网页模式专属）。HwndHost 子窗口常驻可视树会在模式切换时
    /// 留下黑色残影盖住 WPF 内容，因此按需挂载/移除，PyQt 模式彻底不在树中。
    /// </summary>
    private readonly Microsoft.Web.WebView2.Wpf.WebView2 _browser =
        new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x20, 0x20, 0x24) };

    /// <summary>浏览器视口预设（Width=0 表示自适应列宽）。</summary>
    private sealed record ViewportOption(string Name, double Width, double Height);

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush OkBrush = (Brush)Application.Current.FindResource("OkBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");

    public MainWindow()
    {
        InitializeComponent();
        // 标题栏带上版本号：出问题时用户报的版本才可核实（csproj 的 <Version>）
        Title = $"QScope · UI 探测器  v{AppVersion()}";
        _agentDir = ProbeSession.LocateAgentDir();
        Tree.ItemsSource = _rootList;
        ProjectCards.ItemsSource = _cards;
        HistoryList.ItemsSource = _history;

        _progressTimer.Tick += (_, _) =>
        {
            _progressValue = Math.Min(95, _progressValue + _rng.Next(1, 4));
            ProgressBar.Value = _progressValue;
            TxtProgressPct.Text = _progressValue + "%";
        };
        _session.OnLog += msg => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) AppendLog(msg);
        });
        _session.OnTree += snap => Dispatcher.BeginInvoke(() =>
        {
            if (CanApplySessionCallbacks()) RenderTree(snap);
        });
        _session.OnClick += node => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) SelectFromProbe(node);
        });
        // 补丁生成后始终显示预览窗口；实际写入由预览窗口中的“保存修改”执行。
        _session.OnPatch += patch => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!CanApplySessionCallbacks()) return;
            try
            {
                AppendLog("补丁已生成，打开源码回写预览…");
                ShowPatchDialog(patch);
            }
            catch (Exception ex)
            {
                AppendLog("打开源码回写预览失败：" + ex.Message);
                BtnSaveAll.IsEnabled = true;
                SetBusy(false);
            }
        }));
        _session.OnStateChanged += running => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) SetRunning(running);
        });
        _session.OnPreview += path => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) UpdatePreview(path);
        });
        // 所有 SET 都经过会话层发出：在这里统一记撤销栈，各编辑器不必逐个改造
        _session.CommandSent += cmd => Dispatcher.Invoke(() => RecordPyQtUndo(cmd));
        // 未保存改动的控件数（探针每次收树上报）：回首页前用它判断要不要拦一下
        _session.OnChangedCount += n => Dispatcher.Invoke(() =>
        {
            if (!CanApplySessionCallbacks()) return;
            _changedCount = n;
            if (!_inLibrary && _current != null)
            {
                // 顺手在标题上提示，用户随时知道"还有多少没存"
                TxtProjectName.Text = n > 0
                    ? $"{_current.DisplayName}（{n} 处未保存）"
                    : _current.DisplayName;
            }
        });

        // ---- 网页模式控制器（复用同一棵树、同一属性面板，仅浏览器列专属） ----
        _web = new Web.WebModeController(this, Tree, PropsScroll, PropsPanel, _browser);
        _web.Log += msg => Dispatcher.Invoke(() => AppendLog(msg));
        // 状态文字变化也同步一次按钮可用性：网页工程打开/失败/崩溃都会走这里，
        // 而「拾取 / 重抓」的可用性取决于网页工程是否已就绪。
        _web.StateText += t => Dispatcher.Invoke(() =>
        {
            TxtState.Text = t;
            SyncModeButtons();
        });
        _web.StateOk += ok => Dispatcher.Invoke(() =>
            DotState.Fill = ok ? OkBrush : (Brush)FindResource("TextDimBrush"));
        _web.PickStateSync += on => Dispatcher.Invoke(() =>
        {
            if (BtnPick.IsChecked != on) BtnPick.IsChecked = on; // 页面侧 ESC 退出同步回开关
        });
        _web.StatsText += s => Dispatcher.Invoke(() => TxtStats.Text = s);
        _web.PageReady += () => Dispatcher.Invoke(ApplyViewport); // 导航完成重算视口缩放
        _web.ElementPreview += (bytes, path, partial) => Dispatcher.Invoke(() =>
        {
            // 与 PyQt 模式对称的「元素预览」：显示选中元素的当前渲染截图。
            // 注意 bytes 为 null 表示这次没截到图（元素太小/隐藏/浏览器未就绪）——
            // 此时必须清空，否则预览区会继续显示**上一个元素**的图和路径，
            // 而树与属性面板已经是新元素，用户看到的就是自相矛盾的界面。
            if (bytes is not { Length: > 0 })
            {
                PreviewImage.Source = null;
                PreviewLabel.Text = string.IsNullOrEmpty(path)
                    ? "选中元素后此处显示其预览"
                    : "该元素暂无预览（过小 / 隐藏 / 浏览器未就绪）";
                PreviewBorder.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                using var ms = new MemoryStream(bytes);
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                PreviewImage.Source = bmp;
                PreviewLabel.Text = "元素预览 · " + path + (partial ? "（部分可见）" : "");
                PreviewBorder.Visibility = Visibility.Visible;
            }
            catch
            {
                // 截图解码失败：同样清掉，别留着上一张造成误读
                PreviewImage.Source = null;
                PreviewLabel.Text = "元素预览解码失败";
                PreviewBorder.Visibility = Visibility.Visible;
            }
        });
        _web.ChangesChanged += () => Dispatcher.Invoke(UpdateSaveLabel);
        _web.SearchClearedByPick += () => Dispatcher.Invoke(() =>
        {
            if (TxtSearch.Text.Length > 0)
            {
                TxtSearch.Text = "";
                AppendLog("已清空搜索过滤以定位拾取元素");
            }
        });
        _web.BrowserFatal += _ => Dispatcher.Invoke(() =>
        {
            BtnPick.IsChecked = false;
            Views.ThemedDialog.Warn(this,
                "QScope · 网页工程",
                "内嵌浏览器进程已退出，页面不可用。\n请重新选择工程打开。");
        });

        // ---- 树的类别过滤下拉（网页与 PyQt 共用；类别由 ElementProfile 现算）----
        CmbCategory.Items.Add(new CategoryOption("全部类别", null));
        foreach (var cat in Enum.GetValues<QScope.Host.Services.ElementCategory>()
            .Where(c => c != QScope.Host.Services.ElementCategory.Unknown))
            CmbCategory.Items.Add(new CategoryOption(
                QScope.Host.Services.ElementProfile.CategoryLabel(cat), cat));
        CmbCategory.SelectedIndex = 0;

        // ---- 浏览器视口预设（常用比例 / 各端尺寸） ----
        CmbViewport.ItemsSource = new List<ViewportOption>
        {
            new("自适应列宽", 0, 0),
            new("手机 375 × 667（9:16）", 375, 667),
            new("手机 390 × 844（约19.5:9）", 390, 844),
            new("平板 768 × 1024（3:4）", 768, 1024),
            new("小桌面 1024 × 768（4:3）", 1024, 768),
            new("桌面 1280 × 800（16:10）", 1280, 800),
            new("桌面 1920 × 1080（16:9）", 1920, 1080),
        };
        CmbViewport.DisplayMemberPath = nameof(ViewportOption.Name);
        CmbViewport.SelectedIndex = 0;
        // 列尺寸变化（拖分隔条/拉窗口）时重算预设的等比缩放
        BrowserBorder.SizeChanged += (_, _) => ApplyViewport();

        // ---- Ctrl+Z：撤销上一条改动（目前网页模式支持，见 OPT-003） ----
        // 正在属性面板的输入框里打字时让给 TextBox 自己的文本撤销，不抢快捷键；
        // 其余情况一律当作"撤销上一条页面改动"。
        PreviewKeyDown += (_, e) =>
        {
            bool ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;

            // F5：重新抓取元素树（与图标栏那个按钮同一条路径，不另写一份逻辑）
            if (e.Key == System.Windows.Input.Key.F5 && !_inLibrary && _current != null && BtnRefresh.IsEnabled)
            {
                e.Handled = true;
                BtnRefresh_Click(BtnRefresh, new RoutedEventArgs());
                return;
            }
            // Ctrl+P：进入拾取（和菜单「编辑 → 拾取元素」一致）
            if (e.Key == System.Windows.Input.Key.P && ctrl && !_inLibrary && BtnPick.IsEnabled)
            {
                e.Handled = true;
                MenuPick_Click(BtnPick, new RoutedEventArgs());
                return;
            }

            if (e.Key != System.Windows.Input.Key.Z || !ctrl)
                return;
            if (_inLibrary || _current == null) return;
            // 焦点落在任何文本输入控件里都不抢：Ctrl+Z 是它们自己的文本撤销。
            // 早先只排除了属性面板里的 TextBox，于是搜索框里按 Ctrl+Z 会撤销一次
            // 界面改动，还顺手把事件标成已处理、把输入框自己的撤销吃掉。
            if (IsTextEditing(System.Windows.Input.Keyboard.FocusedElement))
                return;
            e.Handled = true;
            UndoLastChange();
        };
        // 拖完分隔条把结果换算成比例存起来：否则 GridSplitter 会把 Star 列写成固定像素，
        // 之后窗口再变大浏览器列也不跟了（用户看到的"比例不对"）
        BrowserSplitter.DragCompleted += (_, _) => CaptureBrowserRatio();
        _browserRatio = _settings.BrowserColRatio ?? 0.45;

        if (_agentDir == null)
            AppendLog("警告：未找到 agent 目录（应位于仓库根 agent\\），请检查程序位置");
        else
            AppendLog($"探针目录就绪：{_agentDir}");
        EnsureMcpPoller();   // MCP 写回类工具的反向通道（内部自判开关，空转成本极低）

        // 旧版本的 settings.json 只存了一个 PyQt 目录 + 一个网页目录，
        // 首次启动时把它们迁成工程库里的两条记录（只在库为空时做一次）。
        ProjectStore.MigrateFrom(_settings);

        // 启动落在工程库首页，不自动打开上次的工程。
        RestoreHomeLayout();
        ShowLibrary();
    }

    /// <summary>
    /// 焦点是否落在文本输入控件上。用于让 Ctrl+Z / F5 这类全局快捷键给输入框让路——
    /// 用户在打字时按 Ctrl+Z 想要的是"撤销我刚打的字"，不是"撤销上一条界面改动"。
    /// </summary>
    private static bool IsTextEditing(IInputElement? focused) => focused switch
    {
        TextBox => true,
        System.Windows.Controls.PasswordBox => true,
        System.Windows.Controls.RichTextBox => true,
        System.Windows.Controls.ComboBox cb => cb.IsEditable,
        _ => false,
    };

    /// <summary>程序版本号（取自 csproj 的 &lt;Version&gt;；失败时退回 1.0.0）。</summary>
    private static string AppVersion()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            var v = info?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(v))
            {
                int plus = v.IndexOf('+');   // 去掉 SourceLink 追加的 commit 后缀
                return plus > 0 ? v[..plus] : v;
            }
            return asm.GetName().Version?.ToString(3) ?? "1.0.0";
        }
        catch { return "1.0.0"; }
    }

    /// <summary>
    /// 启动时只摆放首页窗口：不再自动打开上次的工程（工程由用户在首页里选）。
    /// 每个工程自己的窗口布局存在工程记录里，打开该工程时再套用。
    /// </summary>
    private void RestoreHomeLayout()
    {
        MinWidth = HomeMinWidth;
        MinHeight = HomeMinHeight;
        Width = Math.Max(HomeMinWidth, _settings.HomeWidth ?? 1100);
        Height = Math.Max(HomeMinHeight, _settings.HomeHeight ?? 760);
        if (_settings.HomeLeft is { } l && _settings.HomeTop is { } t && IsOnScreen(l, t))
        {
            Left = l;
            Top = t;
        }
    }

    private const double HomeMinWidth = 900;
    private const double HomeMinHeight = 620;

    /// <summary>
    /// 保存的窗口位置是否还落在可见屏幕内：外接显示器移除后旧坐标可能跑到屏幕外，
    /// 导致窗口"打开了但看不见"。至少标题栏区域（横向 100px、纵向 40px）要在屏内。
    /// </summary>
    private static bool IsOnScreen(double left, double top)
        => left + 100 > SystemParameters.VirtualScreenLeft
        && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
        && top + 40 > SystemParameters.VirtualScreenTop
        && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

    private void SaveSettings()
    {
        // 首页尺寸只在停在首页时记：工作区的尺寸属于工程，不该覆盖首页的。
        if (_inLibrary)
        {
            _settings.HomeLeft = Left;
            _settings.HomeTop = Top;
            _settings.HomeWidth = Width;
            _settings.HomeHeight = Height;
        }
        _settings.LastProject = _current?.Path;
        _settings.Save();
    }

    /// <summary>当前工程上下文仍等于异步操作捕获的上下文。</summary>
    private bool IsCurrentProject(long generation, ProjectRecord? project)
        => generation == _projectGeneration
        && !_inLibrary
        && project != null
        && ReferenceEquals(_current, project);

    private bool CanApplySessionCallbacks()
        => !_inLibrary
        && _mode == "pyqt"
        && _sessionProjectGeneration == _projectGeneration;

    private bool CanContinueStart(long generation, ProjectRecord project)
        => IsCurrentProject(generation, project) && _mode == "pyqt";

    private long InvalidateProjectOperations()
    {
        _sessionProjectGeneration = -1;
        return ++_projectGeneration;
    }

    // ---------------- 工程选择 / Python 探测 ----------------

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("添加工程");
        AddProjectInteractive();
    }

    /// <summary>
    /// 「添加工程」：选一个**已存在**的文件夹 → 自动分型 → 记进工程库 → 打开。
    /// QScope 不创建工程、不生成代码，只记住并打开别人的目录。
    /// </summary>
    private void AddProjectInteractive()
    {
        var dlg = new OpenFolderDialog { Title = "添加工程（选一个已有的 PyQt 或网页工程文件夹）" };
        var last = _settings.LastProject;
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) dlg.InitialDirectory = last;
        if (dlg.ShowDialog(this) != true) return;

        var kind = DetectKind(dlg.FolderName, out var entry);
        if (kind == null)
        {
            Views.ThemedDialog.Warn(this,
                "QScope · 添加工程",
                "这个文件夹既没有 PyQt 入口 main.py，也没有网页入口"
                + "（index.html / default.html / home.html / main.html）。\n\n"
                + "QScope 只探测已存在的工程，不会替你创建工程。");
            return;
        }
        AddAndOpenProject(dlg.FolderName, kind, entry);
    }

    /// <summary>工程分型：优先 PyQt（main.py），否则看网页入口（统一走 EntryProbe）。</summary>
    private static string? DetectKind(string folder, out string? entry)
        => EntryProbe.Detect(folder, out entry);

    /// <summary>写进工程库（已存在则更新分型/入口）并打开。</summary>
    private void AddAndOpenProject(string folder, string kind, string? entry)
    {
        var rec = ProjectStore.Load(folder) ?? new ProjectRecord
        {
            Path = folder,
            Name = Path.GetFileName(folder.TrimEnd('\\', '/')),
            LastOpened = DateTime.Now,
        };
        rec.Kind = kind;
        if (!string.IsNullOrEmpty(entry)) rec.Entry = entry;
        ProjectStore.Save(rec);
        OpenProjectRecord(ProjectStore.Load(folder)!);
    }

    /// <summary>
    /// 按文件夹自动分型后走工程库流程（保留旧入口的行为：
    /// 含 main.py → PyQt 注入模式；含网页入口 → 网页模式）。
    /// </summary>
    private void DetectAndOpenProject(string folder)
    {
        var kind = DetectKind(folder, out var entry);
        if (kind == null)
        {
            Views.ThemedDialog.Info(this, "QScope",
                "未找到 PyQt 工程入口 main.py，也没有网页入口（index.html / default.html / home.html / main.html）。\n" +
                "请确认选择了正确的工程文件夹。");
            return;
        }
        AddAndOpenProject(folder, kind, entry);
    }

    // ---------------- 工程库（首页） ----------------

    /// <summary>刷新首页卡片与「最近改动」。历史在切离工程后重新读盘，所以刚保存的会立刻出现。</summary>
    private void RefreshLibrary()
    {
        _cards.Clear();
        foreach (var r in ProjectStore.LoadAll()) _cards.Add(new ProjectCard(r));

        bool empty = _cards.Count == 0;
        LibraryEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TxtLibraryHint.Text = empty
            ? "还没有工程，先添加一个"
            : $"{_cards.Count} 个工程 · 点卡片打开，右键可置顶或移除";

        // 最近改动：跨全部工程按时间倒序。像 git log 一样，有时间、有改了哪些。
        _history.Clear();
        foreach (var e in ProjectStore.LoadAllHistory(40)) _history.Add(e);
        HistoryPanel.Visibility = _history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtHistoryHint.Text = _history.Count > 0
            ? $"最近 {_history.Count} 次保存 · 点一行看差异或回退"
            : "";
    }

    /// <summary>
    /// 回首页，等价于「关闭当前工程」：先存工程状态与缩略图，再停会话、卸网页、清空工作区。
    /// 抓缩略图要 await（等探针/浏览器出图），期间界面仍在工作区上，
    /// 用 _leavingToLibrary 挡住重复触发。
    /// </summary>
    private bool _leavingToLibrary;

    /// <summary>离开工程收尾的上限：到点先放行首页，避免被卡住的任务锁死在工程里。</summary>
    private const int LeaveFuseMs = 12000;

    /// <summary>把已放弃等待的任务的异常标记为已观察，避免变成未观察异常。</summary>
    private static void ObserveFault(Task t)
    {
        _ = t.ContinueWith(x => { _ = x.Exception; },
                           TaskContinuationOptions.OnlyOnFaulted);
    }

    private async void ShowLibrary()
    {
        if (_leavingToLibrary) return;
        _leavingToLibrary = true;
        var leavingProject = _current;
        var generation = InvalidateProjectOperations();
        try
        {
            // 保险丝：离开工程里有若干异步收尾（抓缩略图、停目标程序、卸浏览器），
            // 任何一步万一不返回（第三方 API 卡住），用户就会被永久锁在工作区里 ——
            // 窗口还在、点什么都没反应。这里设个上限，到点无论如何先把首页显示出来。
            var leaving = LeaveCurrentProjectAsync(generation, leavingProject);
            var finished = await Task.WhenAny(leaving, Task.Delay(LeaveFuseMs));
            if (finished != leaving)
            {
                AppendLog($"离开工程超过 {LeaveFuseMs / 1000} 秒未收尾完，先显示工程库" +
                          "（后台仍在继续收尾）");
                ObserveFault(leaving);
            }

            // 保险丝放行后，旧收尾可能仍在后台；若期间已打开新工程，不得再把它切回首页。
            if (generation != _projectGeneration) return;
            _inLibrary = true;

            LibraryRoot.Visibility = Visibility.Visible;
            MinWidth = HomeMinWidth;
            MinHeight = HomeMinHeight;
            Width = Math.Max(HomeMinWidth, _settings.HomeWidth ?? 1100);
            Height = Math.Max(HomeMinHeight, _settings.HomeHeight ?? 760);
            if (_settings.HomeLeft is { } l && _settings.HomeTop is { } t && IsOnScreen(l, t))
            {
                Left = l;
                Top = t;
            }
            RefreshLibrary();
        }
        finally { _leavingToLibrary = false; }
    }

    /// <summary>
    /// 离开当前工程。顺序有讲究：缩略图必须在目标进程还活着的时候抓，
    /// 状态要在清空工作区之前存，而耗时的停止动作必须挪出 UI 线程。
    /// </summary>
    private async Task LeaveCurrentProjectAsync(long generation, ProjectRecord? leavingProject)
    {
        if (!IsCurrentProject(generation, leavingProject)) return;
        if (_thumbPending)
            await TryCaptureThumbnailAsync(leavingProject!, generation);
        if (!IsCurrentProject(generation, leavingProject)) return;

        CaptureProjectState(leavingProject);

        // 停目标程序：以前这里是同步 Stop()，UI 线程要干等目标退出（实测至少 ~0.45s，
        // 目标自带退出逻辑时更久），点的瞬间就像卡住了。现在改成异步 + 状态提示。
        if (_session.IsRunning)
        {
            TxtStatusLog.Text = "正在停止目标程序…";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
            if (!IsCurrentProject(generation, leavingProject)) return;
            try { await _session.StopAsync(); } catch { /* ignore */ }
            if (!IsCurrentProject(generation, leavingProject)) return;
        }
        // 网页模式：先卸载页面再摘出可视树，卸载本身也要时间，给个提示
        if (_mode == "web")
        {
            TxtStatusLog.Text = "正在卸载内嵌浏览器…";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
            if (!IsCurrentProject(generation, leavingProject)) return;
        }
        try { _web.Detach(); } catch { /* ignore */ }

        // 浏览器是原生子窗口（HwndHost），不摘出可视树会盖住首页
        BrowserHost.Children.Remove(_browser);
        _browser.Visibility = Visibility.Collapsed;
        BrowserColDef.Width = new GridLength(0);
        BrowserColDef.MinWidth = 0;
        SplitterColDef.Width = new GridLength(0);
        BrowserSplitter.Visibility = Visibility.Collapsed;
        BrowserBorder.Visibility = Visibility.Collapsed;

        _rootList.Clear();
        _expansion.Load(null, null);
        _selected = null;
        _pendingPickId = null;
        PropsPanel.Children.Clear();
        _editorKeys.Clear();   // 面板清空后旧的输入框引用不再有效
        PropsPanel.Children.Add(new TextBlock
        {
            Text = "未选中控件", Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
        });
        PreviewBorder.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        BtnPick.IsChecked = false;
        ResetConnectionVisuals();
        TxtStats.Text = "";
        TxtModeLabel.Text = "";
        TxtProjectName.Text = "未打开工程";
        _changedCount = 0;
        SetBusy(false);
    }

    /// <summary>把当前工作区状态写回当前工程的记录（缩略图单独抓）。</summary>
    private void CaptureProjectState(ProjectRecord? project = null)
    {
        var record = project ?? _current;
        if (record == null) return;
        if (!_inLibrary)
        {
            var ui = record.Ui;
            ui.WindowLeft = Left;
            ui.WindowTop = Top;
            ui.WindowWidth = Width;
            ui.WindowHeight = Height;
            ui.ShowInternal = _showInternal;
            ui.ShowHidden = _showHidden;
            ui.FilterKeyword = TxtSearch.Text;
            ui.TreeExpanded = _expansion.SnapshotIds.ToList();
            ui.TreeExpandedKeys = _expansion.SnapshotKeys.ToList();
            if (_mode == "pyqt")
            {
                record.Stats.Windows = _lastTreeWindows;
                record.Stats.Widgets = _lastTreeWidgets;
            }
            else
            {
                record.Stats.Nodes = CountWebNodes();
            }
        }
        record.PythonExe = _pythonExe;
        record.LastOpened = DateTime.Now;
        ProjectStore.Save(record);
    }

    private int CountWebNodes()
    {
        int n = 0;
        void Walk(Web.WebNode node)
        {
            n++;
            foreach (var k in node.Kids) Walk(k);
        }
        foreach (var r in _web.RootList) Walk(r);
        return n;
    }

    /// <summary>打开工程库里的一个工程。</summary>
    private async void OpenProjectRecord(ProjectRecord rec)
    {
        if (!Directory.Exists(rec.Path))
        {
            Views.ThemedDialog.Warn(this,
                "QScope · 工程库",
                $"工程目录不存在：\n{rec.Path}\n\n"
                + "可能已被移动或删除。可以在卡片上右键「从库中移除（不删文件）」。");
            return;
        }
        // 已经打开着的就是它，不重复处理
        if (!_inLibrary && _current != null && _current.SameAs(rec.Path)) return;
        // 卡片入口通常只在工程库可见，但这里仍做统一保护：任何工程切换都不能静默丢网页/PyQt 改动。
        if (!_inLibrary && _current != null)
        {
            if (!ConfirmLeaveProject()) return;
            var previous = _current;
            var leaveGeneration = InvalidateProjectOperations();
            var leaving = LeaveCurrentProjectAsync(leaveGeneration, previous);
            if (await Task.WhenAny(leaving, Task.Delay(LeaveFuseMs)) != leaving)
                ObserveFault(leaving);
        }

        var generation = InvalidateProjectOperations();
        _current = rec;
        _current.LastOpened = DateTime.Now;
        _current.OpenCount++;
        _inLibrary = false;
        _thumbPending = true;
        _changedCount = 0;
        ClearPyQtUndo();   // 换工程 = 新进程 + 新控件 id：旧撤销栈全部作废

        // ---- 还原该工程自己的界面状态 ----
        _showInternal = rec.Ui.ShowInternal;
        ChkInternal.IsChecked = _showInternal;
        // 「隐藏」也是每工程自己的状态：和 ShowInternal 对称，别只恢复一个
        _showHidden = rec.Ui.ShowHidden;
        ChkHidden.IsChecked = _showHidden;
        TxtSearch.Text = rec.Ui.FilterKeyword ?? "";
        _expansion.Load(rec.Ui.TreeExpanded, rec.Ui.TreeExpandedKeys);
        _pythonExe = rec.Kind == "pyqt"
            ? (File.Exists(rec.PythonExe) ? rec.PythonExe
               : FindVenvPython(rec.Path) ?? FindGlobalPython())
            : null;

        LibraryRoot.Visibility = Visibility.Collapsed;
        TxtProjectName.Text = rec.DisplayName;

        // git 检测（傻瓜机制）：只探测与显示，不拦截任何操作。
        // 探测在后台线程，回来时校验工程代数与工程对象——否则快速切工程时，
        // A 的探测结果会写到 B 的状态栏上。
        RefreshGitStatus(rec, generation);

        if (rec.Ui.WindowWidth is { } w && rec.Ui.WindowHeight is { } h && w > 200 && h > 200)
        {
            // 记住的尺寸要**两面都夹**：只夹下限的话，换了小屏（笔记本/投影）或
            // 之前拖得过高，窗口会超出可用桌面——底部状态栏被挤到屏幕外，用户只能
            // 手动拖回来。上限取工作区的 85%，留出任务栏与呼吸空间。
            var work = SystemParameters.WorkArea;
            Width = Math.Max(720, Math.Min(w, work.Width - 40));
            Height = Math.Max(560, Math.Min(h, work.Height * 0.85));
            if (rec.Ui.WindowLeft is { } l && rec.Ui.WindowTop is { } t && IsOnScreen(l, t))
            {
                Left = l;
                Top = t;
            }
        }

        // force：回首页时已经把浏览器摘出可视树、清空了工作区，
        // 即使 _mode 没变也必须重跑一次挂载与模板切换。
        if (rec.Kind == "web")
        {
            SetMode("web", force: true);
            AppendLog($"打开网页工程：{rec.Path}");
            _ = OpenWebProjectAsync(rec, generation);
        }
        else
        {
            SetMode("pyqt", force: true);
            _workdir = rec.Path;
            TxtWorkdir.Text = _workdir;
            _entry = string.IsNullOrEmpty(rec.Entry) ? "main.py" : rec.Entry;
            if (!File.Exists(Path.Combine(_workdir, _entry))) _entry = "main.py";
            TxtPython.Text = _pythonExe ?? "未找到 python.exe，请点「更改」";
            AppendLog($"打开 PyQt 工程：{rec.Path}");
            AppendLog(_pythonExe != null
                ? $"PyQt 工程 · Python：{_pythonExe}"
                : "未自动找到 Python，请手动选择");
        }
        SyncModeButtons();
        ProjectStore.Save(_current);
    }

    /// <summary>
    /// WebView2 的打开过程不可取消。若旧打开晚于新工程完成，重新打开已经确认完成的当前工程，
    /// 防止旧页面把控制器状态恢复到过期工程；切到库/PyQt 时只做安全 Detach。
    /// </summary>
    private async Task OpenWebProjectAsync(ProjectRecord project, long generation)
    {
        long operation = ++_webOpenOperation;
        try
        {
            if (!IsCurrentProject(generation, project)) return;
            await _web.OpenProjectAsync(project.Path);
            if (IsCurrentProject(generation, project))
            {
                _webSettledOperation = Math.Max(_webSettledOperation, operation);
                return;
            }

            if (_inLibrary || _mode != "web")
            {
                try { _web.Detach(); } catch { /* ignore */ }
                return;
            }

            // 只有较新的打开已经完成时才重放；若它还在进行，最终会自行覆盖旧结果。
            if (_webSettledOperation > operation && _current is { Kind: "web" } current)
                _ = OpenWebProjectAsync(current, _projectGeneration);
        }
        catch (Exception ex)
        {
            if (IsCurrentProject(generation, project))
                AppendLog("打开网页工程失败：" + ex.Message);
        }
    }

    /// <summary>抓一张工程缩略图（每个工程每次打开只抓一次，成为首页卡片封面）。</summary>
    private async Task TryCaptureThumbnailAsync(ProjectRecord project, long generation)
    {
        if (!IsCurrentProject(generation, project)) return;
        _thumbPending = false;
        try
        {
            var path = ProjectStore.ThumbnailPath(project.Path);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            bool ok = _mode == "web"
                ? await _web.CaptureThumbnailAsync(path)
                : await _session.CaptureThumbnailAsync(path, timeoutMs: 3000);
            if (ok && IsCurrentProject(generation, project)) AppendLog("已更新工程缩略图");
        }
        catch { /* 缩略图失败不影响使用 */ }
    }

    /// <summary>
    /// 回首页前的确认。改动只活在目标进程的内存里，停掉进程就没了 ——
    /// 所以有未保存改动时必须让用户明确决定，不能静默丢弃。
    /// </summary>
    private bool ConfirmLeaveProject()
    {
        if (_inLibrary || _current == null) return true;

        if (_mode == "web")
            return _web.ChangesCount <= 0 || _web.ConfirmDetach();

        if (_changedCount > 0)
        {
            bool discard = Views.ThemedDialog.Confirm(this,
                "QScope · 返回工程库",
                $"目标程序里有 {_changedCount} 个控件还没保存到源码。\n\n"
                + "返回工程库会停止目标程序，这些改动会丢失（源码不受影响）。\n\n"
                + "建议先点【保存修改到源码】再返回。确定要放弃这些改动吗？",
                okText: "放弃并返回", danger: true);
            if (!discard) return false;
        }
        return true;
    }

    private void BtnHome_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("返回工程库");

        if (!ConfirmLeaveProject()) return;
        ShowLibrary();
    }

    private void BtnAddProject_Click(object sender, RoutedEventArgs e) => AddProjectInteractive();

    /// <summary>点「最近改动」里的一行 → 打开差异详情（同时提供回退）。</summary>
    /// <summary>
    /// 撤销上一条改动。网页模式走页面的单步撤销，PyQt 模式走快照回放。
    /// 抽成方法是为了让 Ctrl+Z 和菜单「编辑 → 撤销上一条改动」共用同一条路径
    /// （两处各写一遍，迟早会分叉）。
    /// </summary>
    private void UndoLastChange()
    {
        if (_inLibrary || _current == null) return;
        Services.Telemetry.Track("撤销改动");
        if (_mode == "web") _ = _web.UndoLastChangeAsync();
        else UndoPyQtLastChange();
    }

    // ==================== 菜单（标题栏下方那条） ====================
    // 菜单只做"入口"，真正的逻辑全在原有按钮处理器里——不复制一份，
    // 免得以后按钮改了、菜单还是老行为。

    private void MenuOpenProject_Click(object sender, RoutedEventArgs e) => BtnBrowse_Click(sender, e);

    private void MenuPick_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("拾取元素");

        if (!BtnPick.IsEnabled) return;
        BtnPick.IsChecked = !(BtnPick.IsChecked == true);   // 触发 Checked/Unchecked，复用原逻辑
    }

    private void MenuToggleInternal_Click(object sender, RoutedEventArgs e)
        => ChkInternal.IsChecked = !(ChkInternal.IsChecked == true);

    private void MenuToggleHidden_Click(object sender, RoutedEventArgs e)
        => ChkHidden.IsChecked = !(ChkHidden.IsChecked == true);

    private void MenuAbout_Click(object sender, RoutedEventArgs e) => Views.AboutDialog.Show(this);

    private void MenuMcp_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("打开MCP接入窗口");
        // 把真实安装位置传进去：窗口里生成的启动命令与客户端配置必须是能直接用的
        // （旧版写死 `QScope.exe --mcp`，用户照抄必然连不上）。没有打开工程时
        // _pythonExe 为空，退回到自动探测到的全局解释器。
        Views.McpDialog.Show(this, _agentDir, _pythonExe ?? FindGlobalPython());
    }

    /// <summary>打开「工具」菜单时把勾选态与磁盘上的设置对齐（别让菜单说谎）。</summary>
    private void ToolsMenu_Opened(object sender, RoutedEventArgs e)
    {
        try { MenuGitAutoCommit.IsChecked = Services.AppSettings.Load().GitAutoCommit; }
        catch { /* 读不到就保持原状 */ }
    }

    /// <summary>
    /// 「保存后自动提交到 git」开关：即时落盘。
    /// 默认关闭——自动提交会往用户的版本历史里写 commit，属于用户没要求就别做的事。
    /// </summary>
    private void MenuGitAutoCommit_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("切换git自动提交");
        bool on = MenuGitAutoCommit.IsChecked;
        try
        {
            var cfg = Services.AppSettings.Load();
            cfg.GitAutoCommit = on;
            bool saved = cfg.Save();
            AppendLog(on
                ? "已开启：保存回写成功后自动提交**本次改动的文件**（不碰暂存区其它内容）"
                : "已关闭：保存回写后不再自动提交 git");
            // 开关点了但没落盘 = 下次启动又变回去，必须当场说，不能只写进日志文件
            if (!saved) AppendLog("注意：这个开关没能写进 settings.json，重启后会回到旧值");
        }
        catch (Exception ex)
        {
            AppendLog("保存 git 开关失败：" + ex.Message);
        }
        RefreshGitStatus();
    }

    /// <summary>
    /// 探测工程的 git 状态并显示在状态栏。探测本身要起进程（where / git --version），
    /// 必须离开 UI 线程；回来时用代数 + 对象双重校验，迟到的旧结果直接丢弃。
    /// </summary>
    private void RefreshGitStatus(ProjectRecord? project = null, long? generation = null)
    {
        var target = project ?? _current;
        if (target == null) return;
        long gen = generation ?? _projectGeneration;
        _ = Task.Run(() =>
        {
            var (hasRepo, gitOk, _) = Services.GitIntegration.Detect(target.Path);
            Dispatcher.Invoke(() =>
            {
                if (_inLibrary) return;
                if (gen != _projectGeneration || !ReferenceEquals(_current, target)) return;
                TxtGitStatus.Text = hasRepo
                    ? (gitOk ? "git ✓" : "git 仓库（未找到 git 命令）")
                    : "git 未检测";
                TxtGitStatus.Foreground = hasRepo && gitOk
                    ? System.Windows.Media.Brushes.LightGreen
                    : System.Windows.Media.Brushes.Gray;
            });
        });
    }

    private void MenuShortcuts_Click(object sender, RoutedEventArgs e) => Views.ShortcutsDialog.Show(this);

    // ---------------- 复制 / 粘贴样式 ----------------

    /// <summary>
    /// 样式剪贴板。键用两侧通用的名字：复制时各自从自己的模型里读，
    /// 粘贴时各自翻译成自己的命令（PyQt → SETMANY，网页 → ApplySet 批量），
    /// 剪贴板里不掺任何模式细节。
    /// </summary>
    private sealed record StyleClip(string Source, List<KeyValuePair<string, string>> Items);
    private StyleClip? _styleClip;

    private static KeyValuePair<string, string> Kv(string key, string value) => new(key, value);

    /// <summary>
    /// 提取"外观"类属性。**刻意不复制尺寸与边距**：把 A 的 40×24、8px 边距搬到 B 上，
    /// 那不是"样式像"，那是把布局一起搬过去——多数时候是破坏而不是想要的效果。
    /// </summary>
    private List<KeyValuePair<string, string>>? CollectStyleClip()
    {
        var items = new List<KeyValuePair<string, string>>();
        if (_mode == "qt")
        {
            var n = _selected;
            if (n == null) return null;
            var f = n.Font;
            if (f != null)
            {
                // 文字颜色只认 fg（QSS color 通道，与面板「文字颜色」同一条路）
                if (!string.IsNullOrWhiteSpace(n.Fg)) items.Add(Kv("fg", n.Fg));
                if (f.Size > 0) items.Add(Kv("fontSize", f.Size.ToString()));
                if (!string.IsNullOrWhiteSpace(f.Family)) items.Add(Kv("fontFamily", f.Family));
                items.Add(Kv("bold", f.Bold ? "1" : "0"));
                items.Add(Kv("italic", f.Italic ? "1" : "0"));
                items.Add(Kv("underline", f.Underline ? "1" : "0"));
            }
            if (!string.IsNullOrWhiteSpace(n.Bg)) items.Add(Kv("bg", n.Bg));
            if (n.Alignment is { } al) items.Add(Kv("alignment", al.ToString()));
            if (!string.IsNullOrWhiteSpace(n.Radius)) items.Add(Kv("radius", n.Radius));
            if (!string.IsNullOrWhiteSpace(n.HoverBg)) items.Add(Kv("hoverBg", n.HoverBg));
            if (!string.IsNullOrWhiteSpace(n.HoverFg)) items.Add(Kv("hoverFg", n.HoverFg));
        }
        else if (_mode == "web")
        {
            var n = _web.SelectedNode;
            if (n == null) return null;
            var s = n.Style;
            if (!string.IsNullOrWhiteSpace(s.Color)) items.Add(Kv("color", s.Color));
            if (!string.IsNullOrWhiteSpace(s.Background)
                && !string.Equals(s.Background, "transparent", StringComparison.OrdinalIgnoreCase))
                items.Add(Kv("background-color", s.Background));
            if (s.FontSize > 0) items.Add(Kv("font-size", s.FontSize.ToString("0.##") + "px"));
            if (!string.IsNullOrWhiteSpace(s.FontFamily)) items.Add(Kv("font-family", s.FontFamily));
            items.Add(Kv("font-weight", s.Bold ? "bold" : "normal"));
            items.Add(Kv("font-style", s.Italic ? "italic" : "normal"));
            // computed 的 text-align 可能是 start/end，统一归一成 left/right 再复制
            var ta = (s.TextAlign ?? "").Trim().ToLowerInvariant();
            if (ta is "left" or "center" or "right" or "justify") items.Add(Kv("text-align", ta));
            else if (ta == "start") items.Add(Kv("text-align", "left"));
            else if (ta == "end") items.Add(Kv("text-align", "right"));
            if (s.BorderWidth > 0) items.Add(Kv("border-width", s.BorderWidth.ToString("0.##") + "px"));
            if (!string.IsNullOrWhiteSpace(s.BorderStyle)
                && !string.Equals(s.BorderStyle, "none", StringComparison.OrdinalIgnoreCase))
                items.Add(Kv("border-style", s.BorderStyle));
            if (!string.IsNullOrWhiteSpace(s.BorderColor)) items.Add(Kv("border-color", s.BorderColor));
            if (s.BorderRadius > 0) items.Add(Kv("border-radius", s.BorderRadius.ToString("0.##") + "px"));
            if (s.Opacity < 0.999) items.Add(Kv("opacity", s.Opacity.ToString("0.##")));
            if (!string.IsNullOrWhiteSpace(s.ZIndex)) items.Add(Kv("z-index", s.ZIndex));
            if (!string.IsNullOrWhiteSpace(s.Cursor)) items.Add(Kv("cursor", s.Cursor));
            if (!string.IsNullOrWhiteSpace(s.BackgroundImage)
                && !string.Equals(s.BackgroundImage, "none", StringComparison.OrdinalIgnoreCase))
                items.Add(Kv("background-image", s.BackgroundImage));
        }
        return items;
    }

    private void MenuCopyStyle_Click(object sender, RoutedEventArgs e)
    {
        var items = CollectStyleClip();
        if (items == null)
        {
            AppendLog("先选中一个控件（或网页元素），再复制样式");
            return;
        }
        if (items.Count == 0)
        {
            AppendLog("这个节点没有可复制的外观属性");
            return;
        }
        string source = _mode == "qt"
            ? (string.IsNullOrWhiteSpace(_selected?.Name) ? _selected?.Role ?? "控件" : _selected!.Name)
            : $"{_web.SelectedNode?.Tag}#{_web.SelectedNode?.IdAttr}";
        _styleClip = new StyleClip(source, items);
        AppendLog($"已复制 {items.Count} 项外观样式（来自 {source}）：{string.Join(" / ", items.Select(i => i.Key))}");
    }

    private async void MenuPasteStyle_Click(object sender, RoutedEventArgs e)
    {
        if (_styleClip == null)
        {
            AppendLog("样式剪贴板是空的：先选中来源控件，点「编辑 → 复制样式」");
            return;
        }
        var items = _styleClip.Items;
        if (_mode == "qt")
        {
            var n = _selected;
            if (n == null)
            {
                AppendLog("先选中要套样式的控件");
                return;
            }
            // 一次 SETMANY 只重抓一次树：逐条 SET 会把 N 次全树 dump 排在 UI 线程上
            var json = System.Text.Json.JsonSerializer.Serialize(
                items.Select(i => new[] { i.Key, i.Value }));
            _session.SendCommand($"SETMANY:{n.Id[1..]}:{json}");
            AppendLog($"粘贴 {items.Count} 项样式 → {n.Name}（来自 {_styleClip.Source}）");
        }
        else if (_mode == "web")
        {
            var target = _web.SelectedNode;
            if (target == null)
            {
                AppendLog("先选中要套样式的元素");
                return;
            }
            string name = $"{target.Tag}#{target.IdAttr}";
            int applied = await _web.PasteStyleAsync(items);
            AppendLog($"粘贴 {applied} 项样式 → {name}（来自 {_styleClip.Source}）");
        }
    }

    /// <summary>
    /// 「按网址打开」：dev server / 远程页面的只读会话。
    ///
    /// 会话不写工程库（ProjectRecord.Path 为空，ProjectStore.Save 会直接跳过）——
    /// dev server 的端口常常是临时的，把它记进库只会在首页堆一排点不开的卡片。
    /// 换出当前工程时走的仍是同一套 Leave 流程，保证浏览器/未保存改动都收干净。
    /// </summary>
    private async void MenuOpenUrl_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("按网址打开");
        var url = Views.UrlOpenDialog.Show(this);
        if (string.IsNullOrWhiteSpace(url)) return;

        if (!_inLibrary && _current != null)
        {
            if (!ConfirmLeaveProject()) return;
            var previous = _current;
            var leaveGeneration = InvalidateProjectOperations();
            var leaving = LeaveCurrentProjectAsync(leaveGeneration, previous);
            if (await Task.WhenAny(leaving, Task.Delay(LeaveFuseMs)) != leaving)
                ObserveFault(leaving);
        }

        var generation = InvalidateProjectOperations();
        // 合成一条"临时工程"记录：树/属性面板/按钮可用性都依赖 _current 非空，
        // 但它的 Path 是空的，所以永远不会落进工程库。
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority : url;
        _current = new ProjectRecord { Path = "", Name = "网址 · " + host, Kind = "web", Entry = url };
        _inLibrary = false;
        _thumbPending = false;          // 网址会话不抓工程封面
        _changedCount = 0;
        ClearPyQtUndo();

        LibraryRoot.Visibility = Visibility.Collapsed;
        TxtProjectName.Text = _current.DisplayName;
        SetMode("web", force: true);
        AppendLog($"打开网址（只读会话）：{url}");
        AppendLog("这个会话不回写源码：页面能实时改，改动只在浏览器里");
        _ = OpenWebUrlAsync(url, generation);
    }

    /// <summary>
    /// 按网址打开网页视图。与 OpenWebProjectAsync 一样要防"旧打开晚于新打开返回"：
    /// WebView2 的导航无法取消，只能用操作序号 + 工程代数判定结果是否还属于当前会话。
    /// </summary>
    private async Task OpenWebUrlAsync(string url, long generation)
    {
        long operation = ++_webOpenOperation;
        try
        {
            if (!IsCurrentProject(generation, _current)) return;
            if (!await _web.OpenUrlAsync(url)) return;
            if (!IsCurrentProject(generation, _current)) return;
            _webSettledOperation = Math.Max(_webSettledOperation, operation);
        }
        catch (Exception ex)
        {
            AppendLog("打开网址失败：" + ex.Message);
        }
    }

    private void MenuUndo_Click(object sender, RoutedEventArgs e) => UndoLastChange();

    /// <summary>
    /// 视图菜单展开时同步勾选态。菜单项是 IsCheckable 的，但真实状态挂在两个
    /// CheckBox 上——不在这里同步，用户会看到"勾着但实际没开"。
    /// </summary>
    private void ViewMenu_Opened(object sender, RoutedEventArgs e)
    {
        MenuItemInternal.IsChecked = ChkInternal.IsChecked == true;
        MenuItemHidden.IsChecked = ChkHidden.IsChecked == true;
    }

    private void HistoryRow_Click(object sender, RoutedEventArgs e)
    {
        ChangeEntry? entry = null;
        if (sender is FrameworkElement fe && fe.DataContext is ChangeEntry ce) entry = ce;
        if (entry == null) return;

        var dlg = new HistoryDialog(entry) { Owner = this };
        dlg.ShowDialog();
        // 回退会改动源码，历史列表里的信息（文件是否还在等）可能已变，刷新一下
        RefreshLibrary();
    }

    // ---- 卡片交互（DataContext 就是 ProjectCard） ----

    private void ProjectCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ProjectCard card)
            OpenProjectRecord(card.Record);
    }

    private static ProjectCard? CardOf(object sender)
        => (sender as FrameworkElement)?.DataContext as ProjectCard;

    private void CardMenu_Open(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is { } c) OpenProjectRecord(c.Record);
    }

    private void CardMenu_Pin(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } c) return;
        c.Record.Pinned = !c.Record.Pinned;
        ProjectStore.Save(c.Record);
        RefreshLibrary();
    }

    private void CardMenu_Reveal(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } c) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = '"' + c.Record.Path + '"',
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { AppendLog("打开资源管理器失败：" + ex.Message); }
    }

    private void CardMenu_Remove(object sender, RoutedEventArgs e)
    {
        if (CardOf(sender) is not { } c) return;
        bool remove = Views.ThemedDialog.Confirm(this,
            "QScope · 工程库",
            $"从工程库移除「{c.Name}」？\n\n"
            + "只删除 QScope 里的这条记录（含缩略图）。\n"
            + "你的工程文件、源码、以及 QScope 的备份目录都不会被改动。",
            okText: "移除");
        if (!remove) return;
        ProjectStore.Delete(c.Record.Path);
        if (_inLibrary && _current != null && _current.SameAs(c.Record.Path)) _current = null;
        RefreshLibrary();
    }

    // ---------------- 模式切换 ----------------

    /// <summary>
    /// 切换 PyQt / 网页模式。同一时刻只打开一个工程；
    /// 控件树与属性面板全程复用（切数据源与模板），网页模式仅额外在最右展开内嵌浏览器列。
    /// 浏览器是 HwndHost（Win32 子窗口）：PyQt 模式必须整体移出可视树，
    /// 只靠 Visibility/列宽收起会留下黑色残影盖住 WPF 内容。
    /// </summary>
    private void SetMode(string mode) => SetMode(mode, force: false);

    private void SetMode(string mode, bool force)
    {
        // force：从首页进工程时要强制重跑一次。回首页会把浏览器摘出可视树、
        // 清空树与选中，此时 _mode 可能仍是上次的值，不能因为"模式没变"就跳过。
        if (_mode == mode && !force) return;
        _mode = mode;
        bool web = mode == "web";

        // ---- 浏览器列：动态挂载/移除（先于树切换，避免布局竞态） ----
        if (web)
        {
            if (!BrowserHost.Children.Contains(_browser))
                BrowserHost.Children.Add(_browser);
            _browser.Visibility = Visibility.Visible;
            BrowserColDef.MinWidth = 320;   // 拖动下限
            SplitterColDef.Width = new GridLength(6);
            BrowserSplitter.Visibility = Visibility.Visible;
            BrowserBorder.Visibility = Visibility.Visible;
            // 列宽按比例给（见 ApplyBrowserRatio），不再是固定 560px：
            // 固定像素会让浏览器列在窗口变宽时不跟着长，看着"比例不对"。
            ApplyBrowserRatio();
        }
        else
        {
            // 卸载网页：只移出可视树不够，旧页面仍在后台跑并继续推送事件
            // （会覆盖状态栏统计、清空搜索框），渲染进程也一直占内存。
            _web.Detach();
            BrowserHost.Children.Remove(_browser);   // 彻底移出可视树，根除黑色残影
            _browser.Visibility = Visibility.Collapsed;
            BrowserColDef.Width = new GridLength(0);
            BrowserColDef.MinWidth = 0;
            SplitterColDef.Width = new GridLength(0);
            BrowserSplitter.Visibility = Visibility.Collapsed;
            BrowserBorder.Visibility = Visibility.Collapsed;
            // 属性面板收回全部剩余宽度（浏览器的比例不再占用它）
            PropsColDef.Width = new GridLength(1, GridUnitType.Star);
        }

        // 按当前模式的内容算最小宽度，并且只在装不下时放大。
        // 以前这里是「切回 PyQt 就把宽度夹到 820」的硬编码：那会在重新打开工程时
        // 把用户存过的更宽布局改掉（保存回去就成了 820）。窗口宽度现在属于每个工程，
        // 工具只负责保证「装得下」。
        FitWindowToMode();

        // ---- 同一棵树：切数据源与模板（ItemContainerStyle 两边字段同名，共用） ----
        if (web)
        {
            Tree.ItemsSource = _web.RootList;
            Tree.ItemTemplate = (DataTemplate)Resources["WebTreeTemplate"];
        }
        else
        {
            Tree.ItemsSource = _rootList;
            Tree.ItemTemplate = (DataTemplate)Resources["PyQtTreeTemplate"];
        }

        // ---- 按钮与文案 ----
        // 网页模式没有目标进程：启动/停止无意义，交给绑定链禁用。
        // 拾取/重抓的可用性必须在这里按模式重新判定——它们原先只在 SetRunning()
        // 里跟随会话状态赋值，导致「跑过 PyQt 会话 → 停止 → 打开网页工程」后
        // 顶部拾取/重抓仍停在禁用态。
        // ---- 过滤勾选框的按模式显隐 ----
        // 「内部」只对 PyQt 有意义（Qt 内部窗口）；DOM 没有这个概念，
        // 网页模式下隐藏该勾选框，别再留一个点了没反应的死控件。
        ChkInternal.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
        // 「隐藏」两边都有意义：网页模式过滤 display:none / 0×0 元素（见
        // HiddenFilter_Changed → WebModeController.ApplyFilter）。
        IconDiscard.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        SyncModeButtons();
        TxtModeLabel.Text = web ? "网页工程模式（右侧为内嵌浏览器）" : "PyQt 模式";
        TxtStats.Text = "";
        TxtTreeHint.Text = web
            ? "网页工程已在右侧内嵌浏览器打开。点树定位、开拾取点选元素，改动实时生效。"
            : "选择工程文件夹后点「启动注入」。探针通过 PYTHONPATH 自动挂载，不改目标工程任何文件。";

        if (web)
        {
            DotState.Fill = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
            TxtState.Text = "未打开工程";
            PreviewBorder.Visibility = Visibility.Visible;   // 网页模式启用元素预览区（选中元素后显示截图）
            PreviewImage.Source = null;
            PreviewLabel.Text = "选中元素后此处显示其预览";
        }
        else
        {
            DotState.Fill = _session.IsRunning ? OkBrush : (Brush)FindResource("TextDimBrush");
            TxtState.Text = _session.IsRunning ? "已注入，正在探测" : "未连接";
            // 属性面板可能残留网页内容：无选中时清掉恢复 PyQt 空态；
            // 有选中则恢复树选中与属性面板（ItemsSource 刚被换过）
            if (_selected == null)
            {
                PropsPanel.Children.Clear();
        _editorKeys.Clear();   // 面板清空后旧的输入框引用不再有效
                PropsPanel.Children.Add(new TextBlock
                {
                    Text = "未选中控件", Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
                });
                PreviewBorder.Visibility = Visibility.Collapsed;  // 清掉网页元素预览残留
                PreviewImage.Source = null;
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _syncingFromProbe = true;
                    SelectNodeInView(_selected);
                    _syncingFromProbe = false;
                    if (_selected.PropsDirty) RenderProps(_selected);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        UpdateSaveLabel();
    }

    /// <summary>
    /// 浏览器列占（浏览器 + 属性面板）宽度的比例。默认 0.45。
    /// </summary>
    private double _browserRatio = 0.45;

    /// <summary>把当前比例应用到两列的宽度上（都用 Star，窗口变宽时才会按比例一起长）。</summary>
    private void ApplyBrowserRatio()
    {
        double r = Math.Clamp(_browserRatio, 0.15, 0.8);
        BrowserColDef.Width = new GridLength(r, GridUnitType.Star);
        PropsColDef.Width = new GridLength(1 - r, GridUnitType.Star);
    }

    /// <summary>
    /// 用户拖过分隔条后，把结果**换算成比例**再写回，而不是留成固定像素。
    /// GridSplitter 拖动后会把 Star 列写成绝对值，不换算的话拖一次就再也不随窗口
    /// 缩放了 —— 那正是"比例不对"的由来。
    /// </summary>
    private void CaptureBrowserRatio()
    {
        if (_mode != "web") return;
        double props = PropsColDef.ActualWidth;
        double browser = BrowserColDef.ActualWidth;
        double total = props + browser;
        if (total <= 1) return;

        _browserRatio = Math.Clamp(browser / total, 0.15, 0.8);
        _settings.BrowserColRatio = _browserRatio;
        _settings.Save();   // 记不住列宽只是下次开窗回到默认，不值得打扰用户；失败已由 Save 内部留痕
        ApplyBrowserRatio();
    }

    /// <summary>
    /// 按当前模式的**实际布局**算窗口最小宽度，且只在装不下时放大 —— 绝不主动收窄。
    ///
    /// 各列的宽度直接从列定义上读，不写死数字：图标栏 + 树列 + 属性列最小宽 +
    /// 分隔条 + 浏览器列下限，再加一点边框/滚动条余量。
    /// 这样以后调 XAML 的列宽时这里会自动跟上，不会再出现"改了列宽忘了改门槛"。
    /// </summary>
    private void FitWindowToMode()
    {
        double chrome = 24;   // 窗口边框 + 树/属性面板滚动条的余量
        double needed = IconBar.Width
                        + TreeColDef.Width.Value
                        + PropsColDef.MinWidth
                        + SplitterColDef.Width.Value
                        + BrowserColDef.MinWidth
                        + chrome;

        MinWidth = needed;
        if (Width < needed) Width = needed;
    }

    /// <summary>
    /// 按当前模式与会话状态统一刷新「启动/停止/重抓/拾取」的可用性。
    /// 单一入口，避免各处在模式切换与进程状态变化之间漏掉某一个按钮。
    /// </summary>
    private void SyncModeButtons()
    {
        if (_mode == "web")
        {
            bool ready = _web.IsActive;   // 工程未打开/打开失败时不可拾取（网址会话同样可拾取）
            BtnStart.IsEnabled = false;
            BtnStop.IsEnabled = false;
            BtnRefresh.IsEnabled = ready;
            BtnPick.IsEnabled = ready;
        }
        else
        {
            bool running = _session.IsRunning;
            BtnStart.IsEnabled = !running;
            BtnStop.IsEnabled = running;
            BtnRefresh.IsEnabled = running;
            BtnPick.IsEnabled = running;
        }
    }

    /// <summary>
    /// 「保存修改」按钮文案 + 启用状态（随模式语义不同）：
    /// 网页模式 = 有未保存改动即可保存（由 WebModeController 的 ChangesChanged 驱动）；
    /// PyQt 模式 = 有选中控件即可保存（由树选中事件驱动，这里不动 IsEnabled）。
    /// </summary>
    private void UpdateSaveLabel()
    {
        if (_mode == "web")
        {
            int n = _web.ChangesCount;
            BtnSaveAll.IsEnabled = n > 0;   // 关键：改动出现时必须点亮保存按钮
            IconDiscard.IsEnabled = n > 0;
            // 网址会话没有可写的源码：按钮永远点不亮，那就把「为什么」写在按钮上，
            // 不然用户只会觉得保存坏了
            IconSaveLabel.Text = !_web.CanRecordSourceChanges
                ? "只读会话"
                : (n > 0 ? $"保存修改({n})" : "保存修改");
        }
        else
        {
            IconDiscard.IsEnabled = false;
            IconSaveLabel.Text = "保存修改";
        }
    }

    // ---------------- 浏览器视口预设 ----------------

    private void CmbViewport_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => ApplyViewport();

    /// <summary>
    /// 应用当前选中的视口预设：自适应 = 铺满浏览器列；
    /// 固定尺寸 = 按预设宽高显示（居中顶置），列宽/高度不够时按比例缩小（ZoomFactor）整幅预览。
    /// </summary>
    private void ApplyViewport()
    {
        if (CmbViewport.SelectedItem is not ViewportOption opt) return;
        if (_mode != "web") return;
        var core = _browser.CoreWebView2;
        if (core == null) return;   // 浏览器未就绪：PageReady / 布局变化时会再次触发

        // 缩放交给 CDP 的 scale（见 WebViewport 注释）：不要再设 ZoomFactor ——
        // 两者会叠加，页面真实的布局宽度会变成「预设 ÷ 缩放」，
        // 1280×800 这种横版预设就完全失效（实测按 3919px 排版）。
        double scale = Web.WebViewport.ComputeZoom(BrowserHost.ActualWidth, opt.Width);
        try { _browser.ZoomFactor = 1.0; } catch { /* 未就绪忽略 */ }

        if (Web.WebViewport.ZoomClampedLow(BrowserHost.ActualWidth, opt.Width))
            AppendLog($"预览区太窄（{BrowserHost.ActualWidth:F0}px），" +
                      $"「{opt.Name}」已被压到最小缩放，右侧会看不全。把浏览器列拖宽一些即可。");

        // CDP 设备模拟：改真正的布局视口（media query / vw / 响应式断点真实响应），
        // 并用 scale 把整幅模拟视口缩放到预览区宽度。
        // 0 宽 = 清除覆盖恢复自适应
        string json = Web.WebViewport.BuildDeviceMetricsJson(opt.Width, opt.Height, scale);
        _ = core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", json)
            .ContinueWith(t =>
            {
                if (t.IsFaulted)
                    Dispatcher.Invoke(() => AppendLog("视口模拟设置失败：" +
                        t.Exception?.GetBaseException().Message));
            });
    }

    private void BtnPython_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 python.exe",
            Filter = "Python|python.exe|可执行文件|*.exe",
        };
        if (dlg.ShowDialog(this) == true)
        {
            _pythonExe = dlg.FileName;
            TxtPython.Text = _pythonExe;
        }
    }

    /// <summary>工程内虚拟环境候选目录（.venv 优先）。</summary>
    private static readonly string[] VenvDirs = { ".venv", "venv", "env" };

    private static string? FindVenvPython(string workdir)
    {
        foreach (var dir in VenvDirs)
        {
            var p = Path.Combine(workdir, dir, "Scripts", "python.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// 全局 Python 探测，按可靠性依次尝试：
    /// 1) 注册表 PythonCore 安装信息（HKCU 用户级优先，再 HKLM）；
    /// 2) 常见安装目录枚举（%LOCALAPPDATA%\Programs\Python\Python3xx、C:\Python3xx），取最高版本；
    /// 3) py launcher（py -3）；
    /// 4) PATH 中的 python.exe（用 where.exe 查找，排除 Microsoft Store 占位 stub）。
    /// </summary>
    private static string? FindGlobalPython()
        => FindPythonFromRegistry()
           ?? FindPythonFromCommonDirs()
           ?? FindPythonFromPyLauncher()
           ?? FindPythonFromPath();

    private static string? FindPythonFromRegistry()
    {
        string[] subPaths = { @"SOFTWARE\Python\PythonCore", @"SOFTWARE\WOW6432Node\Python\PythonCore" };
        foreach (var sub in subPaths)
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using var root = hive.OpenSubKey(sub);
                    if (root == null) continue;
                    var versions = root.GetSubKeyNames()
                        .Select(name => Version.TryParse(name, out var v) ? (name, ver: (Version?)v) : (name, ver: null))
                        .Where(x => x.ver != null)
                        .OrderByDescending(x => x.ver)
                        .Select(x => x.name)
                        .ToList();
                    foreach (var ver in versions)
                    {
                        using var install = root.OpenSubKey($"{ver}\\InstallPath");
                        var exe = install?.GetValue("ExecutablePath") as string;
                        if (string.IsNullOrEmpty(exe))
                        {
                            var dir = install?.GetValue(null) as string; // InstallPath 默认值 = 安装目录
                            if (!string.IsNullOrEmpty(dir)) exe = Path.Combine(dir!, "python.exe");
                        }
                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe)) return exe;
                    }
                }
                catch { /* 注册表不可用时继续下一种探测 */ }
            }
        }
        return null;
    }

    private static string? FindPythonFromCommonDirs()
    {
        var roots = new List<string>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
            roots.Add(Path.Combine(localAppData, "Programs", "Python"));
        try
        {
            roots.AddRange(Directory.GetDirectories(@"C:\", "Python3*"));
        }
        catch { /* C:\ 不可读时忽略 */ }

        var found = new List<(Version? Version, string Exe)>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(root, "Python3*"); }
            catch { continue; }
            foreach (var sub in subDirs)
            {
                var exe = Path.Combine(sub, "python.exe");
                if (File.Exists(exe)) found.Add((ParsePythonDirVersion(sub), exe));
            }
        }
        return found.OrderByDescending(x => x.Version).Select(x => x.Exe).FirstOrDefault();
    }

    /// <summary>Python313 → 3.13；无法解析返回 null（排在最后）。</summary>
    private static Version? ParsePythonDirVersion(string dir)
    {
        var name = Path.GetFileName(dir);
        var digits = name.StartsWith("Python") ? name["Python".Length..] : "";
        if (digits.Length >= 2
            && int.TryParse(digits[..1], out var major)
            && int.TryParse(digits[1..], out var minor))
            return new Version(major, minor);
        return null;
    }

    private static string? FindPythonFromPyLauncher()
    {
        var launcher = WhereExecutable("py.exe");
        if (launcher == null)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var guess = Path.Combine(localAppData, "Programs", "Python", "Launcher", "py.exe");
            if (File.Exists(guess)) launcher = guess;
        }
        if (launcher == null) return null;
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = launcher,
                Arguments = "-3 -c \"import sys; print(sys.executable)\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return null;
            using (p)
            {
                // 先读完两个管道再等退出，避免大输出时互相阻塞
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(4000))
                {
                    try { p.Kill(true); } catch { /* ignore */ }
                    return null;
                }
                var s = stdoutTask.GetAwaiter().GetResult().Trim();
                return !string.IsNullOrEmpty(s) && File.Exists(s) ? s : null;
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static string? FindPythonFromPath()
    {
        // where.exe 只查找不执行，不会触发 Microsoft Store 的 python 占位 stub
        var hits = WhereExecutableAll("python.exe");
        foreach (var path in hits)
        {
            if (path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>用 where.exe 在 PATH 中查找可执行文件，返回首个存在的结果。</summary>
    private static string? WhereExecutable(string exeName)
        => WhereExecutableAll(exeName).FirstOrDefault(File.Exists);

    private static List<string> WhereExecutableAll(string exeName)
    {
        var result = new List<string>();
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = exeName,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return result;
            using (p)
            {
                // 先读完输出再等退出：反过来可能在管道写满时与子进程互相等待
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var raw in output.Split(new[] { '\r', '\n' },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    var path = raw.Trim();
                    if (!string.IsNullOrEmpty(path)) result.Add(path);
                }
            }
        }
        catch { /* ignore */ }
        return result;
    }

    // ---------------- 启动 / 停止 / 重抓 / 拾取 ----------------

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("启动注入");

        // 启动流程现在跨 await（后台线程跑语法检查 / 清理 / 注入），
        // 必须挡住在途期间的重复点击，否则会并发走两次 Start。
        if (_starting) return;
        if (_mode != "pyqt" || _current == null) return;
        if (string.IsNullOrEmpty(_workdir) || !Directory.Exists(_workdir))
        {
            Views.ThemedDialog.Info(this, "QScope", "请先选择工程文件夹");
            return;
        }
        if (string.IsNullOrEmpty(_pythonExe) || !File.Exists(_pythonExe))
        {
            Views.ThemedDialog.Warn(this, "QScope", "未找到可用的 python.exe，请点「更改」选择");
            return;
        }
        if (string.IsNullOrEmpty(_agentDir))
        {
            Views.ThemedDialog.Error(this, "QScope · 启动注入",
                "agent 探针目录缺失，无法注入。\n\n"
                + "如果是自己拷贝出来的版本，请确认 exe 旁边（或上几层目录）有 agent\\sitecustomize.py；"
                + "用 start.bat publish 生成的目录会自动带上它。");
            return;
        }
        // 跨 await 的启动流必须只使用此刻的工程快照，不能在恢复后重新读取全局字段。
        var startProject = _current;
        long startGeneration = _projectGeneration;
        string workdir = _workdir!;
        string pythonExe = _pythonExe!;
        string agentDir = _agentDir!;
        string entry = _entry;
        string entryPath = Path.Combine(workdir, entry);
        string dataDir = ProjectStore.DataDirFor(workdir);
        if (!File.Exists(entryPath))
        {
            bool goOn = Views.ThemedDialog.Confirm(this, "QScope",
                $"未找到入口 {_entry}，是否仍要启动？", okText: "仍要启动");
            if (!goOn)
                return;
        }
        SetBusy(true);
        _starting = true;
        _sessionProjectGeneration = -1;
        BtnStart.IsEnabled = false;
        _rootList.Clear();
        _expansion.Load(null, null);
        _selected = null;
        _pendingPickId = null;
        _syncingFromProbe = false;
        PropsPanel.Children.Clear();
        _editorKeys.Clear();   // 面板清空后旧的输入框引用不再有效
        PropsPanel.Children.Add(new TextBlock
        {
            Text = "未选中控件", Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
        });
        PreviewBorder.Visibility = Visibility.Collapsed;
        PreviewImage.Source = null;
        ClearLogs();
        TxtStats.Text = "";

        // 会话文件名包含随机 session，不清理其他实例的临时文件。

        // 语法检查 + 残留进程清理 + 启动注入都涉及外部进程/COM 调用，
        // 全部放到后台线程执行，避免启动瞬间 UI 冻结（原先 PowerShell 查进程
        // 与语法检查串行跑在 UI 线程上，进度条会僵住 1~3 秒）。
        try
        {
            var (syntaxOk, syntaxErr) = await Task.Run(
                () => SyntaxCheck(pythonExe, workdir, entryPath));
            if (!CanContinueStart(startGeneration, startProject)) return;
            if (!syntaxOk)
            {
                Views.ThemedDialog.Warn(this, "QScope · 语法检查",
                    "入口文件有语法错误，启动可能失败。\n"
                    + "请先修复源码中的语法错误再启动。",
                    detail: syntaxErr);
            }

            AppendLog($"启动前清理完成：树/选中/临时文件已重置"
                      + (syntaxOk ? "" : "（语法检查未通过，仍尝试启动）"));
            if (!CanContinueStart(startGeneration, startProject)) return;
            // 紧邻真正启动处再校验一次，且只传入上面捕获的工程/解释器/入口/dataDir。
            _sessionProjectGeneration = startGeneration;
            bool started = await Task.Run(
                () => _session.Start(agentDir, pythonExe, workdir, entryPath, dataDir,
                    startProject.LastProbePid, startProject.LastProbeStart));
            if (!CanContinueStart(startGeneration, startProject)) return;
            if (started)
            {
                // 记下本次探针 PID/启动时刻：下次启动靠它精确清理残留（见 ProbeCleanup）
                startProject.LastProbePid = _session.LaunchedPid;
                startProject.LastProbeStart = _session.LaunchedStartTime;
                try { ProjectStore.Save(startProject); } catch { /* 记录写失败不影响启动 */ }
            }
            else
            {
                // 启动失败（已在运行/异常）：解除忙碌，避免进度条一直转动
                SetBusy(false);
            }
        }
        finally
        {
            _starting = false;
            if (CanContinueStart(startGeneration, startProject))
                SyncModeButtons();   // 成功时按 running 收起启动按钮，失败时恢复可点
        }
    }

    /// <summary>
    /// 入口文件语法检查（纯内存 ast.parse，不落 .pyc，符合「不改动目标工程文件」）。
    /// 返回 (是否通过, 错误文本)。检查本身失败时按「通过」处理，不阻断启动。
    /// </summary>
    private static (bool ok, string err) SyntaxCheck(string pythonExe, string workdir, string entryPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                WorkingDirectory = workdir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            // 用 ArgumentList 传参：入口路径含引号/空格时不会破坏命令行。
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import ast,sys; ast.parse(open(sys.argv[1],'rb').read(), sys.argv[1])");
            psi.ArgumentList.Add(entryPath);

            using var check = Process.Start(psi);
            if (check == null) return (true, "");
            // 先起两个排空任务再等退出：任一管道写满都会让子进程阻塞在写上。
            var outTask = check.StandardOutput.ReadToEndAsync();
            var errTask = check.StandardError.ReadToEndAsync();
            bool exited = check.WaitForExit(5000);
            string err = "";
            try { err = errTask.GetAwaiter().GetResult(); } catch { /* 读失败按无错误处理 */ }
            try { _ = outTask.GetAwaiter().GetResult(); } catch { /* 同上 */ }
            if (!exited)
            {
                try { check.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return (true, "语法检查超时（已跳过）");
            }
            return (check.ExitCode == 0, err);
        }
        catch (Exception ex)
        {
            return (true, ex.Message);
        }
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("停止目标程序");

        // Stop 内部最长等待约 4.5s（优雅退出 + 超时强杀），放后台线程执行，
        // 避免 UI 线程在这段时间内完全冻结。
        BtnStop.IsEnabled = false;
        await System.Threading.Tasks.Task.Run(() => _session.Stop());
        // 已正常停止：清掉记录的探针 PID，别让一个可能被系统复用的旧 PID 留在记录里
        if (_current != null && (_current.LastProbePid != null || _current.LastProbeStart != null))
        {
            _current.LastProbePid = null;
            _current.LastProbeStart = null;
            try { ProjectStore.Save(_current); } catch { /* ignore */ }
        }
        // 显式复位状态：即使进程在启动后秒退（Exited 事件与启动状态通知
        // 存在竞态），用户点停止后也必定回到可重新启动的干净状态。
        SetRunning(false);
        SetBusy(false);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("重新抓取元素树");

        if (_mode == "web")
        {
            _web.ReloadPage(); // 网页模式：刷新页面（导航完成自动重抓树）
            return;
        }
        SetBusy(true);
        _session.SendCommand("TREE");
        AppendLog("已请求重抓控件树");
    }

    private async void BtnSaveAll_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("保存修改到源码");

        if (_mode == "web")
        {
            _web.SaveAll(); // 网页模式：构建 HTML/CSS 补丁 → 预览 → 落盘
            return;
        }

        if (_selected == null)
        {
            AppendLog("请先在树或拾取中选中一个控件");
            return;
        }
        if (!_session.IsRunning)
        {
            AppendLog("目标程序未运行，无法生成源码补丁。请先启动注入。");
            return;
        }
        BtnSaveAll.IsEnabled = false;
        SetBusy(true);
        // 直接执行当前属性面板登记的提交函数，不能依赖 WPF 的失焦事件。
        foreach (var commit in _propertyCommitters.ToArray())
        {
            try { commit(); } catch (Exception ex) { AppendLog("提交属性失败：" + ex.Message); }
        }
        try
        {
            Keyboard.ClearFocus();
            // SET 命令由探针每 100ms 批量消化（一次 16 条），提交的编辑越多
            // 需要的排空时间越长：按提交函数数量自适应延长等待，探针侧另有
            // PATCH_ALL 排空积压命令的兜底，双保险避免尾部改动不进补丁。
            int drainMs = Math.Min(1500, 200 + _propertyCommitters.Count * 40);
            await Task.Delay(drainMs);
            AppendLog("正在收集所有改动并生成补丁…");
            // 先注册等待器，避免 PATCH_ALL 很快返回时错过失败日志。
            var patchResultTask = _session.WaitForLogAsync("PATCH_ALL:", 8000);
            _session.SendCommand("PATCH_ALL");
            if (await patchResultTask == null)
            {
                AppendLog("生成补丁超时：探针没有返回 PATCH_ALL 结果。");
                BtnSaveAll.IsEnabled = true;
                SetBusy(false);
            }
        }
        catch (Exception ex)
        {
            AppendLog("生成补丁失败：" + ex.Message);
            BtnSaveAll.IsEnabled = true;
            SetBusy(false);
        }
    }

    /// <summary>网页模式：显式放弃全部未保存改动（源码不变，只清空回写记录）。</summary>
    private void BtnDiscardAll_Click(object sender, RoutedEventArgs e)
    {
    Services.Telemetry.Track("放弃未保存改动");

        if (_mode != "web") return;
        int n = _web.ChangesCount;
        if (n == 0) return;
        bool discard = Views.ThemedDialog.Confirm(this,
            "QScope · 网页工程",
            $"确定要放弃这 {n} 处未保存改动吗？\n" +
            "页面会保持当前外观，但这些改动不会再写回源码。\n" +
            "如需恢复源码状态，可点「重抓/刷新」。",
            okText: "放弃改动", danger: true);
        if (!discard) return;
        _web.DiscardChanges();
    }

    private void BtnPick_Checked(object sender, RoutedEventArgs e)
    {
        if (_mode == "web")
        {
            PanelWeb_SetPickVisual(true);
            _web.SetPick(true);
            return;
        }
        _session.SendCommand("PICK_ON");
        PanelWeb_SetPickVisual(true);
        AppendLog("拾取模式：在目标程序窗口上点击任意控件（点击会被拦截，不触发业务）");
    }

    private void BtnPick_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_mode == "web")
        {
            PanelWeb_SetPickVisual(false);
            _web.SetPick(false);
            return;
        }
        _session.SendCommand("PICK_OFF");
        _session.SendCommand("CLEAR");
        PanelWeb_SetPickVisual(false);
    }

    /// <summary>拾取开关的视觉反馈（两种模式共用同一样式）。</summary>
    private void PanelWeb_SetPickVisual(bool on)
    {
        IconPick.Background = on ? (SolidColorBrush)FindResource("AccentBrush") : Brushes.Transparent;
        if (on) IconPick.Foreground = Brushes.White;
        else IconPick.ClearValue(ForegroundProperty);
    }

    private void IconPick_Click(object sender, RoutedEventArgs e)
    {
        // 左侧图标栏的拾取按钮：切换顶部拾取开关的选中态
        BtnPick.IsChecked = !BtnPick.IsChecked;
    }

    private System.Windows.Media.Animation.Storyboard? _pulse;

    /// <summary>
    /// 回到「没有工程」的状态：状态点复位、停止呼吸脉冲、状态文字置为未连接。
    ///
    /// 不能只改 TxtState.Text：离开工程时 <see cref="CanApplySessionCallbacks"/> 已经
    /// 把会话事件挡掉了，探针的 OnStateChanged(false) 不会再走到 SetRunning(false)，
    /// 于是状态点会一直是绿色、脉冲动画永远转下去。
    /// </summary>
    private void ResetConnectionVisuals()
    {
        if (_pulse != null)
        {
            try { _pulse.Stop(); } catch { /* 动画停止失败不影响状态复位 */ }
            _pulse = null;
            DotState.Opacity = 1;
            DotScale.ScaleX = 1;
            DotScale.ScaleY = 1;
        }
        DotState.Fill = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
        TxtState.Text = "未连接";
    }

    private void SetRunning(bool running)
    {
        // 网页模式下按钮可用性由 SyncModeButtons 按网页就绪状态决定，
        // 不会被 PyQt 会话状态覆盖；同时避免误关掉用户刚打开的页面拾取。
        if (!running && _mode != "web") BtnPick.IsChecked = false;
        SyncModeButtons();
        // 状态点/状态文字同样只在 PyQt 模式下跟随会话：网页模式的状态由
        // WebModeController 维护（已打开 / 打开失败 / 浏览器已崩溃），
        // 后端 PyQt 进程退出不该把它改写成「未连接」。
        if (_mode != "web")
        {
            DotState.Fill = running ? OkBrush : new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
            TxtState.Text = running ? "已注入，正在探测" : "未连接";
        }
        // 两个方向都解除忙碌：进程退出/启动失败时进度条不会卡在转动状态
        SetBusy(false);

        // 已连接时状态点轻微呼吸脉冲；断开时停掉并复位
        if (running)
        {
            _pulse = new System.Windows.Media.Animation.Storyboard
            {
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                AutoReverse = true,
            };
            var op = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 1.0, To = 0.35,
                Duration = new Duration(TimeSpan.FromMilliseconds(700)),
            };
            System.Windows.Media.Animation.Storyboard.SetTarget(op, DotState);
            System.Windows.Media.Animation.Storyboard.SetTargetProperty(op,
                new PropertyPath(System.Windows.Shapes.Ellipse.OpacityProperty));
            var sx = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.7,
                new Duration(TimeSpan.FromMilliseconds(700)));
            System.Windows.Media.Animation.Storyboard.SetTarget(sx, DotScale);
            System.Windows.Media.Animation.Storyboard.SetTargetProperty(sx,
                new PropertyPath(ScaleTransform.ScaleXProperty));
            var sy = new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.7,
                new Duration(TimeSpan.FromMilliseconds(700)));
            System.Windows.Media.Animation.Storyboard.SetTarget(sy, DotScale);
            System.Windows.Media.Animation.Storyboard.SetTargetProperty(sy,
                new PropertyPath(ScaleTransform.ScaleYProperty));
            _pulse.Children.Add(op); _pulse.Children.Add(sx); _pulse.Children.Add(sy);
            _pulse.Begin();
        }
        else if (_pulse != null)
        {
            _pulse.Stop();
            _pulse = null;
            DotState.Opacity = 1;
            DotScale.ScaleX = 1; DotScale.ScaleY = 1;
        }
    }

    // ---------------- 树渲染 ----------------

    private void RenderTree(TreeSnapshot snap)
    {
        if (snap.Windows == null)
        {
            _rootList.Clear();
            _expansion.Load(null, null);
            ApplyFilter();
            SetBusy(false);
            return;
        }

        // 记下规模，写进工程记录后首页卡片上会显示"204 控件 · 6 窗口"
        _lastTreeWindows = snap.Windows.Count;
        _lastTreeWidgets = snap.Count;

        // 第一次收到树就抓一张缩略图当工程封面（每个工程每次打开只抓一次）
        if (_thumbPending && _current != null) _ = TryCaptureThumbnailAsync(_current, _projectGeneration);

        // 保存滚动位置，增量更新后恢复，避免树跳动把用户正在查看的内容挤走
        double savedScroll = 0;
        var treeScroll = FindTreeScrollViewer();
        if (treeScroll != null) savedScroll = treeScroll.VerticalOffset;

        // 保存旧展开状态（展开与收起都记：只记展开的话，用户收起的节点下次刷新会自己弹开）
        _expansion.Capture(Traverse(_rootList).Select(Ref));

        // LinkNode 新树（构建 Parent/Kids 关系，应用记忆的展开状态）
        foreach (var w in snap.Windows)
        {
            LinkNode(w, null);
            w.IsExpanded = true; // 窗口默认展开
        }

        // 增量 merge：保留未变化节点的 TreeViewItem 容器，只增删/更新变化节点，避免全树闪烁
        MergeNodes(_rootList, snap.Windows);

        // 只保留仍存在于新树中的记录（控件销毁后指针 id 可能被新控件复用）
        _expansion.Prune(Traverse(_rootList).Select(Ref));

        int windowCount = snap.Windows.Count;

        int realWindows = snap.Windows.Count(w => w.Internal != true);
        TxtStats.Text =
            $"真实窗口 {realWindows} 个（含 Qt 内部共 {windowCount}） · UI 元素 {snap.Count} 个 · v{snap.Version} · {snap.CapturedAt}";

        // 恢复选中（延迟到容器生成后，虚拟化下同步调用找不到 TreeViewItem）
        var restoreId = _selected?.Id;
        var pickId = _pendingPickId;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (restoreId != null)
            {
                var again = FindById(_rootList, restoreId);
                if (again != null)
                {
                    _syncingFromProbe = true;
                    SelectNodeInView(again);
                    _syncingFromProbe = false;
                    // 仅当节点数据真的变化过才重建属性面板：普通树刷新下
                    // 面板保持原样，用户正在编辑的内容与滚动位置都不受影响。
                    if (again.PropsDirty) RenderProps(again);
                }
                else _selected = null;
            }
            if (pickId != null)
            {
                var pn = FindById(_rootList, pickId);
                if (pn != null)
                {
                    _pendingPickId = null;
                    _syncingFromProbe = true;
                    SelectNodeInView(pn);
                    _syncingFromProbe = false;
                    if (pn.PropsDirty) RenderProps(pn);
                }
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
        ApplyFilter();

        // 恢复滚动位置（延迟到布局完成后），避免增量更新导致树跳动
        if (treeScroll != null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                treeScroll.ScrollToVerticalOffset(savedScroll);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        SetBusy(false);

        // MCP 快照导出（OPT-025）：树每次刷新都落一份 JSON 到 %TEMP%\qscope-mcp\tree.json，
        // MCP 服务端（agent/mcp_server.py）是独立进程，靠读这个文件拿到最新树——
        // 不开端口、不加管道，文件协议就是家族 B/C 的既有口径。
        ExportMcpSnapshot(snap);
    }

    // ---- MCP 反向通道的会话令牌 ----
    /// <summary>
    /// 本次 QScope 会话的一次性令牌，随快照导出、随命令校验。
    ///
    /// 为什么需要：命令目录 `%TEMP%\qscope-mcp\commands` 是本机任何进程都能写的，
    /// 只靠"文件出现就执行"，别的程序（或上一会话遗留的脚本）丢一个 JSON 进来
    /// 就能让 QScope 停掉用户正在跑的目标程序。令牌把"能写目录"抬到"知道本次令牌"。
    /// 说明白它挡不住什么：本机进程只要读得到 tree.json 就能读到令牌，这是文件协议的
    /// 固有上限；真正的安全边界是 save_patch 的确认弹窗（写源码必须人手点一次）。
    /// </summary>
    private readonly string _mcpToken = Guid.NewGuid().ToString("N")[..16];

    // ---- MCP 开关的快照缓存 ----
    private DateTime _mcpFlagStamp = DateTime.MinValue;
    private bool _mcpFlagValue;
    private bool _mcpFlagPrimed;

    /// <summary>
    /// 读「MCP 是否启用」，但不在每次轮询时读盘。
    ///
    /// PollMcpCommands 每秒跑一次，而 AppSettings.Load() 内部会 CreateDirectory +
    /// 读文件 + 反序列化——一次 MCP 用过之后，这就是每个会话常驻的每秒一次磁盘操作。
    /// 这里只 stat settings.json 的写入时间：用户在 MCP 窗口里改了开关，文件 mtime 立刻变，
    /// 下一次轮询就生效。
    /// 注意：故意不用 AppSettings 里的路径属性——那个 getter 自己会 CreateDirectory。
    /// </summary>
    private bool McpEnabledCached()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope", "settings.json");
            var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (_mcpFlagPrimed && stamp == _mcpFlagStamp) return _mcpFlagValue;
            _mcpFlagValue = Services.AppSettings.Load().McpEnabled;
            _mcpFlagStamp = stamp;
            _mcpFlagPrimed = true;
            return _mcpFlagValue;
        }
        catch
        {
            return false;   // 读不到就按关闭处理：MCP 是附加能力，不能影响主界面
        }
    }

    // ---- MCP 通道的诊断（同类问题只提示一次） ----
    private readonly HashSet<string> _mcpWarned = new(StringComparer.Ordinal);

    /// <summary>
    /// MCP 相关失败原来全是 `catch { }`：快照没导出、轮询挂了，界面上一点痕迹都没有，
    /// 用户只会看到"客户端读不到树"，然后没法反馈任何有用信息。
    /// 这里按 tag 只提示一次——不能每帧刷屏，但也不能一声不响。
    /// </summary>
    private void WarnMcp(string tag, string msg)
    {
        if (!_mcpWarned.Add(tag)) return;
        AppendLog($"[mcp] {msg}（同类问题只提示一次）");
    }

    /// <summary>
    /// 把树快照写成 MCP 服务端可读的 JSON。失败不中断主界面，但要留一行可诊断的日志。
    /// </summary>
    private void ExportMcpSnapshot(TreeSnapshot snap)
    {
        try
        {
            // 开关读缓存而不是 _settings：MCP 窗口里改开关后，下一次抓树就生效
            if (!McpEnabledCached()) return;
            if (snap.Windows == null || snap.Windows.Count == 0) return;

            WriteMcpFile("tree.json", new
            {
                mode = "qt",
                token = _mcpToken,
                reason = snap.Reason,
                pid = snap.Pid,
                workdir = snap.Workdir,
                windows = snap.Windows,
            });
        }
        catch (Exception ex) { WarnMcp("export-qt", "导出 Qt 树快照失败：" + ex.Message); }
    }

    /// <summary>网页模式的树快照（同一个 tree.json，mode=web 区分 schema）。</summary>
    internal void ExportMcpWebSnapshot(Web.WebNode tree, string page, string title)
    {
        try
        {
            if (!McpEnabledCached()) return;
            WriteMcpFile("tree.json", new
            {
                mode = "web",
                token = _mcpToken,
                page,
                title,
                windows = new[] { tree },
            });
        }
        catch (Exception ex) { WarnMcp("export-web", "导出网页树快照失败：" + ex.Message); }
    }

    /// <summary>统一写入：临时文件 + rename，防 MCP 客户端读到半份 JSON。</summary>
    private void WriteMcpFile(string name, object payload)
    {
        var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp");
        Directory.CreateDirectory(dir);
        var final = Path.Combine(dir, name);
        var tmp = final + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = false,
                MaxDepth = 256,   // 深层嵌套的 UI 树（复杂对话框 50+ 层）不能在默认 64 上截断
                // LinkNode / WebTreeMerge 会建 Parent 回指，忽略循环引用只写树本身
                ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
            }));
        if (File.Exists(final)) File.Delete(final);
        File.Move(tmp, final);
    }

    private System.Windows.Threading.DispatcherTimer? _mcpPollTimer;

    private sealed record McpCommand(string Id, string Tool, System.Text.Json.JsonElement Args, string? Token);

    /// <summary>写回类工具的反向通道轮询，进程级常驻（内部自判开关与状态）。</summary>
    private void EnsureMcpPoller()
    {
        if (_mcpPollTimer != null) return;
        _mcpPollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _mcpPollTimer.Tick += (_, _) => PollMcpCommands();
        _mcpPollTimer.Start();

        // 启动时清掉上一次会话残留的命令/结果文件：否则本次启动的第一轮轮询
        // 会执行陈旧命令（比如上次手测留下的 save_patch，一打开软件就弹保存确认窗）
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "commands");
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir, "*.json"))
                    File.Delete(f);
        }
        catch { /* 清理失败无害，轮询自会处理 */ }
    }

    /// <summary>
    /// MCP 写回类工具的反向通道：服务端把命令写进 %TEMP%\qscope-mcp\commands\cmd-*.json，
    /// 这里 1 秒一轮取出执行、结果写 result-*.json。
    /// 轮询跑在 UI 线程（DispatcherTimer）——set_property 直接走 _session，
    /// save_patch 走保存流程（可能弹确认窗；模态循环不影响 DispatcherTimer）。
    /// </summary>
    private void PollMcpCommands()
    {
        try
        {
            // 顺序有讲究：先查命令目录（存在才可能有活干），再读开关——
            // 否则闲置状态下每秒都要 stat 一次 settings.json，纯浪费磁盘
            var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "commands");
            if (!Directory.Exists(dir)) return;
            if (!McpEnabledCached()) return;
            foreach (var file in Directory.GetFiles(dir, "cmd-*.json"))
            {
                McpCommand? cmd = null;
                try { cmd = System.Text.Json.JsonSerializer.Deserialize<McpCommand>(File.ReadAllText(file)); }
                catch { File.Delete(file); continue; }
                if (cmd == null || string.IsNullOrWhiteSpace(cmd.Id)) { File.Delete(file); continue; }

                string result;
                if (!string.Equals(cmd.Token, _mcpToken, StringComparison.Ordinal))
                {
                    // 令牌不对：可能来自上一会话（QScope 重启过）或别的程序。一律不执行，
                    // 并回一条能指导下一步的话——静默丢弃会让客户端以为工具坏了。
                    result = "拒绝执行：会话令牌不匹配。QScope 可能重启过，"
                             + "请让用户重新抓一次元素树（Tree 刷新）后再调用。";
                }
                else
                {
                    try
                    {
                        result = cmd.Tool switch
                        {
                            "set_property" => McpSetProperty(cmd.Args),
                            "save_patch" => McpSavePatch(),
                            "screenshot" => McpScreenshot(cmd.Args),
                            "find_nodes" => McpFindNodes(cmd.Args),
                            "undo" => McpUndo(),
                            "reload" => McpReload(),
                            "start_app" => McpStartApp(),
                            "stop_app" => McpStopApp(),
                            "open_in_editor" => McpOpenInEditor(cmd.Args),
                            _ => $"未知工具：{cmd.Tool}",
                        };
                    }
                    catch (Exception ex) { result = "执行失败：" + ex.Message; }
                }

                var resultFile = Path.Combine(dir, $"result-{cmd.Id}.json");
                var tmp = resultFile + ".tmp";
                bool ok = !(result.StartsWith("执行失败") || result.StartsWith("拒绝执行"));
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(
                    new { id = cmd.Id, tool = cmd.Tool, ok, result }));
                if (File.Exists(resultFile)) File.Delete(resultFile);
                File.Move(tmp, resultFile);
                File.Delete(file);
            }
        }
        catch (Exception ex) { WarnMcp("poll", "MCP 命令轮询失败：" + ex.Message); }
    }


    /// <summary>按 id 在当前控件树里递归找节点（MCP screenshot / open_in_editor 用）。</summary>
    private UiNode? FindUiNodeById(string id)
    {
        foreach (var root in _rootList)
        {
            if (root.Id == id) return root;
            var found = FindUiNodeIn(root, id);
            if (found != null) return found;
        }
        return null;
    }

    private static UiNode? FindUiNodeIn(UiNode node, string id)
    {
        foreach (var kid in node.Kids)
        {
            if (kid.Id == id) return kid;
            var found = FindUiNodeIn(kid, id);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>按条件搜索节点（MCP find_nodes）：返回 id / 类名 / 标题 / 源码位置。</summary>
    private List<UiNode> FindUiNodes(string? cls, string? text, string? objectName, int limit)
    {
        var result = new List<UiNode>();
        void Walk(UiNode n)
        {
            if (result.Count >= limit) return;
            if ((cls == null || n.Cls == cls)
                && (text == null || (n.Name ?? "").Contains(text, StringComparison.OrdinalIgnoreCase))
                && (objectName == null || n.ObjectName == objectName))
                result.Add(n);
            foreach (var kid in n.Kids) Walk(kid);
        }
        foreach (var root in _rootList) Walk(root);
        return result;
    }


    /// <summary>
    /// 对指定节点截图：交给探针用 Qt 的 grab() 渲染，宿主只等文件落地。
    ///
    /// 不再用 GDI CopyFromScreen，两个真实问题：
    /// · Qt 报的坐标是**设备无关像素**，GDI 吃物理像素 —— 125%/150% 缩放下截到的是
    ///   偏移且裁切的区域（以前 MCP 窗口里那句"高 DPI 下可能偏移"就是这个）；
    /// · 目标窗口被别的窗口挡住或最小化时，屏幕截图拿到的是别人的画面。
    /// 探针的渲染路径两个问题都不存在，还顺带能在后台窗口上工作。
    /// </summary>
    private string McpScreenshot(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var node = string.IsNullOrWhiteSpace(nodeId) ? _selected : FindUiNodeById(nodeId);
        if (node == null)
            return "没找到该节点（nodeId 需来自最新的 get_tree；或先在 QScope 里选中一个控件）";
        if (_mode != "qt" || !_session.IsRunning)
            return "截图仅支持运行中的 PyQt 工程（网页模式请直接看内嵌浏览器）";

        var dir = Path.Combine(Path.GetTempPath(), "qscope-mcp", "shots");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, node.Id + ".png");
        try { if (File.Exists(file)) File.Delete(file); } catch { /* 删不掉就让探针覆盖 */ }
        // node.Id 的首字符是模式前缀（q），SET 用余下的 hexid，与 set_property 同一约定
        _session.SendCommand($"SHOT:{node.Id[1..]}:{file}");

        // 探针命令队列 100ms 消化一次，正常 150ms 内出图。这里跑在 UI 线程
        // （MCP 轮询就是 DispatcherTimer），所以上限压到 1.5 秒：最坏冻 1.5 秒，
        // 比让 AI 拿到一张错位/别人的图要强。
        var deadline = DateTime.UtcNow.AddMilliseconds(1500);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(file)) return file;
            Thread.Sleep(25);
        }
        return "截图超时：探针 1.5 秒内没有产出画面（控件可能已被销毁或尺寸为 0）";
    }

    /// <summary>按条件搜索节点（MCP find_nodes）。</summary>
    private string McpFindNodes(System.Text.Json.JsonElement args)
    {
        string? Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() : null;
        int limit = 40;
        if (args.TryGetProperty("limit", out var lim) && lim.TryGetInt32(out var n)) limit = Math.Clamp(n, 1, 200);
        var nodes = FindUiNodes(Get("cls"), Get("text"), Get("objectName"), limit);
        if (nodes.Count == 0) return "没有匹配的节点。";
        var rows = nodes.Select(n =>
            $"{n.Id}  {n.Cls}  {n.Name}  objectName={n.ObjectName}  {n.SrcPath}");
        return string.Join("\n", rows);
    }

    private string McpUndo()
    {
        if (_inLibrary || _current == null) return "请先打开一个工程";
        UndoLastChange();
        return "ok：已撤销上一条改动";
    }

    private string McpReload()
    {
        if (_mode == "web") { _web.ReloadPage(); return "ok：网页已刷新（导航完成后自动重抓树）"; }
        if (!_session.IsRunning) return "PyQt 工程未运行";
        _session.SendCommand("TREE");
        return "ok：已请求重抓控件树";
    }

    private string McpStartApp()
    {
        if (_session.IsRunning) return "目标程序已在运行";
        if (_mode == "web") return "网页模式没有「启动」概念，打开工程即加载";
        BtnStart_Click(this, new RoutedEventArgs());
        return "ok：启动流程已触发";
    }

    private string McpStopApp()
    {
        if (!_session.IsRunning) return "目标程序未在运行";
        BtnStop_Click(this, new RoutedEventArgs());
        return "ok：停止流程已触发";
    }

    private string McpOpenInEditor(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var node = string.IsNullOrWhiteSpace(nodeId) ? _selected : FindUiNodeById(nodeId);
        if (node == null || string.IsNullOrEmpty(node.SrcPath))
            return "该节点没有源码位置（可能创建于工程外的代码）";
        OpenInVsCode(node.SrcPath);
        return "ok：已在编辑器中打开 " + node.SrcPath;
    }

    private static string VersionTextSafe()
    {
        try
        {
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch { return "0.0"; }
    }

    private string McpSetProperty(System.Text.Json.JsonElement args)
    {
        string Get(string k) => args.TryGetProperty(k, out var el) ? el.GetString() ?? "" : "";
        var nodeId = Get("nodeId");
        var prop = Get("prop");
        var value = Get("value");
        if (nodeId.Length < 2 || prop.Length == 0) return "参数需要 nodeId / prop / value";
        if (_mode != "qt" || !_session.IsRunning) return "PyQt 工程未运行（set_property 仅支持 PyQt 模式）";
        // 与属性面板同一约定：id 首字符是模式前缀，SET 用余下的 hexid
        _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{value}");
        Services.Telemetry.Track("MCP set_property");
        return $"ok：已发送 SET {prop}（改动会记入改动历史，源码回写仍需确认）";
    }

    private string McpSavePatch()
    {
        if (_mode == "web") { _web.SaveAll(); return "ok：网页保存流程已触发（如弹出预览窗，请在 QScope 里确认）"; }
        if (_selected == null) return "请先在 QScope 的树里选中一个控件（保存以选中控件所在文件为目标）";
        if (!_session.IsRunning) return "PyQt 工程未运行";
        BtnSaveAll_Click(this, new RoutedEventArgs());
        return "ok：保存流程已触发（如弹出确认窗，请在 QScope 里确认）";
    }

    private ScrollViewer? FindTreeScrollViewer()
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(Tree); i++)
        {
            var child = VisualTreeHelper.GetChild(Tree, i);
            if (child is ScrollViewer sv) return sv;
            var deep = FindScrollViewer(child);
            if (deep != null) return deep;
        }
        return null;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer sv) return sv;
            var result = FindScrollViewer(child);
            if (result != null) return result;
        }
        return null;
    }

    private void LinkNode(UiNode node, UiNode? parent)
    {
        node.Parent = parent;
        node.Kids = new ObservableCollection<UiNode>();
        if (node.Children != null)
            foreach (var c in node.Children)
            {
                LinkNode(c, node);
                node.Kids.Add(c);
            }
        if (_expansion.ShouldExpand(node.Id, StableKeyOf(node))) node.IsExpanded = true;
    }

    /// <summary>
    /// 节点的稳定身份：objectName（没有就用类名）+ 类名，串上父链。
    /// 控件的运行时 id 在销毁重建后会变，光靠 id 认不出"还是那个控件"，
    /// 于是刚展开的节点会被当成新节点插入、默认收起（"展开一下子又关上"）。
    /// </summary>
    private static string StableKeyOf(UiNode node)
    {
        var chain = new List<string>();
        var cur = node;
        int guard = 0;
        while (cur != null && guard++ < 64)
        {
            chain.Add(UiTreeExpansion.ComposeKey(cur.ObjectName, cur.Cls, null));
            cur = cur.Parent;
        }
        chain.Reverse();
        return string.Join("/", chain);
    }

    private static UiTreeExpansion.NodeRef Ref(UiNode n)
        => new(n.Id, StableKeyOf(n), n.IsExpanded);

    /// <summary>比较两个节点的显示关键字段，判断是否需要刷新 UI。</summary>
    private static bool SizeEqual(SizeInfo? a, SizeInfo? b) => (a == null && b == null) || (a != null && b != null && a.W == b.W && a.H == b.H);
    private static bool FontEqual(FontInfo? a, FontInfo? b) => (a == null && b == null) || (a != null && b != null && a.Family == b.Family && a.Size == b.Size && a.Bold == b.Bold && a.Italic == b.Italic && a.Underline == b.Underline && a.Strikeout == b.Strikeout);
    private static bool LayoutEqual(LayoutInfo? a, LayoutInfo? b) => (a == null && b == null) || (a != null && b != null && a.Type == b.Type && a.Spacing == b.Spacing && (a.Margin ?? new()).SequenceEqual(b.Margin ?? new()));
    private static bool ParentLayoutEqual(ParentLayoutInfo? a, ParentLayoutInfo? b) => (a == null && b == null) || (a != null && b != null && a.Type == b.Type && a.Spacing == b.Spacing && a.Index == b.Index && a.Stretch == b.Stretch && (a.Margin ?? new()).SequenceEqual(b.Margin ?? new()));
    private static bool RichSegmentsEqual(List<RichSegmentInfo>? a, List<RichSegmentInfo>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Index != y.Index || x.Text != y.Text || x.Color != y.Color
                || x.FontSize != y.FontSize || x.FontFamily != y.FontFamily
                || x.Bold != y.Bold || x.Italic != y.Italic
                || x.Underline != y.Underline || x.Strikeout != y.Strikeout)
                return false;
        }
        return true;
    }
    private static bool NodeDisplayChanged(UiNode a, UiNode b)
    {
        return a.Cls != b.Cls
            || a.ObjectName != b.ObjectName
            || a.Name != b.Name
            || a.WindowTitle != b.WindowTitle
            || a.WindowKind != b.WindowKind
            || !RichSegmentsEqual(a.RichSegments, b.RichSegments)
            || a.Visible != b.Visible
            || a.Hidden != b.Hidden
            || a.Enabled != b.Enabled
            || a.Modal != b.Modal
            || a.W != b.W || a.H != b.H
            || a.IsWindow != b.IsWindow
            || a.Internal != b.Internal
            || a.ChildCount != b.ChildCount
            || a.RichText != b.RichText
            || a.Checked != b.Checked || a.Value != b.Value || a.Masked != b.Masked
            || a.ToolTip != b.ToolTip || a.PlaceholderText != b.PlaceholderText
            || !SizeEqual(a.MinimumSize, b.MinimumSize) || !SizeEqual(a.MaximumSize, b.MaximumSize)
            || !SizeEqual(a.SizeHint, b.SizeHint)
            || a.SizePolicy?.H != b.SizePolicy?.H || a.SizePolicy?.V != b.SizePolicy?.V
            || !FontEqual(a.Font, b.Font)
            || a.Fg != b.Fg || a.Bg != b.Bg || a.StyleSheet != b.StyleSheet
            || a.Alignment != b.Alignment
            || a.HasPixmap != b.HasPixmap || !SizeEqual(a.PixmapSize, b.PixmapSize)
            || a.PixmapPath != b.PixmapPath || a.PixmapPathSource != b.PixmapPathSource
            || a.ScaledContents != b.ScaledContents || a.HasIcon != b.HasIcon
            || !SizeEqual(a.IconSize, b.IconSize) || a.IconPath != b.IconPath || a.IconPathSource != b.IconPathSource
            || a.IsCustomPaint != b.IsCustomPaint || a.SvgStroke != b.SvgStroke || a.SvgStrokeWidth != b.SvgStrokeWidth
            || !LayoutEqual(a.Layout, b.Layout) || !ParentLayoutEqual(a.ParentLayout, b.ParentLayout)
            || a.SrcFile != b.SrcFile || a.SrcPath != b.SrcPath || a.SrcLine != b.SrcLine;
    }

    /// <summary>
    /// 递归增量合并：按稳定 Id 匹配，保留未变化节点的 TreeViewItem 容器，
    /// 只更新匹配节点的数据、插入新节点、删除消失节点，避免全树 Clear 闪烁。
    /// </summary>
    private static void MergeNodes(ObservableCollection<UiNode> existing, List<UiNode> incoming)
    {
        var oldMap = new Dictionary<string, UiNode>();
        foreach (var n in existing) oldMap[n.Id] = n;

        var kept = new HashSet<string>();
        int target = 0;

        foreach (var newNode in incoming)
        {
            if (oldMap.TryGetValue(newNode.Id, out var oldNode))
            {
                kept.Add(newNode.Id);
                // 只对显示关键字段真正变化的节点做数据复制和绑定刷新，
                // 未变化节点跳过，避免 UI 线程无意义的全量刷新
                if (NodeDisplayChanged(newNode, oldNode))
                {
                    CopyNodeData(newNode, oldNode);
                    oldNode.PropsDirty = true; // 数据变化才允许下次树刷新重建属性面板
                    oldNode.RaiseDisplayChanged();
                }
                // 递归合并子节点（子节点可能独立变化）
                MergeNodes(oldNode.Kids, newNode.Kids.ToList());
                // 位置变化时移动（ObservableCollection.Move 不重建容器）
                int cur = existing.IndexOf(oldNode);
                if (cur != target) existing.Move(cur, target);
            }
            else
            {
                // 全新节点：插入到目标位置
                kept.Add(newNode.Id);
                existing.Insert(target, newNode);
                oldMap[newNode.Id] = newNode;
            }
            target++;
        }

        // 删除新树中已不存在的旧节点（倒序删除避免索引错乱）
        for (int i = existing.Count - 1; i >= 0; i--)
        {
            if (!kept.Contains(existing[i].Id))
                existing.RemoveAt(i);
        }
    }

    /// <summary>把 src（新快照）的数据字段复制到 dst（现有节点），不动 Kids/Parent/IsExpanded。</summary>
    private static void CopyNodeData(UiNode src, UiNode dst)
    {
        dst.Cls = src.Cls;
        dst.Role = src.Role;
        dst.ObjectName = src.ObjectName;
        dst.Name = src.Name;
        dst.RichText = src.RichText;
        dst.RichSegments = src.RichSegments;
        dst.X = src.X; dst.Y = src.Y; dst.W = src.W; dst.H = src.H;
        dst.ScreenX = src.ScreenX; dst.ScreenY = src.ScreenY;
        dst.Visible = src.Visible;
        dst.Hidden = src.Hidden;
        dst.Enabled = src.Enabled;
        dst.Checked = src.Checked;
        dst.Value = src.Value;
        dst.Masked = src.Masked;
        dst.ToolTip = src.ToolTip;
        dst.PlaceholderText = src.PlaceholderText;
        dst.MinimumSize = src.MinimumSize;
        dst.MaximumSize = src.MaximumSize;
        dst.IsWindow = src.IsWindow;
        dst.InLayout = src.InLayout;
        dst.WindowKind = src.WindowKind;
        dst.WindowTitle = src.WindowTitle;
        dst.Modal = src.Modal;
        dst.Hwnd = src.Hwnd;
        dst.OwnerWindowId = src.OwnerWindowId;
        dst.OwnerWindowTitle = src.OwnerWindowTitle;
        dst.Internal = src.Internal;
        dst.SizeHint = src.SizeHint;
        dst.SizePolicy = src.SizePolicy;
        dst.Font = src.Font;
        dst.Fg = src.Fg; dst.Bg = src.Bg;
        dst.StyleSheet = src.StyleSheet;
        dst.Alignment = src.Alignment;
        dst.HasPixmap = src.HasPixmap;
        dst.PixmapSize = src.PixmapSize;
        dst.PixmapPath = src.PixmapPath;
        dst.PixmapPathSource = src.PixmapPathSource;
        dst.ScaledContents = src.ScaledContents;
        dst.HasIcon = src.HasIcon;
        dst.IconSize = src.IconSize;
        dst.IconPath = src.IconPath;
        dst.IconPathSource = src.IconPathSource;
        dst.IsCustomPaint = src.IsCustomPaint;
        dst.SvgStroke = src.SvgStroke;
        dst.SvgStrokeWidth = src.SvgStrokeWidth;
        dst.Layout = src.Layout;
        dst.ParentLayout = src.ParentLayout;
        dst.SrcFile = src.SrcFile;
        dst.SrcPath = src.SrcPath;
        dst.SrcLine = src.SrcLine;
        dst.ChildCount = src.ChildCount;
    }

    private static IEnumerable<UiNode> Traverse(IEnumerable<UiNode> roots)
    {
        foreach (var r in roots)
        {
            yield return r;
            foreach (var d in Traverse(r.Kids)) yield return d;
        }
    }

    private static UiNode? FindById(IEnumerable<UiNode> roots, string id)
    {
        foreach (var r in roots)
        {
            if (r.Id == id) return r;
            var hit = FindById(r.Kids, id);
            if (hit != null) return hit;
        }
        return null;
    }

    private void SelectFromProbe(UiNode fresh)
    {
        var node = FindById(_rootList, fresh.Id);
        if (node == null)
        {
            // 树可能还没刷新，记下 id，等 TREE 回来后自动选中
            _pendingPickId = fresh.Id;
            AppendLog($"探针选中 {fresh.Cls}，树刷新后自动定位");
            _session.SendCommand("TREE");
            return;
        }
        // 展开祖先
        var p = node.Parent;
        while (p != null) { p.IsExpanded = true; p = p.Parent; }
        _syncingFromProbe = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SelectNodeInView(node);
            _syncingFromProbe = false;
        }), System.Windows.Threading.DispatcherPriority.Loaded);
        AppendLog($"◀ 探针拾取：{node.Cls} {node.ObjectName}  ({node.SrcPath ?? "无源码位置"})");
    }

    private void SelectNodeInView(UiNode node)
    {
        // 沿 Parent 链展开祖先，确保容器可生成
        var p = node.Parent;
        while (p != null) { p.IsExpanded = true; p = p.Parent; }
        Tree.UpdateLayout();
        if (TrySelectInView(node)) return;

        // 树开了虚拟化：滚出视口的项没有容器，一次查找常落空。强制布局后多试几次。
        // 用 Loaded 而不是 Background —— Background 优先级低于 Input，回调会拖到用户
        // 下一次点击之后才执行，把选中「抢」回旧节点（网页模式那边同理）。
        int attempt = 0;
        void Retry()
        {
            if (Tree.SelectedItem is UiNode current && !ReferenceEquals(current, node)) return;
            Tree.UpdateLayout();
            if (TrySelectInView(node)) return;
            if (++attempt < 4)
                Dispatcher.BeginInvoke(new Action(Retry), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        Dispatcher.BeginInvoke(new Action(Retry), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool TrySelectInView(UiNode node)
    {
        var tvi = GetTreeViewItem(Tree, node);
        if (tvi == null) return false;
        // 视觉完全由控件模板的 IsSelected 触发器处理
        tvi.IsSelected = true;
        tvi.BringIntoView();
        return true;
    }

    private static TreeViewItem? GetTreeViewItem(ItemsControl ic, UiNode target)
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

    /// <summary>类别下拉的选项：显示名 + 可空类别（null = 全部类别）。</summary>
    private sealed record CategoryOption(string Label, QScope.Host.Services.ElementCategory? Value)
    {
        public override string ToString() => Label;   // ComboBox 直接显示它
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // 网页模式：同一棵树选中 DOM 节点 → 控制器渲染属性并定位页面
        if (_mode == "web")
        {
            if (Tree.SelectedItem is Web.WebNode wnode)
                _web.SelectNode(wnode);
            else
                // 选中被清空（例如重抓后该元素已从 DOM 消失）：属性面板与预览必须一起清掉，
                // 否则面板会一直显示一个已经不存在元素的内容，和「树里没有选中」自相矛盾。
                _web.ClearSelection();
            return;
        }
        if (Tree.SelectedItem is not UiNode node)
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
            return;
        }
        _selected = node;
        RenderProps(node);
        BtnSaveAll.IsEnabled = true;
        // 菜单项（QAction）不是控件：探针里没有这个 id，发 SELECT 只会得到一条
        // 「找不到控件」的噪音，也让画面高亮逻辑白跑一趟。
        // 快照节点同理：控件对象已经销毁，id 更不可能还在。
        // 数据项（列表行/表格单元格…）的 id 是「控件 id + 位置」拼出来的，
        // 探针里同样查不到，选中它只该更新属性面板。
        if (!_syncingFromProbe && !node.IsAction && !node.Snapshot && !node.IsItem)
            _session.SendCommand($"SELECT:{node.Id[1..]}"); // 去掉 q 前缀，传 hex id
    }

    // ---------------- 过滤（搜索 + 内部窗口开关） ----------------

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_mode == "web")
        {
            _web.ApplyFilter(TxtSearch.Text, _showHidden);
            return;
        }
        ApplyFilter();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        // 🔍 按钮：网页模式下重新套一次当前搜索词 + 隐藏开关
        // （以前这里只走 PyQt 过滤，网页模式点了没反应）
        if (_mode == "web")
        {
            _web.ApplyFilter(TxtSearch.Text, _showHidden);
            return;
        }
        ApplyFilter();
    }

    private void InternalFilter_Changed(object sender, RoutedEventArgs e)
    {
        _showInternal = ChkInternal.IsChecked == true;
        // 「显示内部控件」是每个工程自己的状态（以前是全局一份，切工程会互相干扰）。
        // 只改内存里的记录，不在这里落盘：离开工程/关窗时 CaptureProjectState
        // 会统一写一次，避免每扳一次勾选框都原子重写一遍 settings.json。
        if (_current != null) _current.Ui.ShowInternal = _showInternal;
        ApplyFilter();
    }
    private void HiddenFilter_Changed(object sender, RoutedEventArgs e)
    {
        _showHidden = ChkHidden.IsChecked == true;
        ApplyCurrentFilter();
    }

    /// <summary>类别下拉：网页与 PyQt 共用（与关键字/隐藏开关叠加）。</summary>
    private void CategoryFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        // ComboBox 初始化时会先触发一次 SelectedIndex 设置，此时还没填项
        if (CmbCategory.SelectedItem is not CategoryOption opt) return;
        _selectedCategory = opt.Value;
        ApplyCurrentFilter();
    }

    /// <summary>把关键字 + 隐藏 + 类别三个条件一起作用到当前模式的树上。</summary>
    private void ApplyCurrentFilter()
    {
        if (_mode == "web")
            _web.ApplyFilter(TxtSearch.Text, _showHidden, _selectedCategory);
        else
            ApplyFilter();
    }

    /// <summary>
    /// PyQt 侧树过滤：判定逻辑全在 <see cref="Services.UiTreeFilter"/>（纯逻辑，HostSmoke 直接测），
    /// 这里只负责把当前界面的四个条件传过去。这样"关键字/隐藏/内部窗口/类别"叠加的行为
    /// 才有回归保护——以前它嵌在本文件的局部函数里，测试根本调不到。
    /// </summary>
    private void ApplyFilter()
    {
        Services.UiTreeFilter.Apply(_rootList, TxtSearch.Text.Trim(),
            _showInternal, _showHidden, _selectedCategory);
    }

    // ---------------- 属性检查器 ----------------

    private void RenderProps(UiNode n)
    {
        // 面板重建会销毁正在编辑的输入框（点树时 SelectedItemChanged 先于 LostFocus
        // 触发，失焦提交来不及执行）——重建前强制提交焦点编辑器（Commit 挂在 TextBox.Tag）
        if (Keyboard.FocusedElement is TextBox ftb &&
            PropsPanel.IsAncestorOf(ftb) && ftb.Tag is Action flush)
        {
            try { flush(); } catch { /* 提交失败不阻塞面板重建 */ }
        }
        // 记住当前焦点归属与光标位置：下面整块重建后原样恢复。
        // （与网页侧 RenderProps 同一套逻辑：编辑提交会触发树刷新 → 面板重建。）
        string? focusedKey = null;
        int caret = 0;
        if (Keyboard.FocusedElement is TextBox focusTb && _editorKeys.TryGetValue(focusTb, out var fk))
        {
            focusedKey = fk;
            try { caret = focusTb.SelectionStart; } catch { caret = 0; }
        }

        n.PropsDirty = false;
        // 重建会销毁所有子元素，滚动位置随之归零；先记下再在布局完成后恢复，
        // 保证"树刷新只在数据变化时重建、重建也不跳顶"。
        double savedOffset = PropsScroll.VerticalOffset;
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
            Dispatcher.BeginInvoke(new Action(() =>
            {
                PropsScroll.ScrollToVerticalOffset(savedOffset);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// 菜单项（QAction）的只读面板。
    ///
    /// 为什么没有编辑器：QAction 不是控件，改它的 text()/enabled() 只影响运行时、
    /// 而且源码里那一行是 `menu.addAction("…")`，回写链路（AST 定位控件创建语句）
    /// 根本对不上。硬做等于给用户一个"看着能改、保存不了"的假入口，所以这里只读。
    /// </summary>
    private void RenderActionProps(UiNode n)
    {
        PreviewBorder.Visibility = Visibility.Collapsed;

        var g = NewGroup("菜单项（只读）");
        if (n.Separator)
        {
            AddRow(g, "类型", "分隔线（菜单里的横线）");
        }
        else
        {
            AddRow(g, "文本", n.Name ?? "");
            if (!string.IsNullOrEmpty(n.Shortcut)) AddRow(g, "快捷键", n.Shortcut);
            AddRow(g, "状态", n.Enabled ? "可用" : "已禁用（灰显，点不动）");
            if (n.Checkable) AddRow(g, "勾选", n.Checked == true ? "已勾选" : "未勾选");
            if (n.HasSubmenu) AddRow(g, "子菜单", "有（子菜单在窗口列表里单独列出，可点进去看）");
        }
        if (!string.IsNullOrEmpty(n.ObjectName)) AddRow(g, "objectName", n.ObjectName);

        var why = NewGroup("说明");
        AddRow(why, "为什么不能改",
            "菜单项不是控件：改不了运行时外观，也定位不到源码行。"
            + "这里只列出文案 / 快捷键 / 是否禁用，用来核对「菜单项选错了」这类问题。");
    }

    /// <summary>
    /// 数据项（列表行 / 表格单元格 / 下拉选项 / 页签文字 / 表头段）的只读面板。
    ///
    /// 为什么只读：这些对象都不是控件，文字来自业务代码（addItem / setItem /
    /// setTabText），没有可以安全定位的源码行。硬做成可编辑，保存时只能落进
    /// "定位不到源码"的 skipped 列表，等于给用户一个改完存不下的假入口。
    /// 但「能看到内容」本身就很有价值——此前这些控件在树里只是一个空壳，
    /// "第三行那格写错了"这种问题完全无从核对。
    /// </summary>
    private void RenderItemProps(UiNode n)
    {
        PreviewBorder.Visibility = Visibility.Collapsed;

        var g = NewGroup("数据项（只读）");
        AddRow(g, "类型", n.Cls switch
        {
            "QListWidgetItem" => "列表项",
            "QTreeWidgetItem" => "树节点",
            "QTableRow" => "表格行",
            "QTableCell" => "表格单元格",
            "QComboBoxItem" => "下拉选项",
            "QTabText" => "页签文字",
            "QHeaderSection" => "表头段",
            _ => n.Cls,
        });
        AddRow(g, "内容", string.IsNullOrEmpty(n.Name) ? "（空）" : n.Name!);
        AddRow(g, "状态", n.Selected == true ? "当前项（选中）" : "非当前项");
        if (!string.IsNullOrEmpty(n.ItemNote))
            AddRow(g, "注意", n.ItemNote == "truncated" ? "内容太多，只列出了一部分" : n.ItemNote!);

        var why = NewGroup("说明");
        AddRow(why, "为什么不能改",
            "数据项不是控件：它的文字来自业务代码（addItem / setItem / setTabText），"
            + "没有能安全定位的源码行。这里只用来核对「显示出来的内容对不对」。");
        if (!string.IsNullOrEmpty(n.SrcPath)) AddRow(why, "源码位置", n.SrcPath);
    }

    private void RenderPropsCore(UiNode n)
    {
        PropsPanel.Children.Clear();
        _propertyCommitters.Clear();

        // 菜单项（QAction）：只读展示。
        // 它没有可编辑的运行时属性（不是控件），也没有源码行可回写，
        // 所以不走「分类 → 段落 → 编辑器」那条链路，免得摆一堆点不动的输入框。
        if (n.IsAction)
        {
            RenderActionProps(n);
            return;
        }
        // 数据项（列表行 / 表格单元格 / 下拉选项 / 页签 / 表头段）：同理只读
        if (n.IsItem)
        {
            RenderItemProps(n);
            return;
        }

        // ---- 预览区域（XAML 固定元素，不随属性面板重建，避免闪烁） ----
        // 快照节点没有活控件可截：留着上一张预览图会让人以为这就是它现在的样子。
        PreviewBorder.Visibility = n.Snapshot ? Visibility.Collapsed : Visibility.Visible;
        PreviewLabel.Text = $"{n.Cls}  {n.ObjectName}";
        var tmpPreview = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"QSCOPE_preview_{_session.Session}.png");
        if (System.IO.File.Exists(tmpPreview))
            UpdatePreview(tmpPreview);

        // ---- 元素分类 → 段落（OPT-001）----
        // 文字与字体段按段落清单决定是否出现：没有文字语义的控件（纯容器、
        // 只放图片的控件）不再摆一个改不动的「文本」框。
        var facts = UiNodeFacts.Of(n);
        var sections = ElementProfile.SectionsFor(facts);
        bool Has(PanelSection s) => sections.Contains(s);
        bool textish = Has(PanelSection.Text) || Has(PanelSection.Font);

        if (n.IsWindow)
        {
            var g = NewGroup("窗口");
            AddRow(g, "类型", n.WindowKind ?? "window");
            AddRow(g, "标题", MakeEditor(n.WindowTitle ?? "", "windowTitle", n.Id));
            AddRow(g, "模态", n.Modal == true ? "是" : "否");
            AddRow(g, "HWND", n.Hwnd?.ToString() ?? "");
            if (!string.IsNullOrEmpty(n.OwnerWindowTitle) || !string.IsNullOrEmpty(n.OwnerWindowId))
                AddRow(g, "归属窗口", n.OwnerWindowTitle ?? n.OwnerWindowId ?? "");
            if (n.Internal == true) AddRow(g, "备注", "Qt 内部顶层窗口（非用户代码创建）");
            if (n.Snapshot) AddRow(g, "备注", n.SnapshotNote ?? "已关闭（快照）");
            if (n.Transient && !n.Snapshot) AddRow(g, "备注", "浮层（菜单/提示）：收起时也列出，方便核对内容");
        }

        var idGroup = NewGroup("标识");
        AddRow(idGroup, "类名", n.Cls);
        AddRow(idGroup, "角色", n.Role);
        AddRow(idGroup, "objectName", n.ObjectName);
        AddRow(idGroup, "运行时 id", n.Id);

        // 文本和字体属于同一组编辑能力，统一放在一个区域，避免来回找属性。
        bool hasFont = n.Font != null;
        bool hasText = !string.IsNullOrEmpty(n.Name) || n.RichText != null;
        // 有文字/字体语义的控件才给这一段；纯容器类控件（QWidget/QFrame 等）没有
        // setText，摆出来也只能被探针拒绝，徒增噪音。
        var textGroup = NewGroup("文字与字体（回车实时改）");
        if (textish)
        {
            if (n.Masked == true)
            {
                // 密码/掩码输入框：探针不回传明文，也不提供编辑（编辑会把占位掩码写回控件）
                AddRow(textGroup, "文本", "（密码输入框，内容已隐藏）");
            }
            else if (!string.IsNullOrWhiteSpace(n.RichText))
                AddRow(textGroup, n.IsWindow ? "标题 HTML" : "文本 HTML", MakeRichTextEditor(n.RichText, n.Id));
            else if (!n.TextEditable)
            {
                // 有文字但改不了：下拉框的值是 currentText、分组框走 setTitle、
                // 页签走 setTabText(i)、状态栏是 showMessage——都没有 setText。
                // 摆一个编辑器只会让用户改完收到"该控件不支持"的报错，所以给只读行。
                AddRow(textGroup, n.IsWindow ? "窗口标题（只读）" : "文本（只读）", new TextBlock
                {
                    Text = string.IsNullOrEmpty(n.Name) ? "（空）" : n.Name,
                    Foreground = WhiteBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            else
                AddRow(textGroup, n.IsWindow ? "窗口标题" : "文本", MakeEditor(n.Name ?? "", "text", n.Id));
            if (hasFont && hasText && n.RichSegments is not { Count: > 0 })
            {
                AddRow(textGroup, "字体族", MakeFontComboBox(n.Font!.Family, n.Id));
                var fRow = new StackPanel { Orientation = Orientation.Horizontal };
                fRow.Children.Add(MakeNumericEditor(n.Font.Size.ToString(), "fontSize", n.Id, min: 1, max: 500, step: 1, width: 80));
                fRow.Children.Add(new TextBlock
                {
                    Text = " pt", VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0), Foreground = DimBrush,
                });
                AddRow(textGroup, "字号", fRow);
                var styleRow1 = new StackPanel { Orientation = Orientation.Horizontal };
                styleRow1.Children.Add(MakeStyleCheck("加粗", n.Font.Bold, "bold", n.Id));
                styleRow1.Children.Add(MakeStyleCheck("斜体", n.Font.Italic, "italic", n.Id));
                AddRow(textGroup, "字形", styleRow1);
                var styleRow2 = new StackPanel { Orientation = Orientation.Horizontal };
                styleRow2.Children.Add(MakeStyleCheck("下划线", n.Font.Underline, "underline", n.Id));
                styleRow2.Children.Add(MakeStyleCheck("删除线", n.Font.Strikeout, "strikeout", n.Id));
                AddRow(textGroup, "装饰", styleRow2);
            }
        }

        if (textish && n.RichSegments is { Count: > 0 } segments)
        {
            var segGroup = NewGroup("富文本片段（独立编辑）");
            AddRow(segGroup, "说明", "每个片段单独修改颜色、字号、字体和样式；仍保留为一个 QLabel");
            foreach (var seg in segments)
            {
                string shown = string.IsNullOrWhiteSpace(seg.Text) ? "（空白）" : seg.Text;
                AddRow(segGroup, $"片段 {seg.Index + 1}", new TextBlock
                {
                    Text = shown,
                    Foreground = WhiteBrush,
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = shown,
                });
                AddSegmentColorEditable(segGroup, "颜色", seg.Color, seg.Index, n.Id);
                AddRow(segGroup, "字号", MakeSegmentEditor(seg.FontSize > 0 ? seg.FontSize.ToString() : "", seg.Index, "fontSize", n.Id));
                AddRow(segGroup, "字体", MakeSegmentEditor(seg.FontFamily, seg.Index, "fontFamily", n.Id));
                var segStyles = new StackPanel { Orientation = Orientation.Horizontal };
                segStyles.Children.Add(MakeSegmentStyleCheck("加粗", seg.Bold, seg.Index, "bold", n.Id));
                segStyles.Children.Add(MakeSegmentStyleCheck("斜体", seg.Italic, seg.Index, "italic", n.Id));
                segStyles.Children.Add(MakeSegmentStyleCheck("下划线", seg.Underline, seg.Index, "underline", n.Id));
                segStyles.Children.Add(MakeSegmentStyleCheck("删除线", seg.Strikeout, seg.Index, "strikeout", n.Id));
                AddRow(segGroup, "样式", segStyles);
            }
        }

        var geo = NewGroup(n.InLayout ? "几何（受父布局管理，只读）" : "几何（回车实时改）");
        if (n.InLayout)
            AddRow(geo, "说明", "父级布局自动分配位置/大小，手动改动会被立即顶回");
        AddRow(geo, "X", GeoEditor(n.X.ToString(), "x", n.Id, n.InLayout));
        AddRow(geo, "Y", GeoEditor(n.Y.ToString(), "y", n.Id, n.InLayout));
        AddRow(geo, "宽度", GeoEditor(n.W.ToString(), "w", n.Id, n.InLayout, min: 0));
        AddRow(geo, "高度", GeoEditor(n.H.ToString(), "h", n.Id, n.InLayout, min: 0));
        AddRow(geo, "屏幕位置", $"{n.ScreenX}, {n.ScreenY}");
        if (n.SizeHint != null) AddRow(geo, "sizeHint", $"{n.SizeHint.W} × {n.SizeHint.H}");
        if (n.SizePolicy != null) AddRow(geo, "sizePolicy", $"{n.SizePolicy.H} / {n.SizePolicy.V}");

        var state = NewGroup("状态（点击实时改）");
        // 可见性从只读升级为可切换（OPT-028 PyQt 侧补齐）。
        // 分寸：隐藏后「不显示隐藏元素」的默认过滤会把它从树里藏起来，
        // 但面板仍停在这个节点上——取消勾选即可恢复，提示里说清这一点。
        var chkVisible = MakeStyleCheck("显示", n.Visible, "visible", n.Id);
        chkVisible.ToolTip = "取消勾选 = 运行时隐藏（源码回写为 setVisible(False)）。"
            + "隐藏后在树里默认看不到，这里保持选中即可改回来";
        AddRow(state, "可见性", chkVisible);
        var chkEnabled = MakeStyleCheck("启用", n.Enabled, "enabled", n.Id);
        AddRow(state, "启用状态", chkEnabled);
        // 窗口透明度：只有顶层窗口给（对子控件 Qt 会静默忽略，探针也会拒绝）
        if (n.IsWindow)
        {
            var opText = (n.WindowOpacity ?? 1.0).ToString("0.##");
            AddRow(state, "窗口透明度", MakeNumericEditor(opText, "windowOpacity", n.Id,
                min: 0, max: 1, step: 0.05, width: 80));
        }
        if (n.Checked.HasValue)
        {
            var chkChecked = MakeStyleCheck("选中", n.Checked.Value, "checked", n.Id);
            AddRow(state, "选中状态", chkChecked);
        }
        AddRow(state, "直接子控件", n.ChildCount.ToString());

        // 数据类控件：条数与当前页。
        // 光有外壳不够——"这个表格几行几列""下拉现在停在第几项""这是第几个页签"
        // 是查数据类界面时最先要回答的问题，而它们都不是 QWidget 属性。
        if (n.ItemCount.HasValue || n.RowCount.HasValue)
        {
            var data = NewGroup("数据");
            if (n.RowCount.HasValue && n.ColumnCount.HasValue)
                AddRow(data, "规模", $"{n.RowCount} 行 × {n.ColumnCount} 列");
            if (n.ItemCount.HasValue) AddRow(data, "条数", n.ItemCount.Value.ToString());
            if (n.CurrentIndex.HasValue) AddRow(data, "当前页/项", n.CurrentIndex.Value.ToString());
            if (n.ChildCount > 0)
                AddRow(data, "已列出", $"{n.ChildCount} 条（内容多时会截断，见各子节点说明）");
        }

        // 按控件能力分类显示外观属性
        string wCategory = ClassifyWidget(n.Cls, hasText, n.Layout != null, n.HasPixmap);

        var look = NewGroup($"外观（{wCategory}·回车实时改）");
        // 有文字的控件显示前景色；所有控件显示背景色
        if (hasText && n.RichSegments is not { Count: > 0 })
            AddColorEditable(look, "文字颜色", string.IsNullOrEmpty(n.Fg) ? "#FFFFFF" : n.Fg!, "fg", n.Id, n.RichText != null ? "富文本" : null, n.Name);
        AddColorEditable(look, "背景色", string.IsNullOrEmpty(n.Bg) ? "#1B1B1F" : n.Bg!, "bg", n.Id);

        // 圆角：走 QSS border-radius（与颜色/字号同一条注入通道，回写进源码 setStyleSheet）
        AddRow(look, "圆角", MakeNumericEditor(n.Radius, "radius", n.Id, min: 0, max: 500, step: 1, width: 80));

        // 悬浮态（QSS :hover 伪状态）：有文字的控件才给（按钮/标签类最有意义）
        if (hasText)
        {
            AddColorEditable(look, "悬浮文字", string.IsNullOrEmpty(n.HoverFg) ? "#FFFFFF" : n.HoverFg!, "hoverFg", n.Id);
            AddColorEditable(look, "悬浮背景", string.IsNullOrEmpty(n.HoverBg) ? "#2A2A34" : n.HoverBg!, "hoverBg", n.Id);
        }

        // 文字对齐（有 alignment 的控件，如 QLabel/QPushButton）
        if (n.Alignment.HasValue)
        {
            AddRow(look, "文字对齐", MakeAlignmentCombo(n.Alignment, n.Id));
        }

        // 滚动条样式（滚动区容器/滚动条本身）：QScrollBar 子控件 QSS
        if (n.Cls.Contains("Scroll") || n.Cls.Contains("TextEdit") || n.Cls.Contains("TableView")
            || n.Cls.Contains("ListView") || n.Cls.Contains("TreeView") || n.Cls.Contains("PlainText"))
        {
            var sbGroup = NewGroup("滚动条样式（QSS 子控件）");
            AddRow(sbGroup, "宽度", MakeNumericEditor("", "scrollbarWidth", n.Id, min: 4, max: 40, step: 1, width: 80));
            AddColorEditable(sbGroup, "滑块颜色", "#555560", "scrollbarHandle", n.Id);
            AddColorEditable(sbGroup, "轨道颜色", "#1B1B1F", "scrollbarGroove", n.Id);
            PropsPanel.Children.Add(sbGroup);
        }

        // 工具提示（所有控件）
        AddRow(look, "工具提示", MakeEditor(n.ToolTip ?? "", "toolTip", n.Id));

        // 占位符文本（输入类控件）
        if (!string.IsNullOrEmpty(n.PlaceholderText) || n.Cls.Contains("LineEdit") || n.Cls.Contains("TextEdit") || n.Cls.Contains("SpinBox") || n.Cls.Contains("ComboBox"))
        {
            AddRow(look, "占位符", MakeEditor(n.PlaceholderText ?? "", "placeholderText", n.Id));
        }

        // 数值（SpinBox/Slider/ProgressBar 等）
        if (n.Cls.Contains("SpinBox") || n.Cls.Contains("Slider") || n.Cls.Contains("ProgressBar") || n.Cls.Contains("Dial") || n.Cls.Contains("ScrollBar"))
        {
            string initVal = n.Value.HasValue ? n.Value.Value.ToString() : "0";
            AddRow(look, "当前值", MakeNumericEditor(initVal, "value", n.Id, min: -100000, max: 1000000, step: 1, width: 80));
        }

        // 最小/最大尺寸约束
        if (n.MinimumSize != null || n.MaximumSize != null)
        {
            var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
            if (n.MinimumSize != null)
            {
                sizeRow.Children.Add(MakeNumericEditor(n.MinimumSize.W.ToString(), "minimumWidth", n.Id, min: 0, max: 10000, step: 1, width: 76));
                sizeRow.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), Foreground = DimBrush });
                sizeRow.Children.Add(MakeNumericEditor(n.MinimumSize.H.ToString(), "minimumHeight", n.Id, min: 0, max: 10000, step: 1, width: 76));
            }
            AddRow(look, "最小尺寸 宽×高", sizeRow);
            var maxRow = new StackPanel { Orientation = Orientation.Horizontal };
            if (n.MaximumSize != null)
            {
                maxRow.Children.Add(MakeNumericEditor(n.MaximumSize.W.ToString(), "maximumWidth", n.Id, min: 0, max: 100000, step: 1, width: 76));
                maxRow.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), Foreground = DimBrush });
                maxRow.Children.Add(MakeNumericEditor(n.MaximumSize.H.ToString(), "maximumHeight", n.Id, min: 0, max: 100000, step: 1, width: 76));
            }
            AddRow(look, "最大尺寸 宽×高", maxRow);
        }

        // SVG 描边（text 是 <svg> 字符串的控件）
        if (!string.IsNullOrEmpty(n.SvgStroke) || !string.IsNullOrEmpty(n.SvgStrokeWidth))
        {
            if (!string.IsNullOrEmpty(n.SvgStroke))
                AddColorEditable(look, "描边颜色", n.SvgStroke!, "svgStroke", n.Id);
            if (!string.IsNullOrEmpty(n.SvgStrokeWidth))
                AddRow(look, "描边宽度", MakeNumericEditor(n.SvgStrokeWidth!, "svgStrokeWidth", n.Id, min: 0, max: 20, step: 0.5, width: 70));
        }

        // 图片信息（有 pixmap 的控件）
        if (n.HasPixmap)
        {
            // 图片显示尺寸：宽/高可编辑（实时缩放 pixmap）
            var pixSizeRow = new StackPanel { Orientation = Orientation.Horizontal };
            var pw = n.PixmapSize != null ? n.PixmapSize.W.ToString() : "0";
            var ph = n.PixmapSize != null ? n.PixmapSize.H.ToString() : "0";
            pixSizeRow.Children.Add(MakeNumericEditor(pw, "pixmapWidth", n.Id, min: 1, max: 4096, step: 1, width: 70));
            var xLabel = new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush, Margin = new Thickness(4, 0, 4, 0) };
            pixSizeRow.Children.Add(xLabel);
            pixSizeRow.Children.Add(MakeNumericEditor(ph, "pixmapHeight", n.Id, min: 1, max: 4096, step: 1, width: 70));
            var pxLabel = new TextBlock { Text = " px", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush, Margin = new Thickness(4, 0, 0, 0) };
            pixSizeRow.Children.Add(pxLabel);
            AddRow(look, "图片尺寸", pixSizeRow);

            // 图片路径：可直接编辑回车换图；右侧"选择图片"按钮打开文件对话框
            var picRow = new StackPanel { Orientation = Orientation.Vertical };
            var pathEdit = MakeEditor(n.PixmapPath ?? "", "pixmapPath", n.Id);
            pathEdit.HorizontalAlignment = HorizontalAlignment.Stretch;
            pathEdit.MinWidth = 0;
            pathEdit.ToolTip = string.IsNullOrEmpty(n.PixmapPath)
                ? "未追踪到原始路径，可直接输入新路径回车生效"
                : $"来源: {n.PixmapPathSource ?? "unknown"}；可直接编辑回车换图";
            if (string.IsNullOrEmpty(n.PixmapPath))
                pathEdit.Foreground = DimBrush;
            var btnPick = new Button
            {
                Content = "选择图片",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 4, 0, 0),
            };
            btnPick.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.svg|所有文件|*.*",
                    Title = "选择图片",
                };
                if (dlg.ShowDialog() == true)
                {
                    pathEdit.Text = dlg.FileName;
                    _session.SendCommand($"SET:{n.Id[1..]}:pixmapPath:{dlg.FileName}");
                }
            };
            picRow.Children.Add(pathEdit);
            picRow.Children.Add(btnPick);
            AddRow(look, "图片路径", picRow);

            // 自适应大小（scaledContents）
            var chkScale = new CheckBox { Content = "自适应控件大小", VerticalAlignment = VerticalAlignment.Center };
            chkScale.IsChecked = n.ScaledContents == true;
            chkScale.Checked += (_, _) =>
            {
                if (!_rendering) _session.SendCommand($"SET:{n.Id[1..]}:scaledContents:1");
            };
            chkScale.Unchecked += (_, _) =>
            {
                if (!_rendering) _session.SendCommand($"SET:{n.Id[1..]}:scaledContents:0");
            };
            AddRow(look, "显示方式", chkScale);
        }

        // 图标控件不一定有 pixmap（例如 QPushButton/QToolButton），单独显示图标入口。
        if (n.HasIcon)
        {
            var iconInfo = n.IconSize != null ? $"{n.IconSize.W} × {n.IconSize.H} px" : "已设置";
            AddRow(look, "图标尺寸", iconInfo);
            if (!string.IsNullOrEmpty(n.IconPath) || n.HasIcon)
            {
                var iconRow = new StackPanel { Orientation = Orientation.Vertical };
                var iconPathBox = MakeEditor(n.IconPath ?? "", "iconPath", n.Id);
                iconPathBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                iconPathBox.MinWidth = 0;
                iconPathBox.FontFamily = new FontFamily("Cascadia Mono,Consolas");
                iconPathBox.ToolTip = string.IsNullOrEmpty(n.IconPath)
                    ? "未追踪到原始路径，可输入新图标路径回车生效"
                    : $"来源: {n.IconPathSource ?? "unknown"}；可编辑回车换图";
                var iconPick = new Button
                { Content = "选择图标", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 4, 0, 0) };
                iconPick.Click += (_, _) =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog
                    { Filter = "图标文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.svg|所有文件|*.*", Title = "选择图标" };
                    if (dlg.ShowDialog() == true)
                    {
                        iconPathBox.Text = dlg.FileName;
                        _session.SendCommand($"SET:{n.Id[1..]}:iconPath:{dlg.FileName}");
                    }
                };
                iconRow.Children.Add(iconPathBox);
                iconRow.Children.Add(iconPick);
                AddRow(look, "图标路径", iconRow);
            }
        }

        // 自绘控件提示
        if (n.IsCustomPaint)
        {
            AddRow(look, "自绘控件", "该控件重写了 paintEvent，描边/绘制逻辑在源码中，需手动修改");
        }

        // 父级布局参数（本控件被哪个布局管，边距/间距/拉伸可实时改）
        if (n.ParentLayout != null)
        {
            var pl = NewGroup("布局位置（回车实时改）");
            AddRow(pl, "布局类型", n.ParentLayout.Type);
            var pm = n.ParentLayout.Margin;
            if (pm is { Count: 4 })
            {
                var mRow = new StackPanel { Orientation = Orientation.Horizontal };
                mRow.Children.Add(MakeNumericEditor(pm[0].ToString(), "marginL", n.Id, min: 0, max: 500, step: 1, width: 55));
                mRow.Children.Add(new TextBlock { Text = " 左", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
                mRow.Children.Add(MakeNumericEditor(pm[1].ToString(), "marginT", n.Id, min: 0, max: 500, step: 1, width: 55));
                mRow.Children.Add(new TextBlock { Text = " 上", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
                mRow.Children.Add(MakeNumericEditor(pm[2].ToString(), "marginR", n.Id, min: 0, max: 500, step: 1, width: 55));
                mRow.Children.Add(new TextBlock { Text = " 右", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
                mRow.Children.Add(MakeNumericEditor(pm[3].ToString(), "marginB", n.Id, min: 0, max: 500, step: 1, width: 55));
                mRow.Children.Add(new TextBlock { Text = " 下", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
                AddRow(pl, "边距", mRow);
            }
            var sRow = new StackPanel { Orientation = Orientation.Horizontal };
            sRow.Children.Add(MakeNumericEditor(n.ParentLayout.Spacing.ToString(), "spacing", n.Id, min: 0, max: 200, step: 1, width: 60));
            sRow.Children.Add(new TextBlock { Text = " px（控件之间）", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
            AddRow(pl, "间距", sRow);
            var stRow = new StackPanel { Orientation = Orientation.Horizontal };
            stRow.Children.Add(MakeNumericEditor(n.ParentLayout.Stretch.ToString(), "stretch", n.Id, min: 0, max: 100, step: 1, width: 60));
            stRow.Children.Add(new TextBlock { Text = "（越大越占多余空间）", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
            AddRow(pl, "拉伸", stRow);
        }

        if (n.Layout != null)
        {
            // 低频：布局参数通常定一次就不动，折叠起来（点标题展开，一行不会少）
            var lay = NewCollapsibleGroup("容器自身布局");
            AddRow(lay, "布局类型", n.Layout.Type);
            if (n.Layout.Margin is { Count: 4 } m)
                AddRow(lay, "内边距 L/T/R/B", $"{m[0]}, {m[1]}, {m[2]}, {m[3]}");
            AddRow(lay, "间距 spacing", n.Layout.Spacing.ToString());
        }

        if (!string.IsNullOrWhiteSpace(n.StyleSheet))
        {
            var qss = NewGroup("QSS 样式表（Ctrl+Enter 应用）");
            var box = new TextBox
            {
                Text = n.StyleSheet,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                FontSize = 11,
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
                Foreground = WhiteBrush,
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1), AcceptsReturn = true, };
            string _qssOrig = n.StyleSheet;
            box.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0)
                {
                    if (!_rendering && box.Text != _qssOrig)
                    {
                        _session.SendCommand($"SET:{n.Id[1..]}:styleSheet:{box.Text}");
                        _qssOrig = box.Text;
                    }
                    e.Handled = true;
                }
            };
            box.LostFocus += (_, _) =>
            {
                if (!_rendering && box.Text != _qssOrig)
                {
                    _session.SendCommand($"SET:{n.Id[1..]}:styleSheet:{box.Text}");
                    _qssOrig = box.Text;
                }
            };
            _propertyCommitters.Add(() =>
            {
                if (!_rendering && box.Text != _qssOrig)
                {
                    _session.SendCommand($"SET:{n.Id[1..]}:styleSheet:{box.Text}");
                    _qssOrig = box.Text;
                }
            });
            _editorKeys[box] = QScope.Host.Web.EditorKeys.Of("styleSheet");   // 面板重建后恢复焦点/光标
            AddRow(qss, "", box);
        }

        // 低频：多数时候只是"看一眼在哪行"，折叠起来
        var src = NewCollapsibleGroup("源码定位");
        if (!string.IsNullOrEmpty(n.SrcPath))
        {
            AddRow(src, "创建位置", n.SrcPath);
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var btnCode = new Button
            {
                Content = "在 VSCode 中打开", Style = (Style)FindResource("AccentBtn"),
                Margin = new Thickness(0, 4, 8, 0),
            };
            string srcPath = n.SrcPath;
            btnCode.Click += (_, _) => OpenInVsCode(srcPath);
            var btnCopy = new Button { Content = "复制路径", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 4, 0, 0) };
            btnCopy.Click += (_, _) => Clipboard.SetText(srcPath);
            // 保存修改统一走顶部工具栏按钮，此处仅放「打开 / 复制」
            btnPanel.Children.Add(btnCode);
            btnPanel.Children.Add(btnCopy);
            AddRow(src, "", btnPanel);
        }
        else
        {
            AddRow(src, "创建位置", "无（Qt 内部创建，非用户代码）");
        }

        // 说明：告诉用户面板为什么长这样（段落按元素类型组织）
        // 低频：讲解性文字，看一遍就够，折叠起来
        var note = NewCollapsibleGroup("说明");
        AddRow(note, "元素类别", ElementProfile.CategoryLabel(ElementProfile.Dominant(facts))
            + "（段落按元素类型组织：没文字语义的控件不再摆改不动的文本框）");
        AddRow(note, "修改方式", "数值类属性回车实时改；文字停顿 300ms 或回车即提交；"
            + "颜色/字号等改动会立刻在页面上生效。改错了可以 Ctrl+Z 单步撤销。");
    }

    private GroupBox NewGroup(string header)
    {
        var gb = new GroupBox
        {
            Header = header,
            Style = (Style)FindResource("GroupBoxStyle"),
            Content = new StackPanel(),
        };
        PropsPanel.Children.Add(gb);
        return gb;
    }

    /// <summary>
    /// 可折叠分组：默认收起，点标题展开。
    ///
    /// 为什么需要：属性面板里有一批**低频只读**段落（说明 / 源码定位 / 容器自身布局），
    /// 每次选中都固定占 90+ px。实测一个普通按钮的面板总高 1064px，而窗口可视区
    /// 只有 600 出头——于是想看一眼最下面的「说明」得滚到底，常用的文字/颜色反而
    /// 被挤上去。折叠后这三段各只占一行标题。
    ///
    /// 折叠不等于隐藏：属性一行都没少，点一下就能看到、能改。与网页侧
    /// WebModeController.NewCollapsibleGroup 是同一套交互，两边不该不一致。
    /// </summary>
    private GroupBox NewCollapsibleGroup(string header, bool expanded = false)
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
            HorizontalContentAlignment = HorizontalAlignment.Left,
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
            Style = (Style)FindResource("GroupBoxStyle"),
            Content = body,
        };
        PropsPanel.Children.Add(gb);
        return gb;
    }

    private static void AddRow(GroupBox gb, string label, string? value)
    {
        var panel = (StackPanel)gb.Content;
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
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
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, Foreground = DimBrush, Margin = new Thickness(0, 1, 6, 1) };
        Grid.SetColumn(l, 0);
        Grid.SetColumn(element, 1);
        grid.Children.Add(l);
        grid.Children.Add(element);
        panel.Children.Add(grid);
    }

    private TextBox MakeEditor(string value, string prop, string nodeId)
    {
        var tb = new TextBox
        {
            Text = value ?? "",
            Padding = new Thickness(4, 2, 4, 2),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            AcceptsReturn = false,
        };
        string _original = tb.Text ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = tb.Text ?? "";
            if (v == _original) return;
            _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{v}");
            _original = v;
        }
        // 停顿 300ms 自动提交（+ 回车立即 + 失焦兜底），见 DebouncedCommit
        _propertyCommitters.Add(DebouncedCommit.Bind(tb, () => !_rendering, Commit));
        tb.Tag = _propertyCommitters[^1];
        _editorKeys[tb] = QScope.Host.Web.EditorKeys.Of(prop);
        return tb;
    }

    private TextBox MakeSegmentEditor(string value, int segmentIndex, string prop, string nodeId)
    {
        var tb = new TextBox
        {
            Text = value ?? "",
            Padding = new Thickness(4, 2, 4, 2),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            AcceptsReturn = false,
        };
        string original = tb.Text ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = tb.Text ?? "";
            if (v == original) return;
            _session.SendCommand($"SETSEG:{nodeId[1..]}:{segmentIndex}:{prop}:{v}");
            original = v;
        }
        // 停顿 300ms 自动提交（+ 回车立即 + 失焦兜底），见 DebouncedCommit
        _propertyCommitters.Add(DebouncedCommit.Bind(tb, () => !_rendering, Commit));
        tb.Tag = _propertyCommitters[^1];
        // 富文本多个片段共用同一批属性名：键必须带片段索引，否则重建后焦点会跳到第一个片段
        _editorKeys[tb] = QScope.Host.Web.EditorKeys.Of(prop, segmentIndex);
        return tb;
    }

    private CheckBox MakeSegmentStyleCheck(string label, bool initial, int segmentIndex, string prop, string nodeId)
    {
        var chk = new CheckBox
        {
            Content = label,
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        chk.Checked += (_, _) =>
        {
            if (!_rendering) _session.SendCommand($"SETSEG:{nodeId[1..]}:{segmentIndex}:{prop}:1");
        };
        chk.Unchecked += (_, _) =>
        {
            if (!_rendering) _session.SendCommand($"SETSEG:{nodeId[1..]}:{segmentIndex}:{prop}:0");
        };
        return chk;
    }

    private void AddSegmentColorEditable(GroupBox gb, string label, string hex, int segmentIndex, string nodeId)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        string initial = string.IsNullOrWhiteSpace(hex) ? "" : hex.ToUpperInvariant();
        var tb = MakeSegmentEditor(initial, segmentIndex, "color", nodeId);
        tb.Width = 110;
        try
        {
            var color = string.IsNullOrWhiteSpace(hex)
                ? Colors.White
                : (Color)ColorConverter.ConvertFromString(hex);
            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "点击选取颜色",
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                var dlg = new Views.ColorPickerDialog(color) { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    var chosen = dlg.Selected;
                    swatch.Background = new SolidColorBrush(chosen);
                    tb.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
                    tb.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                }
            };
            panel.Children.Add(swatch);
        }
        catch { /* 颜色解析失败：不画色块，只留输入框（功能不丢，只是少了取色入口） */ }
        panel.Children.Add(tb);
        AddRow(gb, label, panel);
    }

    private FrameworkElement GeoEditor(string value, string prop, string nodeId, bool locked,
        double min = -10000, double max = 100000)
    {
        var el = MakeNumericEditor(value, prop, nodeId, min: min, max: max, step: 1, width: 80);
        if (locked) el.IsEnabled = false;
        return el;
    }

    /// <summary>数字微调控件：输入框 + 上下箭头按钮，点击/按住可增减。</summary>
    /// <summary>富文本 HTML 编辑器：可直接编辑 HTML，工具栏快速插入加粗/斜体/下划线/颜色标签。</summary>
    private FrameworkElement MakeRichTextEditor(string html, string nodeId)
    {
        var panel = new StackPanel();

        // ---- 工具栏 ----
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        // 面板打开时的原始 HTML：保存提交时只有它真的变了才发 SET:text。
        // 否则「保存修改」会无条件把面板里这份旧 HTML 发出去，覆盖用户刚用
        // 片段样式勾选框（SETSEG）做出来的改动。
        string initialHtml = html ?? "";
        var tb = new TextBox
        {
            Text = initialHtml,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas"),
            FontSize = 11,
            MaxHeight = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = Brushes.White,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 2, 4, 2),
        };

        void WrapSel(string openTag, string closeTag)
        {
            if (tb.SelectionLength > 0)
            {
                string sel = tb.SelectedText;
                int start = tb.SelectionStart;
                tb.SelectedText = openTag + sel + closeTag;
                tb.Select(start + openTag.Length, sel.Length);
            }
            else
            {
                int pos = tb.CaretIndex;
                tb.Text = tb.Text.Insert(pos, openTag + closeTag);
                tb.Select(pos + openTag.Length, 0);
            }
            tb.Focus();
        }

        Button MakeBtn(string label, string tooltip, Action onClick)
        {
            var b = new Button
            {
                Content = label,
                ToolTip = tooltip,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x4C)),
                BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, };
            b.Click += (_, _) => onClick();
            return b;
        }

        toolbar.Children.Add(MakeBtn("B", "加粗", () => WrapSel("<b>", "</b>")));
        toolbar.Children.Add(MakeBtn("I", "斜体", () => WrapSel("<i>", "</i>")));
        toolbar.Children.Add(MakeBtn("U", "下划线", () => WrapSel("<u>", "</u>")));

        var colorBtn = MakeBtn("颜色", "给选中文字加颜色", () =>
        {
            var dlg = new Views.ColorPickerDialog(Colors.White) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                var hex = $"#{dlg.Selected.R:X2}{dlg.Selected.G:X2}{dlg.Selected.B:X2}";
                WrapSel($"<span style='color:{hex}'>", "</span>");
            }
        });
        toolbar.Children.Add(colorBtn);

        var clearBtn = MakeBtn("清除格式", "去掉所有HTML标签转纯文本", () =>
        {
            // tb 就是 HTML 编辑器，发送的正是要转纯文本的 HTML，语义正确。
            _session.SendCommand($"SET:{nodeId[1..]}:plainText:{tb.Text}");
            AppendLog($"已清除富文本格式：{nodeId}");
        });
        toolbar.Children.Add(clearBtn);

        void CommitRichText()
        {
            if (_rendering) return;
            // 用户没改过 HTML 编辑器内容时不提交：避免保存时用旧 HTML 覆盖
            // 片段样式（SETSEG）刚生效的结果。
            if (string.Equals(tb.Text ?? "", initialHtml, StringComparison.Ordinal)) return;
            _session.SendCommand($"SET:{nodeId[1..]}:text:{tb.Text}");
            initialHtml = tb.Text ?? "";
        }
        _propertyCommitters.Add(CommitRichText);
        _editorKeys[tb] = QScope.Host.Web.EditorKeys.Of("richText");   // 面板重建后恢复焦点/光标（内容由失焦时落地）
        // 失焦自动应用
        tb.LostFocus += (_, _) => CommitRichText();

        panel.Children.Add(toolbar);
        panel.Children.Add(tb);
        return panel;
    }

    /// <summary>
    /// 系统字体名（排序后只枚举一次）。属性面板每次重建都会调用字体下拉框，
    /// 而 Fonts.SystemFontFamilies 在中文 Windows 上要枚举两三百个字体、
    /// 每次排序都有可感知成本——选中不同控件时会反复付这个成本，故做静态缓存。
    /// 仅允许在 UI 线程调用（由 MakeFontComboBox 保证）。
    /// </summary>
    private static List<string>? _systemFontNames;

    private static List<string> SystemFontNames()
        => _systemFontNames ??= Fonts.SystemFontFamilies
            .Select(f => f.Source)
            .OrderBy(s => s, StringComparer.CurrentCulture)
            .ToList();

    private ComboBox MakeFontComboBox(string currentFont, string nodeId)
    {
        var cb = new ComboBox
        {
            IsEditable = true,
            IsTextSearchEnabled = true,
            Padding = new Thickness(6, 1, 2, 1),
            MinWidth = 100,
            MaxHeight = 24,
        };
        // 填充系统字体（走缓存，不在每次面板重建时重新枚举）
        foreach (var name in SystemFontNames())
        {
            cb.Items.Add(name);
        }
        // 设置当前值
        cb.Text = currentFont ?? "";
        if (!string.IsNullOrEmpty(currentFont) && cb.Items.Contains(currentFont))
            cb.SelectedItem = currentFont;

        string _original = cb.Text?.Trim() ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = (cb.SelectedItem as string ?? cb.Text)?.Trim() ?? "";
            if (string.IsNullOrEmpty(v) || v == _original) return;
            _session.SendCommand($"SET:{nodeId[1..]}:fontFamily:{v}");
            _original = v;
        }
        _propertyCommitters.Add(Commit);
        cb.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(Commit, System.Windows.Threading.DispatcherPriority.Input);
        cb.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
        };
        cb.LostFocus += (_, _) => Commit();
        return cb;
    }

    private FrameworkElement MakeNumericEditor(string value, string prop, string nodeId,
        double min = 0, double max = 100000, double step = 1, double? width = null)
    {
        var grid = new Grid();
        if (width.HasValue) grid.Width = width.Value;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

        var tb = new TextBox
        {
            Text = value ?? "",
            Padding = new Thickness(4, 2, 2, 2),
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1C)),
            Foreground = WhiteBrush,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1, 1, 0, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(tb, 0);
        grid.Children.Add(tb);

        var btnGrid = new Grid();
        btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(btnGrid, 1);

        var btnUp = new System.Windows.Controls.Primitives.RepeatButton
        {
            Content = "▲",
            FontSize = 8,
            Padding = new Thickness(0), Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)),
            Foreground = DimBrush,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 1, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        Grid.SetRow(btnUp, 0);

        var btnDown = new System.Windows.Controls.Primitives.RepeatButton
        {
            Content = "▼",
            FontSize = 8,
            Padding = new Thickness(0), Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x30)),
            Foreground = DimBrush,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 1, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        Grid.SetRow(btnDown, 1);

        btnGrid.Children.Add(btnUp);
        btnGrid.Children.Add(btnDown);
        grid.Children.Add(btnGrid);

        string _orig = tb.Text?.Trim() ?? "";
        // 微调连点合并：每次 SET 都会让探针全量重抓树，连点会形成命令洪流；
        // 120ms 防抖窗内只发最后一次值，本地显示与提交语义保持不变。
        var stepTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        string? pendingSet = null;
        stepTimer.Tick += (_, _) =>
        {
            stepTimer.Stop();
            var pv = pendingSet;
            pendingSet = null;
            if (pv != null) _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{pv}");
        };
        void Commit()
        {
            // 有待发的微调值时优先立即发出，保证"保存修改"不会漏掉最后一次点击
            if (pendingSet != null)
            {
                var pv = pendingSet;
                pendingSet = null;
                stepTimer.Stop();
                _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{pv}");
            }
            if (_rendering) return;
            string v = tb.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(v) || v == _orig) return;
            _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{v}");
            _orig = v;
        }
        _propertyCommitters.Add(Commit);
        var _numDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _numDebounce.Tick += (_, _) => Commit();
        tb.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            _numDebounce.Stop();
            _numDebounce.Start();   // 输入停顿即实时生效
        };
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
        };
        tb.LostFocus += (_, _) => Commit();
        tb.Tag = (Action)Commit;   // 供面板重建前强制提交（FlushFocusedEditor）
        _editorKeys[tb] = QScope.Host.Web.EditorKeys.Of(prop);

        void Step(double delta)
        {
            if (_rendering) return;
            // 与网页侧 MakeNum 共用同一份步进语义（见 NumericStep）
            string v = QScope.Host.Web.NumericStep.Next(tb.Text, delta, min, max);
            tb.Text = v;
            _orig = v;
            pendingSet = v;
            stepTimer.Stop();
            stepTimer.Start();
        }
        btnUp.Click += (_, _) => Step(step);
        btnDown.Click += (_, _) => Step(-step);

        // 鼠标悬停高亮
        btnUp.MouseEnter += (_, _) => btnUp.Foreground = WhiteBrush;
        btnUp.MouseLeave += (_, _) => btnUp.Foreground = DimBrush;
        btnDown.MouseEnter += (_, _) => btnDown.Foreground = WhiteBrush;
        btnDown.MouseLeave += (_, _) => btnDown.Foreground = DimBrush;

        return grid;
    }

    /// <summary>控件类型分类（小白友好的中文标签）。</summary>
    private static string ClassifyWidget(string cls, bool hasText, bool hasLayout, bool hasPixmap = false)
    {
        // 纯图片控件（有 pixmap 且无文字）优先归为图片类
        if (hasPixmap && !hasText)
            return "图片类";
        if (cls.EndsWith("Label") || cls.EndsWith("PushButton") || cls.EndsWith("ToolButton")
            || cls.EndsWith("CheckBox") || cls.EndsWith("RadioButton") || cls.EndsWith("GroupBox")
            || cls.EndsWith("CommandLinkButton") || cls == "QCommandLinkButton")
            return "文字类";
        if (cls.EndsWith("LineEdit") || cls.EndsWith("TextEdit") || cls.EndsWith("PlainTextEdit")
            || cls.EndsWith("SpinBox") || cls.EndsWith("DoubleSpinBox") || cls.EndsWith("ComboBox")
            || cls.EndsWith("Slider") || cls.EndsWith("ProgressBar") || cls.EndsWith("Dial"))
            return "输入类";
        if (hasLayout || cls.EndsWith("Widget") || cls.EndsWith("Frame") || cls.EndsWith("Dialog")
            || cls.EndsWith("MainWindow") || cls.EndsWith("ScrollArea") || cls.EndsWith("Splitter")
            || cls.EndsWith("TabWidget") || cls.EndsWith("StackedWidget") || cls.EndsWith("DockWidget")
            || cls.EndsWith("ToolBox"))
            return "容器类";
        if (cls.EndsWith("View") || cls.EndsWith("GraphicsView") || cls.EndsWith("OpenGLWidget"))
            return "绘制/视图类";
        return "通用类";
    }

    /// <summary>创建字体样式勾选框（加粗/斜体/下划线/删除线）。</summary>
    private CheckBox MakeStyleCheck(string label, bool initial, string prop, string nodeId)
    {
        var chk = new CheckBox { Content = label, VerticalAlignment = VerticalAlignment.Center };
        chk.IsChecked = initial;
        chk.Checked += (_, _) =>
        {
            if (!_rendering) _session.SendCommand($"SET:{nodeId[1..]}:{prop}:1");
        };
        chk.Unchecked += (_, _) =>
        {
            if (!_rendering) _session.SendCommand($"SET:{nodeId[1..]}:{prop}:0");
        };
        return chk;
    }

    /// <summary>创建文字对齐下拉框（左/中/右/上/下）。</summary>
    private ComboBox MakeAlignmentCombo(int? current, string nodeId)
    {
        // Qt.AlignmentFlag 常用值
        var items = new (string Label, int Value)[]
        {
            ("左对齐", 1),       // AlignLeft
            ("水平居中", 4),     // AlignHCenter
            ("右对齐", 2),       // AlignRight
            ("顶部对齐", 32),    // AlignTop
            ("垂直居中", 128),   // AlignVCenter
            ("底部对齐", 64),    // AlignBottom
            ("完全居中", 132),   // AlignCenter = HCenter | VCenter
        };
        var cb = new ComboBox { Padding = new Thickness(4, 2, 4, 2) };
        foreach (var (label, val) in items)
        {
            cb.Items.Add(new ComboBoxItem { Content = label, Tag = val });
            if (current == val) cb.SelectedIndex = cb.Items.Count - 1;
        }
        if (cb.SelectedIndex < 0 && current.HasValue)
        {
            // 自定义位组合，显示为"自定义"
            cb.Items.Insert(0, new ComboBoxItem { Content = $"自定义({current})", Tag = current.Value });
            cb.SelectedIndex = 0;
        }
        cb.SelectionChanged += (_, _) =>
        {
            if (_rendering) return;
            if (cb.SelectedItem is ComboBoxItem item && item.Tag is int v)
                _session.SendCommand($"SET:{nodeId[1..]}:alignment:{v}");
        };
        return cb;
    }

    private void AddColorEditable(GroupBox gb, string label, string hex, string prop, string nodeId, string? note = null, string? plainText = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var tb = MakeEditor(hex.ToUpperInvariant(), prop, nodeId);
        tb.Width = 110;

        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var swatch = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "点击选取颜色",
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                var dlg = new Views.ColorPickerDialog(color) { Owner = this };
                if (dlg.ShowDialog() == true)
                {
                    var chosen = dlg.Selected;
                    swatch.Background = new SolidColorBrush(chosen);
                    tb.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
                    tb.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                }
            };
            panel.Children.Add(swatch);
        }
        catch { /* 颜色解析失败：只留 hex 输入框 */ }
        panel.Children.Add(tb);
        if (!string.IsNullOrEmpty(note))
        {
            panel.Children.Add(new TextBlock
            {
                Text = note,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x40)),
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                ToolTip = "该控件使用富文本（HTML），内联颜色优先级高于文字颜色设置",
            });
            // 富文本控件：清除格式按钮，转成纯文本后颜色设置才能生效
            var clearBtn = new Button
            {
                Content = "清除格式",
                FontSize = 10,
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x42)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x40)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x60)),
                BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "清除富文本格式（HTML标签），转为纯文本后文字颜色设置才能生效", };
            clearBtn.Click += (_, _) =>
            {
                // 注意：这里的 tb 是「颜色」输入框，绝不能把它的值当文本发出去
                //（否则控件文字会变成 #RRGGBB）。发送的是该控件当前的纯文本，
                // 探针去掉 HTML 标签后设回纯文本，从而清除富文本格式。
                _session.SendCommand($"SET:{nodeId[1..]}:plainText:{plainText ?? ""}");
                AppendLog($"已清除富文本格式：{nodeId}");
            };
            panel.Children.Add(clearBtn);
        }
        AddRow(gb, label, panel);
    }

    // ---------------- 源码回写预览 ----------------

    // ---------------- PyQt 模式撤销（Ctrl+Z） ----------------

    /// <summary>
    /// 记一条撤销信息。只认属性改动 `SET:&lt;id&gt;:&lt;prop&gt;:&lt;value&gt;`；
    /// `SETSEG`（富文本片段）、SELECT、PICK、UNSET 自己等都不进栈。
    /// 原值由探针在改动前记下（探针才拿得到控件真实状态），这里只管顺序。
    /// </summary>
    private void RecordPyQtUndo(string cmd)
    {
        if (_mode != "pyqt") return;
        if (!cmd.StartsWith("SET:", StringComparison.Ordinal)) return;
        var parts = cmd.Split(':', 4);   // SET : id : prop : value（value 内可含冒号）
        if (parts.Length < 3) return;
        _pyqtUndo.Add((parts[1], parts[2]));
        if (_pyqtUndo.Count > PyQtUndoCapacity) _pyqtUndo.RemoveAt(0);
    }

    /// <summary>撤销上一条 PyQt 改动：让探针把该属性还原成改动前的值。</summary>
    private void UndoPyQtLastChange()
    {
        if (!_session.IsRunning)
        {
            AppendLog("目标程序未运行，无法撤销");
            return;
        }
        if (_pyqtUndo.Count == 0)
        {
            AppendLog("没有可撤销的改动");
            return;
        }
        var e = _pyqtUndo[^1];
        _pyqtUndo.RemoveAt(_pyqtUndo.Count - 1);
        _session.SendCommand($"UNSET:{e.Id}:{e.Prop}");
        AppendLog($"已撤销：{e.Prop}（剩 {_pyqtUndo.Count} 步）");
    }

    /// <summary>清空 PyQt 撤销栈（换工程 / 源码回写成功后：那些改动已经不是"未保存"了）。</summary>
    private void ClearPyQtUndo()
    {
        if (_pyqtUndo.Count > 0) _pyqtUndo.Clear();
    }

    private void ShowPatchDialog(SourcePatch patch)
    {
        var bg = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        var panel = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C));
        var border = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F));
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x9A));
        var green = new SolidColorBrush(Color.FromRgb(0x6B, 0xE8, 0x9E));
        var yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20));

        var win = new Window
        {
            Title = "源码回写预览",
            Width = 760,
            Height = 520,
            Background = bg,
            Foreground = WhiteBrush,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
        };

        var root = new DockPanel { Margin = new Thickness(12) };

        // 先统计总改动数（PATCH_ALL 走 MultiFiles，单控件走 Edits）
        int totalEditsPre = 0;
        if (patch.MultiFiles is { Count: > 0 })
            foreach (var fp in patch.MultiFiles)
                totalEditsPre += fp.Edits?.Count ?? 0;
        else
            totalEditsPre = patch.Edits?.Count ?? 0;

        // 底部按钮
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 10),
        };
        var btnApply = new Button
        {
            Content = totalEditsPre > 0 ? $"保存修改（{totalEditsPre} 处）" : "没有可写入的修改",
            Style = (Style)FindResource("AccentBtn"),
            IsEnabled = totalEditsPre > 0,
        };
        var btnCancel = new Button { Content = "取消", Style = (Style)FindResource("Btn"), Margin = new Thickness(6, 0, 0, 0) };
        btnBar.Children.Add(btnApply);
        btnBar.Children.Add(btnCancel);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);

        // 内容
        var body = new StackPanel();

        void RenderEdits(List<PatchEdit> edits, string filePath)
        {
            body.Children.Add(new TextBlock
            {
                Text = filePath,
                Foreground = DimBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4),
            });
            foreach (var e in edits)
            {
                body.Children.Add(new TextBlock
                {
                    Text = $"第 {e.Line} 行 · {e.Note}",
                    Foreground = AccentLightBrush(),
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 6, 0, 2),
                });
                body.Children.Add(new TextBlock
                {
                    Text = "- " + e.Old,
                    Foreground = red,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                });
                body.Children.Add(new TextBlock
                {
                    Text = "+ " + e.New,
                    Foreground = green,
                    FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4),
                });
            }
        }

        int totalEdits = 0;
        if (patch.MultiFiles is { Count: > 0 })
        {
            foreach (var fp in patch.MultiFiles)
            {
                if (fp.Edits is { Count: > 0 })
                {
                    RenderEdits(fp.Edits, fp.File);
                    totalEdits += fp.Edits.Count;
                }
            }
        }
        else if (patch.Edits is { Count: > 0 })
        {
            RenderEdits(patch.Edits, patch.File);
            totalEdits = patch.Edits.Count;
        }

        if (totalEdits == 0)
        {
            body.Children.Add(new TextBlock { Text = "没有可自动回写的改动。", Foreground = YellowBrushRef() });
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = $"共 {totalEdits} 处改动",
                Foreground = OkBrush,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        if (patch.Skipped is { Count: > 0 })
        {
            body.Children.Add(new TextBlock
            {
                Text = "以下属性无法自动回写：",
                Foreground = YellowBrushRef(),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 2),
            });
            foreach (var s in patch.Skipped!)
                body.Children.Add(new TextBlock { Text = "· " + s, Foreground = YellowBrushRef(), TextWrapping = TextWrapping.Wrap });
        }

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        root.Children.Add(scroll);
        win.Content = root;

        btnApply.Click += async (_, _) =>
        {
            btnApply.IsEnabled = false;
            btnApply.Content = "正在保存…";
            AppendLog("正在保存预览中的修改…");
            // 先注册等待器，再发命令，避免快速返回的 APPLY_OK 在等待器建立前丢失。
            var resultTask = _session.WaitForLogAsync("APPLY_", 5000);
            _session.SendCommand("APPLY");
            AppendLog("已请求写入源码，等待结果…");
            var result = await resultTask;
            if (result == null)
            {
                AppendLog("APPLY 超时未收到结果，请查看日志确认");
                btnApply.Content = "保存（超时）";
                btnApply.IsEnabled = true;
                SetBusy(false);
            }
            else if (result.Contains("APPLY_OK"))
            {
                AppendLog("源码写入成功：" + result);
                btnApply.Content = "保存成功 ✓";
                // 已写进源码：控件当前状态就是新基线，再撤销会与源码不一致
                ClearPyQtUndo();
                SetBusy(false);
                // 写入后立即重抓，右侧属性和控件树显示源码中的最新状态。
                _session.SendCommand("TREE");

                // git 自动提交（默认关闭，工具菜单里开）：只提交**本次回写的文件**。
                // 早先的实现在 git 侧用 add -u 整仓暂存，会把用户正在写的业务代码
                // 一起塞进这个 commit；现在把 patch 里真实的文件清单传下去，
                // commit 带 pathspec，暂存区里的其它内容不会被带走。
                var mcpRoot = _current?.Path;
                if (!string.IsNullOrWhiteSpace(mcpRoot) && Services.AppSettings.Load().GitAutoCommit)
                {
                    var ver = VersionTextSafe();
                    var changedFiles = patch.MultiFiles is { Count: > 0 }
                        ? patch.MultiFiles.Select(f => f.File)
                            .Where(f => !string.IsNullOrWhiteSpace(f)).ToList()
                        : (string.IsNullOrWhiteSpace(patch.File)
                            ? new List<string>()
                            : new List<string> { patch.File });
                    _ = Task.Run(() =>
                    {
                        var (ok, detail) = Services.GitIntegration.CommitChangedFiles(mcpRoot, ver, changedFiles);
                        Dispatcher.Invoke(() => AppendLog("[git] " + detail));
                    });
                }
            }
            else
            {
                AppendLog("源码写入失败：" + result);
                btnApply.Content = "保存失败 ✗";
                SetBusy(false);
                btnApply.IsEnabled = true; // 允许重试
                return;
            }
            win.Close();
        };
        btnCancel.Click += (_, _) => win.Close();
        win.Closed += (_, _) =>
        {
            // 取消、关闭或“没有可写入修改”都必须结束忙碌状态，否则下一次保存
            // 会看起来像按钮失效。真正写入成功/失败时这里同样是幂等的。
            BtnSaveAll.IsEnabled = true;
            SetBusy(false);
        };
        win.ShowDialog();
    }

    private Brush AccentLightBrush() => (Brush)Application.Current.FindResource("AccentLightBrush");
    private Brush YellowBrushRef() => (Brush)Application.Current.FindResource("WarnBrush");

    /// <summary>定位 VSCode：PATH 中的 code 命令优先，其次常见安装目录的 Code.exe。</summary>
    private static string? ResolveVsCode()
    {
        var onPath = WhereExecutable("code.cmd") ?? WhereExecutable("code.exe");
        if (onPath != null) return onPath;

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string?[] candidates =
        {
            Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(programFiles, "Microsoft VS Code", "Code.exe"),
            Path.Combine(programFilesX86, "Microsoft VS Code", "Code.exe"),
        };
        return candidates.FirstOrDefault(c => c != null && File.Exists(c));
    }

    private static void OpenInVsCode(string srcPath)
    {
        int colon = srcPath.LastIndexOf(':');
        string file = colon > 2 ? srcPath[..colon] : srcPath;
        string line = colon > 2 ? srcPath[(colon + 1)..] : "1";

        var code = ResolveVsCode();
        if (code != null)
        {
            try
            {
                // Code.exe / code.cmd 均支持 -g file:line
                Process.Start(new ProcessStartInfo
                {
                    FileName = code,
                    Arguments = $"-g \"{file}:{line}\"",
                    UseShellExecute = true,
                });
                return;
            }
            catch { /* 启动失败则落到剪贴板兜底 */ }
        }

        Views.ThemedDialog.Info(null, "QScope", "未找到 VSCode（code 命令不可用），路径已复制到剪贴板");
        try { Clipboard.SetText(srcPath); } catch { /* ignore */ }
    }

    // ---------------- 控件预览 ----------------

    private void UpdatePreview(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return;
            // 用 FileStream 读取，避免 WPF 锁定文件导致探针无法覆盖写入
            var data = System.IO.File.ReadAllBytes(path);
            var ms = new System.IO.MemoryStream(data);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;
        }
        catch (Exception)
        {
            // 预览图读取失败（可能正在写入），忽略即可，下一次通知会重试
        }
    }

    // ---------------- 日志 ----------------

    private readonly System.Windows.Threading.DispatcherTimer _progressTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(120)
    };
    private static readonly Random _rng = new();
    private int _progressValue;

    private void SetBusy(bool busy)
    {
        if (busy)
        {
            _progressValue = 0;
            ProgressBar.Value = 0;
            TxtProgressPct.Text = "0%";
            if (!_progressTimer.IsEnabled) _progressTimer.Start();
        }
        else
        {
            _progressTimer.Stop();
            ProgressBar.Value = 100;
            TxtProgressPct.Text = "100%";
            // 短暂停留显示完成，再回到 0 待命
            System.Threading.Tasks.Task.Delay(500).ContinueWith(_ =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ProgressBar.Value = 0;
                    TxtProgressPct.Text = "0%";
                })));
        }
    }

    // ---------------- 日志（批量刷新） ----------------
    // 每来一行就往 TextBox 里 AppendText 一次，等于每行触发一次布局 + 一次
    // ScrollToEnd；探测一个日志刷屏的目标程序时（服务端类程序一秒几十上百行），
    // UI 线程会被这些重排吃掉。这里改成 150ms 合批：状态栏仍然逐条实时更新，
    // 只有日志框延后一个刷新周期。
    private readonly Queue<string> _logPending = new();
    private int _logLines;                        // 近似当前行数（不查 TxtLog.LineCount，那是 O(n)）
    private System.Windows.Threading.DispatcherTimer? _logFlushTimer;
    private const int LogMaxLines = 500;
    private const int LogKeepAfterTrim = 400;

    private void AppendLog(string msg)
    {
        _logPending.Enqueue($"[{DateTime.Now:HH:mm:ss}] {msg}");
        TxtStatusLog.Text = msg;                  // 状态栏走实时，不受合批影响
        _logFlushTimer ??= CreateLogFlushTimer();
        if (!_logFlushTimer.IsEnabled) _logFlushTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateLogFlushTimer()
    {
        var t = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        t.Tick += (_, _) => FlushLog();
        return t;
    }

    private void FlushLog()
    {
        _logFlushTimer?.Stop();
        if (_logPending.Count == 0) return;
        string batch = string.Join("\n", _logPending);
        _logPending.Clear();

        _logLines += batch.Count(c => c == '\n') + 1;
        TxtLog.AppendText((TxtLog.Text.Length > 0 ? "\n" : "") + batch);
        // 行数上限：只在这里裁剪（大约每 100 行一次），不再每行判断
        if (_logLines > LogMaxLines)
        {
            var kept = TxtLog.Text.Split('\n').TakeLast(LogKeepAfterTrim).ToArray();
            TxtLog.Text = string.Join("\n", kept);
            _logLines = kept.Length;
        }
        TxtLog.ScrollToEnd();

        // 日志窗口打开时保持同步（它不裁剪，与以前一致）
        if (_logBox != null)
        {
            _logBox.AppendText((_logBox.Text.Length > 0 ? "\n" : "") + batch);
            _logBox.ScrollToEnd();
        }
    }

    /// <summary>清空日志：缓冲与计数器必须一起清，否则行数会算错。</summary>
    private void ClearLogs()
    {
        _logPending.Clear();
        _logLines = 0;
        TxtLog.Clear();
        _logBox?.Clear();
    }

    // ---------------- 日志窗口 ----------------

    private Window? _logWindow;
    private TextBox? _logBox;

    private void BtnLogs_Click(object sender, RoutedEventArgs e)
    {
        if (_logWindow is { IsVisible: true })
        {
            _logWindow.Activate();
            return;
        }
        // 先把缓冲里的行刷进 TxtLog，否则最后 150ms 的日志在窗口里看不到
        FlushLog();
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            Text = TxtLog.Text,
            FontFamily = new FontFamily("Cascadia Mono,Consolas"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x18)),
            Foreground = WhiteBrush,
            BorderThickness = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(8),
        };
        _logWindow = new Window
        {
            Title = "QScope 运行日志",
            Width = 780,
            Height = 430,
            Owner = this,
            Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F)),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Content = _logBox,
        };
        _logWindow.Closed += (_, _) => { _logWindow = null; _logBox = null; };
        _logWindow.Show();
        _logBox.ScrollToEnd();
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) { ClearLogs(); TxtStatusLog.Text = ""; }

    protected override void OnClosed(EventArgs e)
    {
        // 收尾已经在 OnClosing 里做完了（那里是异步且带反馈的），
        // 这里只兜底保存一次全局设置。
        try { SaveSettings(); } catch { /* ignore */ }
        base.OnClosed(e);
    }

    /// <summary>收尾是否已经跑完（跑完才真正放行关闭）。</summary>
    private bool _shutdownDone;
    private bool _shutdownRunning;
    private bool _closeConfirmed;

    /// <summary>
    /// 关闭前先把耗时的收尾挪出 UI 线程。
    ///
    /// 以前是全部塞在 OnClosed 里同步做：停目标程序要等它优雅退出
    ///（实测响应再快的目标也要 ~0.45s，目标自己有退出逻辑时更久，
    /// 上限 ~2.9s），网页模式还要加上内嵌浏览器的销毁。UI 线程全程在干等，
    /// 窗口不重绘、不响应，用户看到的就是"点退出之后卡住"。
    ///
    /// 现在：保存状态（快）→ 取消本次关闭 → 后台收尾 + 状态提示 → 再真正关闭。
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_shutdownDone)
        {
            base.OnClosing(e);
            return;
        }

        // 有未保存改动时先问一句（关程序和回工程库一样，不能静默丢弃）
        if (!_closeConfirmed)
        {
            if (!ConfirmLeaveProject())
            {
                e.Cancel = true;
                return;
            }
            _closeConfirmed = true;
        }

        // 保存工程状态要在停进程之前（此时还能读到规模等信息），且很快
        try { CaptureProjectState(); } catch { /* ignore */ }

        // 只有真的有东西要收尾才走异步：目标程序在跑，或内嵌浏览器真的挂在可视树上。
        // 不能只看 _mode —— 回首页不会重置它，从网页工程回到库再关窗口会白白走一遍收尾。
        bool browserLive = _browser.CoreWebView2 != null && BrowserHost.Children.Contains(_browser);
        bool mustWait = _session.IsRunning || browserLive;
        if (!mustWait)
        {
            _shutdownDone = true;
            try { _web.Shutdown(); } catch { /* ignore */ }
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;              // 先不放行，等收尾跑完再关
        if (_shutdownRunning) return; // 收尾在途，重复点关闭不再触发
        _shutdownRunning = true;
        _ = ShutdownThenCloseAsync();
    }

    private async Task ShutdownThenCloseAsync()
    {
        try
        {
            IsEnabled = false;
            TxtState.Text = "正在退出…";
            TxtStatusLog.Text = _session.IsRunning
                ? "正在停止目标程序（等它自己退出，超时会强制结束）…"
                : "正在关闭内嵌浏览器…";
            AppendLog(TxtStatusLog.Text);
            // 让上面的提示先渲染出来，否则异步收尾可能抢在重绘之前
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);

            // 停目标程序：等待与强杀都在后台线程（以前是 UI 线程干等，就是卡顿来源）
            if (_session.IsRunning)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await _session.StopAsync();
                AppendLog($"目标程序已停止（{sw.ElapsedMilliseconds} ms）");
            }

            // 浏览器先卸载页面再销毁，否则销毁时要等页面自己收尾，更慢。
            // 注意 Dispose 必须在 UI 线程上做（WebView2 的要求），所以这里不 await Task.Run。
            try
            {
                TxtStatusLog.Text = "正在关闭内嵌浏览器…";
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
                _web.Detach();       // 内部 ClosePage：把页面导到 about:blank
                _web.Shutdown();     // 释放内嵌浏览器
            }
            catch { /* ignore */ }
        }
        catch { /* 收尾失败也必须能关掉窗口，不能把用户锁死在程序里 */ }
        finally
        {
            _shutdownDone = true;
            try { Close(); } catch { /* ignore */ }
        }
    }
}
