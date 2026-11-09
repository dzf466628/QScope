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

public partial class MainWindow : Window, IHostServices
{
    // 会话按工程类型切换：PyQt / WPF 各有自己的实现（见 SwitchProbeSession）
    private IProbeSession _session = new OfflineProbeSession();
    private string? _sessionKind;
    private readonly ObservableCollection<UiNode> _rootList = new();
    private bool _showHidden = false; // 默认不显示隐藏控件（灰色节点）
    private bool _showInternal = false;
    /// <summary>展开状态记忆（按 id + 稳定身份）：只按 id 记会让重建后的控件"展开又关上"。</summary>
    private readonly UiTreeExpansion _expansion = new();
    private readonly AppSettings _settings = AppSettings.Load();

    private string? _workdir;
    private string? _pythonExe;
    // 当前工程的探针是否需要外部 Python（PyQt 是；WPF 等进程内探针不是）
    private bool _probeNeedsPython = true;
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
    private ElementCategory? _selectedCategory;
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
    //
    // 注意：合法值只有这两个，**没有 "qt"**。曾有一批判断写成 _mode == "qt"，
    // 那几处永远为假，导致复制/粘贴样式与两个 MCP 写工具整段失效且不报错。
    // 新增判断请照抄 "pyqt"，别简写成 "qt"。
    private string _mode = "pyqt";
    private readonly IWebModeController _web;
    /// <summary>程序改动拾取开关时置位：避免 Unchecked 里误发 PICK_OFF 到目标进程。</summary>
    private bool _suppressPickToggle;
    /// <summary>安卓工作区：真机树/截图/点击都走这里，但树与属性面板用的是主窗口这一套。</summary>
    private readonly IAndroidWorkspace _android;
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

    /// <summary>浏览器视口预设（Width=0 表示自适应列宽）。</summary>
    private sealed record ViewportOption(string Name, double Width, double Height);

    /// <summary>视口预设。Name 用于按钮短文本，长名放 ToolTip；0×0 = 自适应列宽。</summary>
    private static readonly List<ViewportOption> Viewports = new()
    {
        new("自适应", 0, 0),
        new("375", 375, 667),
        new("390", 390, 844),
        new("768", 768, 1024),
        new("1024", 1024, 768),
        new("1280", 1280, 800),
        new("1920", 1920, 1080),
    };
    private static readonly string[] ViewportToolTips =
    {
        "自适应列宽（清除设备模拟）",
        "手机 375 × 667（9:16）",
        "手机 390 × 844（约19.5:9）",
        "平板 768 × 1024（4:3 竖）",
        "小桌面 1024 × 768（4:3）",
        "桌面 1280 × 800（16:10）",
        "桌面 1920 × 1080（16:9）",
    };
    private int _viewportIndex = 0;

    /// <summary>生成视口按钮组：一击直达（替代两级下拉），互斥选中，复用 TogglePick 样式。</summary>
    private void BuildViewportButtons()
    {
        for (int i = 0; i < Viewports.Count; i++)
        {
            var opt = Viewports[i];
            var btn = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = opt.Name,
                FontSize = 11,
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 4, 0),
                Style = (Style)FindResource("TogglePick"),
                Tag = i,
                ToolTip = ViewportToolTips[i] + "；大于列宽时自动等比缩放整幅预览",
            };
            // ⚠ 循环变量必须复制：for 的 i 是所有迭代**共享的同一个变量**，
            // 直接捕获会让每个按钮点击都传 7（越界 → ApplyViewport 直接 return，
            // 页面毫无反应、连高亮都不变——"按钮点了没反应"就是这么来的）。
            int idx = i;
            btn.Click += (_, _) => SelectViewport(idx);
            ViewportBtns.Children.Add(btn);
        }
        SyncViewportButtons();
    }

    private void SelectViewport(int index)
    {
        _viewportIndex = index;
        SyncViewportButtons();
        ApplyViewport();
    }

    private void SyncViewportButtons()
    {
        for (int i = 0; i < ViewportBtns.Children.Count; i++)
            if (ViewportBtns.Children[i] is System.Windows.Controls.Primitives.ToggleButton tb)
                tb.IsChecked = i == _viewportIndex;
    }

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush OkBrush = (Brush)Application.Current.FindResource("OkBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");

    public MainWindow()
    {
        InitializeComponent();
        // 标题栏带上版本号：出问题时用户报的版本才可核实（csproj 的 <Version>）
        Title = $"QScope · UI 探测器  v{AppVersion()}";
        _agentDir = AgentLocator.LocateAgentDir();
        Tree.ItemsSource = _rootList;
        ProjectCards.ItemsSource = _cards;
        HistoryList.ItemsSource = _history;

        _progressTimer.Tick += (_, _) =>
        {
            _progressValue = Math.Min(95, _progressValue + _rng.Next(1, 4));
            ProgressBar.Value = _progressValue;
            TxtProgressPct.Text = _progressValue + "%";
        };
        AttachSession(_session);

        // ---- 网页模式控制器（复用同一棵树、同一属性面板，仅浏览器列专属） ----
        _web = ArchitectureRegistry.CreateWebController(
                   this, new EngineUi(this, Tree, PropsScroll, PropsPanel))
               ?? new OfflineWebModeController();
        _android = ArchitectureRegistry.CreateAndroidWorkspace(this) ?? new OfflineAndroidWorkspace();
        // 「按网址打开」依赖 HTML 包的浏览器；包缺失（降级控制器）时干脆隐藏入口，
        // 不显示一个点了会失败的菜单项。
        MenuOpenUrl.Visibility = _web is Services.OfflineWebModeController
            ? Visibility.Collapsed
            : Visibility.Visible;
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
        foreach (var cat in Enum.GetValues<ElementCategory>()
            .Where(c => c != ElementCategory.Unknown))
            CmbCategory.Items.Add(new CategoryOption(
                ElementProfile.CategoryLabel(cat), cat));
        CmbCategory.SelectedIndex = 0;

        // ---- 浏览器视口预设（常用比例 / 各端尺寸）——按钮组一击直达（OPT-054） ----
        BuildViewportButtons();
        // 列尺寸变化（拖分隔条/拉窗口）时重算预设的等比缩放
        BrowserBorder.SizeChanged += (_, _) => ApplyViewport();

        // 欢迎窗**打开就弹**（用户要求，不再等更新检查）。
        // 它是模态的，关掉之后才轮到更新检查——两个窗天然不会叠。
        // 更新检查仍最多等 6 秒（HttpClient 超时 30 秒，断网时不兜底会挂半个分钟）。
        Loaded += async (_, _) =>
        {
            ShowFrameworkWelcomeIfNeeded();

            if (_settings.AutoCheckUpdates)
            {
                await Task.Delay(1500);
                var check = AutoCheckUpdateAsync();
                if (await Task.WhenAny(check, Task.Delay(6000)) != check)
                {
                    _suppressUpdatePopup = true;
                    AppendLog("更新检查超过 6 秒，本次结果只记日志");
                }
            }
        };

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
        // 先落一次闸门再进首页：ShowLibrary 是 async void，它的续体要等一次 await，
        // 不能把"首页该收起会话栏、禁用运行/编辑"这件事押在异步时序上（否则会闪一下）。
        SyncProjectGate();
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
        var dlg = new OpenFolderDialog { Title = "添加工程（PyQt / 网页 / Android 工程文件夹）" };
        var last = _settings.LastProject;
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) dlg.InitialDirectory = last;
        if (dlg.ShowDialog(this) != true) return;

        var kind = DetectKind(dlg.FolderName, out var entry);
        if (kind == null)
        {
            Views.ThemedDialog.Warn(this,
                "QScope · 添加工程",
                "这个文件夹既没有 PyQt 入口 main.py，也没有网页入口"
                + "（index.html / default.html / home.html / main.html），"
                + "也不是 Android 工程（Gradle 工程 + src/main/res）。\n\n"
                + "QScope 只探测已存在的工程，不会替你创建工程。");
            return;
        }
        AddAndOpenProject(dlg.FolderName, kind, entry);
    }

    /// <summary>工程分型：交给功能包自己的分型器（PyQt 优先于网页，安卓兜底）。</summary>
    private static string? DetectKind(string folder, out string? entry)
    {
        var match = ArchitectureRegistry.Detect(folder);
        entry = match?.Entry;
        return match?.Kind;
    }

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
        MaybeAutoCheckup(folder, kind);
    }

    /// <summary>
    /// 按文件夹自动分型后走工程库流程（保留旧入口的行为：
    /// 含 main.py → PyQt 注入模式；含网页入口 → 网页模式）。
    /// </summary>
    private void DetectAndOpenProject(string folder)
    {
        var kind = DetectKind(folder, out var entry);
        string? devUrl = null;
        if (kind == null)
        {
            // 宿主内置框架（Electron / Tauri / WinUI 3 / MAUI / WinForms 包缺失兜底）：
            // 架构包都不认领时再问一轮。Kind 进工程库，打开流程按 Kind 分派。
            var shell = Services.ShellFrameworks.Detect(folder);
            if (shell != null)
            {
                kind = shell.Kind;
                entry = shell.Entry;
                devUrl = shell.DevUrl;
            }
        }
        if (kind == null)
        {
            Views.ThemedDialog.Info(this, "QScope",
                "未找到 PyQt 工程入口 main.py，也没有网页入口（index.html / default.html / home.html / main.html），\n" +
                "也不是 Android 工程（Gradle 工程 + src/main/res）。\n" +
                "请确认选择了正确的工程文件夹。");
            return;
        }
        // dev 模式（Electron loadURL / Tauri devUrl）：入口不是文件而是地址。
        // 必须写进工程记录——以前只打了一行日志，OpenProjectRecord 拿到空 Entry，
        // 打开时当然找不到入口（页面空白但状态显示「已打开」）。
        // 已有构建入口时优先用文件：本地能打开的东西，比依赖 dev server 还在跑更可靠。
        if (!string.IsNullOrEmpty(devUrl))
        {
            bool hasBuiltEntry = !string.IsNullOrEmpty(entry) && File.Exists(Path.Combine(folder, entry));
            if (!hasBuiltEntry)
            {
                entry = devUrl;
                AppendLog($"检测到 dev server 地址 {devUrl}，打开工程后按映射会话接管");
            }
            else
            {
                AppendLog($"检测到 dev server 地址 {devUrl}；已有构建入口 {entry}，优先用本地文件");
            }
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
            SyncProjectGate();   // 回首页：折叠会话栏，禁用依赖工程的菜单项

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
        BrowserHost.Children.Remove(_web.View);
        _web.View.Visibility = Visibility.Collapsed;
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
                record.Stats.Nodes = _web.CountNodes();
            }
        }
        record.PythonExe = _pythonExe;
        record.LastOpened = DateTime.Now;
        ProjectStore.Save(record);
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
        // 功能包缺失时明确告知，而不是打开一个空工作区让用户以为工程坏了。
        // 检查放在离开当前工程之前：失败时用户还停在原来的工程里。
        if (rec.Kind is "pyqt" or "web" or "android" or "wpf")
        {
            // 判断“包是否装了”，不是“当前会话是不是 Offline”：
            // 会话改成打开工程时才按 kind 创建，首页停在 Offline 是正常状态，
            // 用它判断会把已安装的 WPF/PyQt 包误报成“未加载”。
            bool offline = rec.Kind switch
            {
                "web" => _web is Services.OfflineWebModeController,
                "android" => _android is Services.OfflineAndroidWorkspace,
                _ => Services.ArchitectureRegistry.MissingReason(rec.Kind).Length > 0,
            };
            if (offline)
            {
                string label = rec.Kind switch
                {
                    "web" => "Web",
                    "android" => "Android",
                    "wpf" => "WPF",
                    _ => "PyQt",
                };
                Views.ThemedDialog.Error(this, $"QScope · {label}工程",
                    label + "功能包未加载，无法打开该工程。\n\n"
                    + Services.ArchitectureRegistry.MissingReason(rec.Kind)
                    + "\n\n可在「工具 → 支持的架构…」查看所有包的状态。");
                return;
            }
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

        // Android 工程没有"工作区模式"这回事：它不需要启动注入、没有控件树面板，
        // 全部操作都在「连接 Android 设备」窗口里。所以这里不切 _mode，只把目录
        // 记下来（连接窗口会回填到「工程目录」）再把窗口打开。
        //
        // 顺序有讲究：这条分支必须排在上面的收尾之后。以前它写在最前面直接 return，
        // 于是"网页工程 → 打开工程…选 Android 工程"会跳过确认与收尾 —— 网页未保存
        // 改动被 SetMode 里的 Detach 静默丢弃，PyQt 目标进程则继续在后台跑（之后
        // 启动新工程会报"目标程序已在运行"）。工程切换的收尾只该有一条路，
        // 任何工程分型都不许绕开它。
        if (rec.Kind == "android")
        {
            rec.LastOpened = DateTime.Now;
            rec.OpenCount++;
            ProjectStore.Save(rec);
            _settings.AndroidProject = rec.Path;
            _settings.Save();
            RefreshLibrary();          // 卡片上的"刚刚"要立刻更新
            OpenAndroidWorkspace(rec);
            return;
        }

        var generation = InvalidateProjectOperations();
        _current = rec;
        _current.LastOpened = DateTime.Now;
        _current.OpenCount++;
        _inLibrary = false;
        _thumbPending = true;
        _changedCount = 0;
        ClearPyQtUndo();   // 换工程 = 新进程 + 新控件 id：旧撤销栈全部作废
        SyncProjectGate(); // 进工程：显示会话栏，放开运行/编辑菜单

        // ---- 还原该工程自己的界面状态 ----
        _showInternal = rec.Ui.ShowInternal;
        ChkInternal.IsChecked = _showInternal;
        // 「隐藏」也是每工程自己的状态：和 ShowInternal 对称，别只恢复一个
        _showHidden = rec.Ui.ShowHidden;
        ChkHidden.IsChecked = _showHidden;
        TxtSearch.Text = rec.Ui.FilterKeyword ?? "";
        _expansion.Load(rec.Ui.TreeExpanded, rec.Ui.TreeExpandedKeys);
        _probeNeedsPython = rec.Kind == "pyqt" || ArchitectureRegistry.RequiresPythonRuntime(rec.Kind);
        _pythonExe = _probeNeedsPython
            ? (File.Exists(rec.PythonExe) ? rec.PythonExe
               : PythonLocator.FindVenvPython(rec.Path) ?? PythonLocator.FindGlobalPython())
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
        // Electron / Tauri：渲染层就是网页，走 web 流程——Entry 是解析出的入口 html，
        // DevUrl 记录在 ProjectRecord.Entry（dev server 时覆盖为地址）。
        if (rec.Kind is "web" or "electron" or "tauri")
        {
            SetMode("web", force: true);
            AppendLog($"打开网页工程：{rec.Path}");
            _ = OpenWebProjectAsync(rec, generation);
        }
        else
        {
            // 先按工程类型换会话：WPF 工程如果沿用 PyQt 会话，会拿空 python 去启动而报错
            SwitchProbeSession(rec.Kind);
            SetMode("pyqt", force: true);
            _workdir = rec.Path;
            TxtWorkdir.Text = _workdir;
            _entry = string.IsNullOrEmpty(rec.Entry)
                ? (rec.Kind == "pyqt" ? "main.py" : "")
                : rec.Entry;
            if (rec.Kind == "pyqt" && !File.Exists(Path.Combine(_workdir, _entry))) _entry = "main.py";
            PythonBar.Visibility = _probeNeedsPython ? Visibility.Visible : Visibility.Collapsed;
            TxtPython.Text = _pythonExe ?? "未找到 python.exe，请点「更改」";
            string kindName = ArchitectureRegistry.DisplayNameFor(rec.Kind) ?? rec.Kind;
            AppendLog($"打开 {kindName} 工程：{rec.Path}");
            if (_probeNeedsPython)
                AppendLog(_pythonExe != null
                    ? $"{kindName} 工程 · Python：{_pythonExe}"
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
            // Electron / Tauri 的 Entry 是解析出的入口 html（或 dev server 地址），
            // 透传给控制器——工程根里没有常规 index.html 时用它接管。
            await _web.OpenProjectAsync(project.Path,
                project.Kind is "electron" or "tauri" ? project.Entry : null);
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

    private void BtnDesignGallery_Click(object sender, RoutedEventArgs e) => ShowDesignGallery();

    private void MenuDesignGallery_Click(object sender, RoutedEventArgs e) => ShowDesignGallery();

    /// <summary>手动检查更新：结果无论如何都给用户看得见的反馈。</summary>
    private async void MenuCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        AppendLog("正在检查更新…");
        try
        {
            var found = await Services.Updater.CheckLatestAsync();
            if (found == null)
            {
                Views.ThemedDialog.Info(this, "软件更新",
                    $"已是最新版本（v{Services.Updater.CurrentVersion.ToString(3)}）。");
                return;
            }
            Views.UpdateDialog.Show(this, found.Value.VersionText, found.Value.Url, PendingChangesGuard);
        }
        catch (Exception ex)
        {
            Views.ThemedDialog.Warn(this, "软件更新",
                "检查更新失败：" + ex.Message + "\n\n请确认网络能访问更新源。");
        }
    }

    /// <summary>
    /// 更新安装前的守门：网页模式还有未保存改动时返回提示文本（阻止安装）。
    /// 装新版本会重启进程，没保存的改动等于丢了——不能靠用户自己记得。
    /// </summary>
    private string? PendingChangesGuard()
        => _web.PendingChangeCount > 0
            ? $"网页模式还有 {_web.PendingChangeCount} 处未保存的改动。"
              + "请先「保存修改」或撤销后再更新（更新会重启程序，未保存的改动会丢失）。"
            : null;

    /// <summary>启动 3 秒后的静默检查：失败只写日志（刚开机网络未必就绪），发现新版才弹窗。</summary>
    /// <summary>更新检查超时后置位：此后再查到新版本也只记日志，不再叠一个模态窗到欢迎窗上。</summary>
    private bool _suppressUpdatePopup;

    private async Task AutoCheckUpdateAsync()
    {
        try
        {
            var found = await Services.Updater.CheckLatestAsync();
            if (found != null)
            {
                AppendLog($"发现新版本 v{found.Value.VersionText}，可在「帮助 → 检查更新」里安装");
                if (_suppressUpdatePopup) return;
                Views.UpdateDialog.Show(this, found.Value.VersionText, found.Value.Url, PendingChangesGuard);
            }
        }
        catch (Exception ex)
        {
            AppendLog("自动检查更新失败（不影响使用）：" + ex.Message);
        }
    }

    /// <summary>
    /// 启动后弹一次「现在支持哪些框架、还能下载哪些」。
    /// 用户勾过「下次不再弹出」就跳过；打开失败只记日志，绝不因为一个欢迎页挡在启动路径上。
    /// </summary>
    private void ShowFrameworkWelcomeIfNeeded()
    {
        if (_settings.FrameworkWelcomeDismissed) return;
        try
        {
            Services.Telemetry.Track("弹出框架欢迎窗");
            Views.FrameworkWelcomeDialog.Show(this, _settings);
        }
        catch (Exception ex)
        {
            AppendLog("框架欢迎窗没弹出来（不影响使用）：" + ex.Message);
        }
    }

    private void MenuArchitectures_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("打开支持的架构窗口");
        Views.ArchitecturesDialog.Show(this);
    }

    private void MenuMcp_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("打开MCP接入窗口");
        // 把真实安装位置传进去：窗口里生成的启动命令与客户端配置必须是能直接用的
        // （旧版写死 `QScope.exe --mcp`，用户照抄必然连不上）。没有打开工程时
        // _pythonExe 为空，退回到自动探测到的全局解释器。
        Views.McpDialog.Show(this, AgentLocator.LocateMcpDir(), _pythonExe ?? PythonLocator.FindGlobalPython());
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
        if (_mode == "pyqt")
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
        else if (_mode == "wpf")
        {
            var n = _selected;
            if (n == null) return null;
            if (!string.IsNullOrWhiteSpace(n.Fg)) items.Add(Kv("fg", n.Fg));
            if (!string.IsNullOrWhiteSpace(n.Bg)) items.Add(Kv("bg", n.Bg));
            var f = n.Font;
            if (f != null)
            {
                if (f.Size > 0) items.Add(Kv("fontSize", f.Size.ToString()));
                if (!string.IsNullOrWhiteSpace(f.Family)) items.Add(Kv("fontFamily", f.Family));
                items.Add(Kv("bold", f.Bold ? "1" : "0"));
                items.Add(Kv("italic", f.Italic ? "1" : "0"));
            }
            if (!string.IsNullOrWhiteSpace(n.Radius)) items.Add(Kv("radius", n.Radius));
            if (!string.IsNullOrWhiteSpace(n.Padding)) items.Add(Kv("padding", n.Padding));
            if (!string.IsNullOrWhiteSpace(n.BorderBrush)) items.Add(Kv("borderBrush", n.BorderBrush));
            if (!string.IsNullOrWhiteSpace(n.BorderThickness)) items.Add(Kv("borderThickness", n.BorderThickness));
            if (!string.IsNullOrWhiteSpace(n.HoverFg)) items.Add(Kv("hoverFg", n.HoverFg));
            if (!string.IsNullOrWhiteSpace(n.HoverBg)) items.Add(Kv("hoverBg", n.HoverBg));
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
        string source = _mode == "web"
            ? $"{_web.SelectedNode?.Tag}#{_web.SelectedNode?.IdAttr}"
            : (string.IsNullOrWhiteSpace(_selected?.Name) ? _selected?.Role ?? "控件" : _selected!.Name);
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
        if (_mode == "pyqt")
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
        else if (_mode == "wpf")
        {
            var n = _selected;
            if (n == null)
            {
                AppendLog("先选中要套样式的控件");
                return;
            }
            // WPF 逐条 SET（探针没有 SETMANY 通道）；条目少，开销可接受
            foreach (var kv in items)
                _session.SendCommand($"SET:{n.Id[1..]}:{kv.Key}:{kv.Value}");
            AppendLog($"粘贴 {items.Count} 项样式 → {n.Name}（来自 {_styleClip.Source}）");
        }
        else
        {
            AppendLog($"当前模式（{_mode}）不支持粘贴样式");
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
        // 兜底：入口理论上已被禁用，防手滑（快捷键等）再拦一道
        if (_web is Services.OfflineWebModeController)
        {
            Views.ThemedDialog.Warn(this, "按网址打开",
                "HTML 功能包未安装，网页预览不可用。\n\n"
                + "可在「工具 → 支持的架构…」安装 HTML 功能包后重试。");
            return;
        }
        Services.Telemetry.Track("按网址打开");
        var opened = Views.UrlOpenDialog.Show(this);
        if (opened == null) return;
        var url = opened.Value.Url;
        var localDir = opened.Value.LocalDir;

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
        SyncProjectGate();              // 网址会话同样是"工程态"（有树、能拾取、能改）

        LibraryRoot.Visibility = Visibility.Collapsed;
        TxtProjectName.Text = _current.DisplayName;
        SetMode("web", force: true);
        if (localDir != null)
        {
            AppendLog($"打开网址（映射会话）：{url} → {localDir}");
            AppendLog("改动会回写到上面的目录：页面上改，保存时按 URL 路径对应本地文件");
        }
        else
        {
            AppendLog($"打开网址（只读会话）：{url}");
            AppendLog("这个会话不回写源码：页面能实时改，改动只在浏览器里");
        }
        _ = OpenWebUrlAsync(url, localDir, generation);
    }

    /// <summary>
    /// 按网址打开网页视图。与 OpenWebProjectAsync 一样要防"旧打开晚于新打开返回"：
    /// WebView2 的导航无法取消，只能用操作序号 + 工程代数判定结果是否还属于当前会话。
    /// </summary>
    private async Task OpenWebUrlAsync(string url, string? localDir, long generation)
    {
        long operation = ++_webOpenOperation;
        try
        {
            if (!IsCurrentProject(generation, _current)) return;
            if (!await _web.OpenUrlAsync(url, localDir)) return;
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
    /// <summary>把会话事件接到 UI；切换架构包时对新会话重新调用。</summary>
    private void AttachSession(IProbeSession session)
    {
        session.OnLog += msg => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) AppendLog(msg);
        });
        session.OnTree += snap => Dispatcher.BeginInvoke(() =>
        {
            if (CanApplySessionCallbacks()) RenderTree(snap);
        });
        session.OnClick += node => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) SelectFromProbe(node);
        });
        // 补丁生成后始终显示预览窗口；实际写入由预览窗口中的“保存修改”执行。
        session.OnPatch += patch => Dispatcher.BeginInvoke(new Action(() =>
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
        session.OnStateChanged += running => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) SetRunning(running);
        });
        session.OnPreview += path => Dispatcher.Invoke(() =>
        {
            if (CanApplySessionCallbacks()) UpdatePreview(path);
        });
        // 所有 SET 都经过会话层发出：在这里统一记撤销栈，各编辑器不必逐个改造
        session.CommandSent += cmd => Dispatcher.Invoke(() => RecordPyQtUndo(cmd));
        // 未保存改动的控件数（探针每次收树上报）：回首页前用它判断要不要拦一下
        session.OnChangedCount += n => Dispatcher.Invoke(() =>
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

    }

    /// <summary>按工程类型切换探针会话：同类型复用，换类型时停旧建新并重订事件。</summary>
    private void SwitchProbeSession(string? kind)
    {
        if (string.Equals(_sessionKind, kind, StringComparison.OrdinalIgnoreCase)
            && _session is not OfflineProbeSession)
            return;

        var next = ArchitectureRegistry.CreateProbeSession(kind) ?? new OfflineProbeSession();
        if (ReferenceEquals(next, _session))
        {
            _sessionKind = kind;
            return;
        }
        try { _session.Stop(); } catch { }
        try { (_session as IDisposable)?.Dispose(); } catch { }
        _session = next;
        _sessionKind = kind;
        AttachSession(next);
    }

    private void SetMode(string mode) => SetMode(mode, force: false);

    private void SetMode(string mode, bool force)
    {
        // force：从首页进工程时要强制重跑一次。回首页会把浏览器摘出可视树、
        // 清空树与选中，此时 _mode 可能仍是上次的值，不能因为"模式没变"就跳过。
        if (_mode == mode && !force) return;
        bool wasAndroid = _mode == "android";
        _mode = mode;
        bool web = mode == "web";
        bool android = mode == "android";

        // 离开安卓模式：先停掉真机触摸监听，再把「拾取」开关归位。
        // 归位会触发 Unchecked，此刻 _mode 已经变了，会走到 PyQt 分支去发 PICK_OFF，
        // 所以用一个抑制标志跳过那次副作用。
        if (wasAndroid && !android)
        {
            StopAndroidTouchPick();
            if (BtnPick.IsChecked == true)
            {
                _suppressPickToggle = true;
                try { BtnPick.IsChecked = false; } finally { _suppressPickToggle = false; }
            }
            PanelWeb_SetPickVisual(false);
        }

        // ---- 浏览器列：动态挂载/移除（先于树切换，避免布局竞态） ----
        if (web)
        {
            // 从“树列自适应”切回“树列固定 + 属性/浏览器按比例”：先按当前实际宽固定树列
            TreeColDef.Width = new GridLength(Math.Clamp(TreeColDef.ActualWidth, 220, 700));
            TreeColDef.MaxWidth = 700;
            PropsColDef.MinWidth = 400;
            PropsColDef.MaxWidth = double.PositiveInfinity;
            AndroidScreenBorder.Visibility = Visibility.Collapsed;   // 安卓画面与网页互斥，同一列
            if (!BrowserHost.Children.Contains(_web.View))
                BrowserHost.Children.Add(_web.View);
            _web.View.Visibility = Visibility.Visible;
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
            BrowserHost.Children.Remove(_web.View);   // 彻底移出可视树，根除黑色残影
            _web.View.Visibility = Visibility.Collapsed;
            BrowserColDef.Width = new GridLength(0);
            BrowserColDef.MinWidth = 0;
            SplitterColDef.Width = new GridLength(0);
            BrowserSplitter.Visibility = Visibility.Collapsed;
            BrowserBorder.Visibility = Visibility.Collapsed;
            if (android)
            {
                TreeColDef.Width = new GridLength(Math.Clamp(TreeColDef.ActualWidth, 220, 700));
                TreeColDef.MaxWidth = 700;
                PropsColDef.MinWidth = 400;
                PropsColDef.MaxWidth = double.PositiveInfinity;
                // 安卓复用网页模式那一列来放真机画面：1080×2400 的截图塞进属性面板顶部
                // 180px 的预览框里根本看不清，整列铺开才是能用的尺寸。
                AndroidScreenBorder.Visibility = Visibility.Visible;
                BrowserColDef.MinWidth = 320;
                SplitterColDef.Width = new GridLength(6);
                BrowserSplitter.Visibility = Visibility.Visible;
                ApplyBrowserRatio();
            }
            else
            {
                AndroidScreenBorder.Visibility = Visibility.Collapsed;
                // 没有浏览器/模拟器时：属性面板固定 360，把多余宽度给控件树。
                // 之前属性列是 Star，窗口一窄它仍占 400，树被挤成 320，看着“属性比树还宽”。
                TreeColDef.MinWidth = 220;
                TreeColDef.MaxWidth = double.PositiveInfinity;
                TreeColDef.Width = new GridLength(1, GridUnitType.Star);
                PropsColDef.MinWidth = 320;
                PropsColDef.MaxWidth = 420;   // 允许用户拖宽一点，但不能无限吃窗口
                PropsColDef.Width = new GridLength(360);
            }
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
        // 「内部」只对 PyQt 有意义（Qt 内部窗口）；DOM 和真机都没有这个概念，
        // 网页/安卓模式下隐藏该勾选框，别再留一个点了没反应的死控件。
        ChkInternal.Visibility = (web || android) ? Visibility.Collapsed : Visibility.Visible;
        // 「隐藏」两边都有意义：网页模式过滤 display:none / 0×0 元素（见
        // HiddenFilter_Changed → WebModeController.ApplyFilter）。
        IconDiscard.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        SyncModeButtons();
        string probeName = ArchitectureRegistry.DisplayNameFor(_current?.Kind ?? "pyqt") ?? "PyQt";
        TxtModeLabel.Text = web ? "网页工程模式（右侧为内嵌浏览器）"
            : android ? "安卓模式（真机 uiautomator）"
            : (probeName + " 模式");
        TxtStats.Text = "";
        TxtTreeHint.Text = web
            ? "网页工程已在右侧内嵌浏览器打开。点树定位、开拾取点选元素，改动实时生效。"
            : android
            ? "点树定位控件；点截图任意位置可反查控件。属性与「改属性（写回 XML）」在右侧面板。"
            : "选择工程文件夹后点「启动注入」。探针通过 PYTHONPATH 自动挂载，不改目标工程任何文件。";

        if (web)
        {
            DotState.Fill = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
            TxtState.Text = "未打开工程";
            PreviewBorder.Visibility = Visibility.Visible;   // 网页模式启用元素预览区（选中元素后显示截图）
            PreviewImage.Source = null;
            PreviewLabel.Text = "选中元素后此处显示其预览";
        }
        else if (android)
        {
            // 树的 ItemsSource 是共享的 _rootList：从 PyQt 工程切过来时里面还是 Qt 控件，
            // 直接显示会让人以为"安卓树长这样"。只在内容不是安卓节点时才清，
            // 避免重进同一个工程把刚抓好的树抹掉。
            if (_rootList.Count > 0 && !_rootList[0].IsAndroidNode)
            {
                _rootList.Clear();
                _selected = null;
            }
            // 安卓：预览区放的是**真机整屏截图**（不是单个控件），点它可以直接反查控件
            UpdateAndroidState();
            PropsPanel.Children.Clear();
            _editorKeys.Clear();   // 面板清空后旧的输入框引用不再有效
            PropsPanel.Children.Add(new TextBlock
            {
                Text = _android.IsConnected ? "在树里选一个节点" : "还没有连接设备",
                Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
            });
            // 真机画面在右侧整列显示（AndroidScreenBorder），顶部那个 180px 的小预览不再使用
            PreviewBorder.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            AndroidScreenHint.Text = _android.IsConnected
                ? "点「刷新」抓取真机界面；点画面任意位置反查控件"
                : "尚未连接设备";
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
        // 网页与安卓共用同一列（浏览器 / 真机画面），两种模式都要能拖
        if (_mode != "web" && _mode != "android") return;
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
        // 星号列 Width.Value 恒为 1，必须用 MinWidth 估算；固定列才用实际像素
        double tree = TreeColDef.Width.IsStar ? TreeColDef.MinWidth : TreeColDef.Width.Value;
        double props = PropsColDef.Width.IsStar ? PropsColDef.MinWidth : PropsColDef.Width.Value;
        double needed = IconBar.Width
                        + tree
                        + props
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
        else if (_mode == "android")
        {
            // 安卓没有"启动注入"这回事：设备连着就能抓，没设备就只能先连
            bool ready = _android.IsConnected;
            BtnStart.IsEnabled = false;
            BtnStop.IsEnabled = false;
            BtnRefresh.IsEnabled = ready;
            // 拾取走真机触摸监听：手机上点哪儿，树跳到哪个控件
            BtnPick.IsEnabled = ready;
            BtnSaveAll.IsEnabled = false;  // 回写在「改属性（写回 XML）」窗口里，顶栏保存不适用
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
    /// 首页 / 工程态的界面闸门。菜单栏现在首页也可见，但「运行 / 编辑」这类动作
    /// 必须以"有没有打开的工程"为前提。
    ///
    /// 为什么不用 XAML 绑定：菜单子项活在 Popup 的独立可视树里，
    /// RelativeSource AncestorType=Window 取不到宿主窗口，绑了也是静默失效。
    /// 所以和 SyncModeButtons 一样，做成单一入口，在状态变化时统一刷。
    ///
    /// 顺带负责会话栏的显隐：首页只留菜单，工程内才显示 Logo / 启动 / 保存那一排。
    /// 判断只认 _inLibrary + _current，避免出现"界面停在首页、按钮却能把目标程序拉起来"。
    /// </summary>
    private void SyncProjectGate()
    {
        bool inProject = !_inLibrary && _current != null;
        SessionBar.Visibility = inProject ? Visibility.Visible : Visibility.Collapsed;
        MenuRun.IsEnabled = inProject;
        MenuEdit.IsEnabled = inProject;
        MenuItemInternal.IsEnabled = inProject;
        MenuItemHidden.IsEnabled = inProject;
        MenuHomeItem.IsEnabled = inProject;
    }

    // ==================== IHostServices（功能包契约） ====================
    // 功能包不引用宿主类型，弹窗/日志/快照都从这里走。显式实现是为了不把
    // 这些方法混进主窗口自己的公开 API（避免和现有同名成员冲突）。

    Window IHostServices.Owner => this;
    Panel IHostServices.PropsPanel => PropsPanel;
    ObservableCollection<UiNode> IHostServices.TreeRoots => _rootList;

    void IHostServices.Log(string message) => AppendLog(message);

    void IHostServices.SetStatus(string text, bool ok)
    {
        TxtState.Text = text;
        DotState.Fill = ok ? OkBrush : (Brush)FindResource("TextDimBrush");
    }

    string? IHostServices.AndroidProjectPath
    {
        get => _settings.AndroidProject;
        set => _settings.AndroidProject = value;
    }

    string? IHostServices.AndroidLastHost
    {
        get => _settings.AndroidLastHost;
        set => _settings.AndroidLastHost = value;
    }

    void IHostServices.SaveSettings() => _settings.Save();

    bool IHostServices.Confirm(string title, string message, string okText, bool danger)
        => Views.ThemedDialog.Confirm(this, title, message, okText: okText, danger: danger);

    void IHostServices.Info(string title, string message)
        => Views.ThemedDialog.Info(this, title, message);

    void IHostServices.Warn(string title, string message)
        => Views.ThemedDialog.Warn(this, title, message);

    void IHostServices.Error(string title, string message, string? detail)
        => Views.ThemedDialog.Error(this, title, message, detail);

    AskResult IHostServices.Ask(string title, string message, string? detail, params AskOption[] options)
    {
        var buttons = options
            .Select(o => (o.Text, o.Result switch
            {
                AskResult.Yes => Views.DialogChoice.Yes,
                AskResult.No => Views.DialogChoice.No,
                _ => Views.DialogChoice.Cancel,
            }, o.IsDefault))
            .ToArray();
        var choice = Views.ThemedDialog.Ask(this, title, message,
            Views.DialogKind.Warn, detail, buttons);
        return choice switch
        {
            Views.DialogChoice.Yes or Views.DialogChoice.Ok => AskResult.Yes,
            Views.DialogChoice.No => AskResult.No,
            _ => AskResult.Cancel,
        };
    }

    void IHostServices.ExportMcpSnapshot(object tree, string page, string title)
        => ExportMcpWebSnapshot(tree, page, title);

    System.Windows.Media.Color? IHostServices.PickColor(System.Windows.Media.Color initial)
    {
        var dlg = new Views.ColorPickerDialog(initial) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.Selected : null;
    }

    (bool Ok, string Message) IHostServices.ApplyWithHistory(
        string projectPath, string source,
        IReadOnlyList<(string File, List<ChangeEdit> Edits)> files,
        Func<(bool Ok, string Message)> write,
        IReadOnlyList<string>? skipped)
        => ChangeHistory.ApplyWithHistory(projectPath, source, files, write, skipped);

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



    /// <summary>
    /// 应用当前选中的视口预设：自适应 = 铺满浏览器列；
    /// 固定尺寸 = 按预设宽高显示（居中顶置），列宽/高度不够时按比例缩小（ZoomFactor）整幅预览。
    /// </summary>
    private void ApplyViewport()
    {
        if (_mode != "web") return;
        if (_viewportIndex < 0 || _viewportIndex >= Viewports.Count) return;
        var opt = Viewports[_viewportIndex];
        if (!_web.IsBrowserReady) return;   // 浏览器未就绪：PageReady / 布局变化时会再次触发

        // 缩放组合必须与 ViewportSmoke 验证过的一致：ZoomFactor = scale 且
        // width = 预设 × scale。两个文件的注释曾经互相矛盾，这里统一成实测结论：
        // · width=预设 + ZoomFactor=scale   → 布局 = 预设/scale（1280 按 3919px 排版，坏）
        // · width=预设×scale + ZoomFactor=1 → 布局 = 预设×scale（375 在窄预览区变 350，坏）
        // · width=预设×scale + ZoomFactor=scale → 布局 = 预设 ✓（ViewportSmoke 实测）
        double scale = WebViewport.ComputeZoom(BrowserHost.ActualWidth, opt.Width);
        _web.SetZoom(scale);

        if (WebViewport.ZoomClampedLow(BrowserHost.ActualWidth, opt.Width))
            AppendLog($"预览区太窄（{BrowserHost.ActualWidth:F0}px），" +
                      $"「{opt.Name}」已被压到最小缩放，右侧会看不全。把浏览器列拖宽一些即可。");

        // CDP 设备模拟：改真正的布局视口（media query / vw / 响应式断点真实响应），
        // 并用 scale 把整幅模拟视口缩放到预览区宽度。
        // 0 宽 = 清除覆盖恢复自适应
        string json = WebViewport.BuildDeviceMetricsJson(opt.Width, opt.Height, scale);
        _ = _web.ApplyDeviceMetricsAsync(json)
            .ContinueWith(t =>
            {
                if (t.IsFaulted)
                    Dispatcher.Invoke(() => AppendLog("视口模拟设置失败：" +
                        t.Exception?.GetBaseException().Message));
            });
    }

    // ---------------- 启动 / 停止 / 重抓 / 拾取 ----------------

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        Services.Telemetry.Track("启动注入");
        await StartProbeCoreAsync();
    }

    /// <summary>启动注入的核心流程（体检自动启动与按钮共用同一条路）。</summary>
    private async Task StartProbeCoreAsync()
    {

        // 启动流程现在跨 await（后台线程跑语法检查 / 清理 / 注入），
        // 必须挡住在途期间的重复点击，否则会并发走两次 Start。
        if (_starting) return;
        // 界面停在工程库时不允许拉起目标程序：_current 在离开工程后仍保留引用，
        // 只判 _current 会让"首页 → 启动注入"把程序启动在用户看不见的地方。
        if (_inLibrary) return;
        if (_mode != "pyqt" || _current == null) return;
        if (_session is OfflineProbeSession)
        {
            string missingKind = _current.Kind;
            string missingName = Services.ArchitectureRegistry.DisplayNameFor(missingKind) ?? missingKind;
            Views.ThemedDialog.Error(this, "QScope · 启动注入",
                $"{missingName} 功能包未加载，无法启动注入。\n\n"
                + Services.ArchitectureRegistry.MissingReason(missingKind));
            return;
        }
        if (string.IsNullOrEmpty(_workdir) || !Directory.Exists(_workdir))
        {
            Views.ThemedDialog.Info(this, "QScope", "请先选择工程文件夹");
            return;
        }
        if (_probeNeedsPython && (string.IsNullOrEmpty(_pythonExe) || !File.Exists(_pythonExe)))
        {
            Views.ThemedDialog.Warn(this, "QScope", "未找到可用的 python.exe，请点「更改」选择");
            return;
        }
        if (string.IsNullOrEmpty(_agentDir))
        {
            Views.ThemedDialog.Error(this, "QScope · 启动注入",
                "agent 探针目录缺失，无法注入。\n\n"
                + "探针随功能包发布（PyQt: plugins\\qscope.arch.pyqt\\agent\\sitecustomize.py）；"
                + "请确认对应功能包已安装，且用 start.bat publish 生成的目录会自动带上它。");
            return;
        }
        // 跨 await 的启动流必须只使用此刻的工程快照，不能在恢复后重新读取全局字段。
        var startProject = _current;
        long startGeneration = _projectGeneration;
        string workdir = _workdir!;
        string pythonExe = _pythonExe ?? "";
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
            // 依赖自检：解释器里 import 不到 PyQt6 时，目标程序会在 import 阶段一闪而过，
            // 只留一行 stderr——用户很难自己连到「环境装错位置」。先问一次再启动。
            // 不硬拦：给「仍要启动」的出口（有些工程用 .pth / 自建加载器装 Qt，探不出来）。
            var (pyOk, pyDetail) = _probeNeedsPython
                ? await PythonLocator.ProbePyQtAsync(pythonExe)
                : (true, "");
            if (!CanContinueStart(startGeneration, startProject)) return;
            if (!pyOk)
            {
                AppendLog("依赖自检未通过：" + pyDetail);
                bool goOn = Views.ThemedDialog.Confirm(this, "QScope · 依赖自检",
                    "这个 Python 里 import 不到 PyQt6，目标程序会在启动瞬间退出。\n\n"
                    + "PyQt6 要装在**被测工程自己的环境**里（不是装在 QScope 上）。\n"
                    + "可以点顶部「更改」选工程 venv 里的 python.exe，或在命令行执行：\n"
                    + $"    \"{pythonExe}\" -m pip install PyQt6",
                    detail: pyDetail,
                    okText: "仍要启动");
                if (!goOn)
                {
                    SetBusy(false);
                    return;
                }
            }
            else if (_probeNeedsPython)
            {
                AppendLog($"依赖自检通过：{pyDetail}");
            }

            var (syntaxOk, syntaxErr) = _probeNeedsPython
                ? await Task.Run(() => SyntaxCheck(pythonExe, workdir, entryPath))
                : (true, "");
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
                () => _session.Start(new ProbeLaunchContext
                {
                    AgentDir = agentDir,
                    RuntimePath = _pythonExe,
                    WorkDir = workdir,
                    Entry = entryPath,
                    DataDir = dataDir,
                    LastPid = startProject.LastProbePid,
                    LastStartTime = startProject.LastProbeStart,
                }));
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
        if (_mode == "android")
        {
            ReloadAndroidTree(_selected?.Id);   // 重抓真机树 + 重截图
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
        if (_mode == "android")
        {
            // 安卓的"保存"就是写布局 XML，入口在属性面板的「改属性（写回 XML）」里：
            // 必须先知道改哪个控件、哪条属性，批量补丁在这里没有意义。
            AppendLog("安卓模式请在右侧属性面板点「改属性（写回布局 XML）…」保存。");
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
        // 安卓：监听真机触摸，手机上点哪儿树就跳到哪个控件。
        // 之前这里只能点预览图反查——用户要的是"我点手机"，不是"我点截图"。
        if (_mode == "android")
        {
            PanelWeb_SetPickVisual(true);
            StartAndroidTouchPick();
            return;
        }
        _session.SendCommand("PICK_ON");
        PanelWeb_SetPickVisual(true);
        AppendLog("拾取模式：在目标程序窗口上点击任意控件（点击会被拦截，不触发业务）");
    }

    private void BtnPick_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_suppressPickToggle) return;   // 切模式时程序改的，不是用户操作
        if (_mode == "web")
        {
            PanelWeb_SetPickVisual(false);
            _web.SetPick(false);
            return;
        }
        if (_mode == "android")
        {
            PanelWeb_SetPickVisual(false);
            StopAndroidTouchPick();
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
            // 新增字段必须一起参与变化判定，否则 CopyNodeData 不会执行（表现为“改完弹回”）
            || a.Radius != b.Radius || a.ScreenX != b.ScreenX || a.ScreenY != b.ScreenY
            || a.Padding != b.Padding || a.BorderBrush != b.BorderBrush
            || a.BorderThickness != b.BorderThickness
            || a.HasShadow != b.HasShadow || a.ShadowColor != b.ShadowColor
            || a.ShadowBlur != b.ShadowBlur || a.ShadowDepth != b.ShadowDepth
            || a.StyleEditable != b.StyleEditable
            || a.BgEditable != b.BgEditable || a.HoverEditable != b.HoverEditable
            || a.RadiusEditable != b.RadiusEditable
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
        // 后续新增字段曾漏在这里，导致面板改完“回树又弹回去”（合并时把新值丢了）
        dst.Radius = src.Radius;
        dst.ScreenX = src.ScreenX; dst.ScreenY = src.ScreenY;
        dst.BgEditable = src.BgEditable;
        dst.HoverEditable = src.HoverEditable;
        dst.RadiusEditable = src.RadiusEditable;
        dst.StyleEditable = src.StyleEditable;
        dst.Padding = src.Padding;
        dst.BorderBrush = src.BorderBrush;
        dst.BorderThickness = src.BorderThickness;
        dst.HasShadow = src.HasShadow; dst.ShadowColor = src.ShadowColor;
        dst.ShadowBlur = src.ShadowBlur; dst.ShadowDepth = src.ShadowDepth;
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
    private sealed record CategoryOption(string Label, ElementCategory? Value)
    {
        public override string ToString() => Label;   // ComboBox 直接显示它
    }

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // 网页模式：同一棵树选中 DOM 节点 → 控制器渲染属性并定位页面。
        // 这里只把选中项原样交给控制器，不判具体节点类型——树控件的路由
        // 不该认识 WebNode，否则网页功能包搬出去时这段要改。
        if (_mode == "web")
        {
            if (!_web.TrySelect(Tree.SelectedItem))
                // 选中被清空（例如重抓后该元素已从 DOM 消失）：属性面板与预览必须一起清掉，
                // 否则面板会一直显示一个已经不存在元素的内容，和「树里没有选中」自相矛盾。
                _web.ClearSelection();
            return;
        }
        if (Tree.SelectedItem is not UiNode node)
        {
            PreviewBorder.Visibility = Visibility.Collapsed;
            // 安卓：树里没有选中时，真机画面上的标记框也必须消失，
            // 否则会一直框着上一个节点，和"没选中"自相矛盾。
            if (_mode == "android")
            {
                _selected = null;
                ShowAndroidMark(null);
            }
            return;
        }
        // 安卓：选中真机节点 → 同一套属性面板（只读 + 回写入口）。
        // 不发 SELECT：探针根本没在跑，发了只会得到一条"找不到控件"的噪音。
        if (_mode == "android")
        {
            _selected = node;
            RenderProps(node);
            ShowAndroidMark(node);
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
        bool browserLive = _web.IsBrowserReady && BrowserHost.Children.Contains(_web.View);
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
