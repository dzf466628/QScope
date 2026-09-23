using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using QScope.Host.Models;
using QScope.Host.Services;

namespace QScope.Host;

public partial class MainWindow : Window
{
    private readonly ProbeSession _session = new();
    private readonly ObservableCollection<UiNode> _rootList = new();
    private readonly HashSet<string> _expandedIds = new();
    private readonly AppSettings _settings = AppSettings.Load();

    private string? _workdir;
    private string? _pythonExe;
    private string _entry = "main.py";
    private string? _agentDir;
    private UiNode? _selected;
    private bool _syncingFromProbe;
    private bool _rendering;

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush OkBrush = (Brush)Application.Current.FindResource("OkBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");

    public MainWindow()
    {
        InitializeComponent();
        _agentDir = ProbeSession.LocateAgentDir();
        Tree.ItemsSource = _rootList;

        _session.OnLog += msg => Dispatcher.Invoke(() => AppendLog(msg));
        _session.OnTree += snap => Dispatcher.Invoke(() => RenderTree(snap));
        _session.OnClick += node => Dispatcher.Invoke(() => SelectFromProbe(node));
        _session.OnPatch += patch => Dispatcher.Invoke(() => ShowPatchDialog(patch));
        _session.OnStateChanged += running => Dispatcher.Invoke(() => SetRunning(running));

        if (_agentDir == null)
            AppendLog("警告：未找到 agent 目录（应位于仓库根 agent\\），请检查程序位置");
        else
            AppendLog($"探针目录就绪：{_agentDir}");

        RestoreSettings();
    }

    /// <summary>启动时还原上次的工程 / Python / 窗口布局。</summary>
    private void RestoreSettings()
    {
        if (_settings.WindowWidth is { } w && _settings.WindowHeight is { } h)
        {
            Width = w; Height = h;
            if (_settings.WindowLeft is { } l && _settings.WindowTop is { } t)
            { Left = l; Top = t; }
        }
        ChkInternal.IsChecked = _settings.ShowInternal;

        if (!string.IsNullOrEmpty(_settings.Workdir) && Directory.Exists(_settings.Workdir))
        {
            _workdir = _settings.Workdir;
            TxtWorkdir.Text = _workdir;
            if (File.Exists(Path.Combine(_workdir, "main.py")))
                _entry = "main.py";
            _pythonExe = File.Exists(_settings.PythonExe) ? _settings.PythonExe : null;
            if (_pythonExe == null)
                _pythonExe = FindVenvPython(_workdir) ?? FindGlobalPython();
            TxtPython.Text = _pythonExe ?? "未找到 python.exe，请点「更改」";
            AppendLog($"已还原上次工程：{_workdir}");
        }
    }

    private void SaveSettings()
    {
        _settings.Workdir = _workdir;
        _settings.PythonExe = _pythonExe;
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _settings.ShowInternal = ChkInternal.IsChecked == true;
        _settings.Save();
    }

    // ---------------- 工程选择 / Python 探测 ----------------

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择 PyQt 工程根目录（含 main.py）" };
        if (dlg.ShowDialog(this) != true) return;
        _workdir = dlg.FolderName;
        TxtWorkdir.Text = _workdir;

        // 入口探测：根目录 main.py
        if (File.Exists(Path.Combine(_workdir, "main.py")))
            _entry = "main.py";

        // Python 探测：优先工程虚拟环境（.venv / venv / env），再全局
        _pythonExe = FindVenvPython(_workdir) ?? FindGlobalPython();
        TxtPython.Text = _pythonExe ?? "未找到 python.exe，请点「更改」";

        AppendLog($"已选择工程：{_workdir}");
        AppendLog(_pythonExe != null ? $"Python：{_pythonExe}" : "未自动找到 Python，请手动选择");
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
            if (!p.WaitForExit(4000))
            {
                try { p.Kill(true); } catch { /* ignore */ }
                return null;
            }
            var s = p.StandardOutput.ReadToEnd().Trim();
            return !string.IsNullOrEmpty(s) && File.Exists(s) ? s : null;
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
            p.WaitForExit(3000);
            var lines = p.StandardOutput.ReadToEnd()
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in lines)
            {
                var path = raw.Trim();
                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }
        }
        catch { /* ignore */ }
        return result;
    }

    // ---------------- 启动 / 停止 / 重抓 / 拾取 ----------------

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_workdir) || !Directory.Exists(_workdir))
        {
            MessageBox.Show(this, "请先选择工程文件夹", "QScope");
            return;
        }
        if (string.IsNullOrEmpty(_pythonExe) || !File.Exists(_pythonExe))
        {
            MessageBox.Show(this, "未找到可用的 python.exe，请点「更改」选择", "QScope");
            return;
        }
        if (string.IsNullOrEmpty(_agentDir))
        {
            MessageBox.Show(this, "agent 探针目录缺失", "QScope");
            return;
        }
        string entryPath = Path.Combine(_workdir, _entry);
        if (!File.Exists(entryPath))
        {
            if (MessageBox.Show(this, $"未找到入口 {_entry}，是否仍要启动？", "QScope",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                return;
        }
        _rootList.Clear();
        _expandedIds.Clear();
        _selected = null;
        PropsPanel.Children.Clear();
        PropsPanel.Children.Add(new TextBlock
        {
            Text = "未选中控件", Margin = new Thickness(10, 14, 0, 0), Foreground = DimBrush,
        });
        _session.Start(_agentDir!, _pythonExe!, _workdir!, entryPath);
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e) => _session.Stop();

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        _session.SendCommand("TREE");
        AppendLog("已请求重抓控件树");
    }

    private void BtnPick_Checked(object sender, RoutedEventArgs e)
    {
        _session.SendCommand("PICK_ON");
        AppendLog("拾取模式：在目标程序窗口上点击任意控件（点击会被拦截，不触发业务）");
    }

    private void BtnPick_Unchecked(object sender, RoutedEventArgs e)
    {
        _session.SendCommand("PICK_OFF");
        _session.SendCommand("CLEAR");
    }

    private void SetRunning(bool running)
    {
        BtnStart.IsEnabled = !running;
        BtnStop.IsEnabled = running;
        BtnRefresh.IsEnabled = running;
        BtnPick.IsEnabled = running;
        if (!running) BtnPick.IsChecked = false;
        DotState.Fill = running ? OkBrush : new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
        TxtState.Text = running ? "已注入，正在探测" : "未连接";
    }

    // ---------------- 树渲染 ----------------

    private void RenderTree(TreeSnapshot snap)
    {
        // 保存旧展开状态
        foreach (var n in Traverse(_rootList))
            if (n.IsExpanded) _expandedIds.Add(n.Id);

        _rootList.Clear();
        if (snap.Windows == null)
        {
            _expandedIds.Clear();
            return;
        }

        int windowCount = snap.Windows.Count;
        foreach (var w in snap.Windows)
        {
            LinkNode(w, null);
            w.IsExpanded = true; // 窗口默认展开
            _rootList.Add(w);
        }

        // 只保留仍存在于新树中的展开 id（控件销毁后指针 id 可能被新控件复用）
        var liveIds = new HashSet<string>(Traverse(_rootList).Select(n => n.Id));
        _expandedIds.IntersectWith(liveIds);

        int realWindows = snap.Windows.Count(w => w.Internal != true);
        TxtStats.Text =
            $"真实窗口 {realWindows} 个（含 Qt 内部共 {windowCount}） · UI 元素 {snap.Count} 个 · v{snap.Version} · {snap.CapturedAt}";

        // 恢复选中
        if (_selected != null)
        {
            var again = FindById(_rootList, _selected.Id);
            if (again != null)
            {
                _syncingFromProbe = true;
                SelectNodeInView(again);
                _syncingFromProbe = false;
                RenderProps(again);
            }
            else _selected = null;
        }
        ApplyFilter();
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
        if (_expandedIds.Contains(node.Id)) node.IsExpanded = true;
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
            // 树可能还没刷新，先强制重抓，下次 click 再选
            AppendLog($"探针选中 {fresh.Cls}，但树中暂无该节点（已请求重抓）");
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
        var tvi = GetTreeViewItem(Tree, node);
        if (tvi != null)
        {
            tvi.IsSelected = true;
            tvi.BringIntoView();
        }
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

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Tree.SelectedItem is not UiNode node) return;
        _selected = node;
        RenderProps(node);
        if (!_syncingFromProbe)
            _session.SendCommand($"SELECT:{node.Id[1..]}"); // 去掉 q 前缀，传 hex id
    }

    // ---------------- 过滤（搜索 + 内部窗口开关） ----------------

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        string kw = TxtSearch.Text.Trim();
        bool showInternal = ChkInternal.IsChecked == true;

        bool KeywordMatch(UiNode n)
        {
            if (kw.Length == 0) return true;
            return (n.Cls.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || n.ObjectName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || n.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || (n.WindowTitle?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)
                || (n.SrcFile?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        bool Eval(UiNode n)
        {
            bool kidVisible = false;
            foreach (var k in n.Kids)
                if (Eval(k)) kidVisible = true;
            bool self = KeywordMatch(n);
            bool visible = self || kidVisible;
            if (n.IsWindow && n.Internal == true && !showInternal) visible = false;
            n.UIVisible = visible ? Visibility.Visible : Visibility.Collapsed;
            if (kidVisible && kw.Length > 0) n.IsExpanded = true;
            return visible;
        }

        foreach (var r in _rootList) Eval(r);
    }

    // ---------------- 属性检查器 ----------------

    private void RenderProps(UiNode n)
    {
        _rendering = true;
        try
        {
            RenderPropsCore(n);
        }
        finally
        {
            _rendering = false;
        }
    }

    private void RenderPropsCore(UiNode n)
    {
        PropsPanel.Children.Clear();

        if (n.IsWindow)
        {
            var g = NewGroup("窗口");
            AddRow(g, "类型", n.WindowKind ?? "window");
            AddRow(g, "标题", n.WindowTitle ?? "");
            AddRow(g, "模态", n.Modal == true ? "是" : "否");
            AddRow(g, "HWND", n.Hwnd?.ToString() ?? "");
            if (!string.IsNullOrEmpty(n.OwnerWindowTitle) || !string.IsNullOrEmpty(n.OwnerWindowId))
                AddRow(g, "归属窗口", n.OwnerWindowTitle ?? n.OwnerWindowId ?? "");
            if (n.Internal == true) AddRow(g, "备注", "Qt 内部顶层窗口（非用户代码创建）");
        }

        var idGroup = NewGroup("标识");
        AddRow(idGroup, "类名", n.Cls);
        AddRow(idGroup, "角色", n.Role);
        AddRow(idGroup, "objectName", n.ObjectName);
        // 富文本 QLabel 改 text 会破坏 HTML，只读；普通控件文本可实时改
        if (!string.IsNullOrWhiteSpace(n.RichText))
            AddRow(idGroup, "文本/标题", n.Name);
        else
            AddRow(idGroup, "文本/标题", MakeEditor(n.Name ?? "", "text", n.Id));
        AddRow(idGroup, "运行时 id", n.Id);
        if (!string.IsNullOrWhiteSpace(n.RichText))
        {
            // QLabel 富文本（HTML 拼艺术字/拼色）：纯文本已显示在上面，这里保留原始 HTML
            var rtBox = new TextBox
            {
                Text = n.RichText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                FontSize = 11,
                MaxHeight = 150,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            AddRow(idGroup, "富文本 HTML", rtBox);
        }

        var geo = NewGroup(n.InLayout ? "几何（受父布局管理，只读）" : "几何（回车实时改）");
        if (n.InLayout)
            AddRow(geo, "说明", "父级布局自动分配位置/大小，手动改动会被立即顶回");
        AddRow(geo, "X", GeoEditor(n.X.ToString(), "x", n.Id, n.InLayout));
        AddRow(geo, "Y", GeoEditor(n.Y.ToString(), "y", n.Id, n.InLayout));
        AddRow(geo, "宽度", GeoEditor(n.W.ToString(), "w", n.Id, n.InLayout));
        AddRow(geo, "高度", GeoEditor(n.H.ToString(), "h", n.Id, n.InLayout));
        AddRow(geo, "屏幕位置", $"{n.ScreenX}, {n.ScreenY}");
        if (n.SizeHint != null) AddRow(geo, "sizeHint", $"{n.SizeHint.W} × {n.SizeHint.H}");
        if (n.SizePolicy != null) AddRow(geo, "sizePolicy", $"{n.SizePolicy.H} / {n.SizePolicy.V}");

        var state = NewGroup("状态");
        AddRow(state, "可见", n.Visible ? "是" : "否");
        AddRow(state, "启用", n.Enabled ? "是" : "否");
        if (n.Checked.HasValue) AddRow(state, "选中", n.Checked.Value ? "是" : "否");
        AddRow(state, "直接子控件", n.ChildCount.ToString());

        var look = NewGroup("外观（回车实时改）");
        if (n.Font != null)
        {
            AddRow(look, "字体族", n.Font.Family);
            var fRow = new StackPanel { Orientation = Orientation.Horizontal };
            fRow.Children.Add(MakeEditor(n.Font.Size.ToString(), "fontSize", n.Id));
            fRow.Children.Add(new TextBlock
            {
                Text = " pt", VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0), Foreground = DimBrush,
            });
            AddRow(look, "字号", fRow);
        }
        if (!string.IsNullOrEmpty(n.Fg)) AddColorEditable(look, "前景", n.Fg!, "fg", n.Id);
        if (!string.IsNullOrEmpty(n.Bg)) AddColorEditable(look, "背景", n.Bg!, "bg", n.Id);

        if (n.Layout != null)
        {
            var lay = NewGroup("布局");
            AddRow(lay, "布局类型", n.Layout.Type);
            if (n.Layout.Margin is { Count: 4 } m)
                AddRow(lay, "内边距 L/T/R/B", $"{m[0]}, {m[1]}, {m[2]}, {m[3]}");
            AddRow(lay, "间距 spacing", n.Layout.Spacing.ToString());
        }

        if (!string.IsNullOrWhiteSpace(n.StyleSheet))
        {
            var qss = NewGroup("QSS 样式表");
            var box = new TextBox
            {
                Text = n.StyleSheet,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Mono,Consolas"),
                FontSize = 11,
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            AddRow(qss, "", box);
        }

        var src = NewGroup("源码定位");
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
            var btnWrite = new Button
            {
                Content = "写入源码改动", Style = (Style)FindResource("AccentBtn"),
                Margin = new Thickness(0, 4, 8, 0),
            };
            string hexId = n.Id[1..];
            btnWrite.Click += (_, _) =>
            {
                btnWrite.IsEnabled = false;
                AppendLog("正在生成源码补丁…");
                _session.SendCommand($"PATCH:{hexId}");
            };
            btnPanel.Children.Add(btnWrite);
            btnPanel.Children.Add(btnCode);
            btnPanel.Children.Add(btnCopy);
            AddRow(src, "", btnPanel);
        }
        else
        {
            AddRow(src, "创建位置", "无（Qt 内部创建，非用户代码）");
        }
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

    private static void AddRow(GroupBox gb, string label, string? value)
    {
        var panel = (StackPanel)gb.Content;
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, Foreground = DimBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 8, 2) };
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
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, Foreground = DimBrush, Margin = new Thickness(0, 2, 8, 2) };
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
        string _original = tb.Text?.Trim() ?? "";
        void Commit()
        {
            if (_rendering) return;
            string v = tb.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(v) || v == _original) return;
            _session.SendCommand($"SET:{nodeId[1..]}:{prop}:{v}");
            _original = v;
        }
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
        };
        tb.LostFocus += (_, _) => Commit();
        return tb;
    }

    private TextBox GeoEditor(string value, string prop, string nodeId, bool locked)
    {
        var tb = MakeEditor(value, prop, nodeId);
        if (locked) tb.IsEnabled = false;
        return tb;
    }

    private void AddColorEditable(GroupBox gb, string label, string hex, string prop, string nodeId)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            panel.Children.Add(new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(color),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
            });
        }
        catch { /* 颜色解析失败只显示输入框 */ }
        var tb = MakeEditor(hex.ToUpperInvariant(), prop, nodeId);
        tb.Width = 110;
        panel.Children.Add(tb);
        AddRow(gb, label, panel);
    }

    // ---------------- 源码回写预览 ----------------

    private void ShowPatchDialog(SourcePatch patch)
    {
        var bg = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        var panel = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2C));
        var border = new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4F));
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x9E));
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

        // 底部按钮
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
        };
        var btnApply = new Button
        {
            Content = patch.Edits is { Count: > 0 } ? $"保存修改（{patch.Edits!.Count} 处）" : "没有可写入的修改",
            Style = (Style)FindResource("AccentBtn"),
            IsEnabled = patch.Edits is { Count: > 0 },
        };
        var btnCancel = new Button { Content = "取消", Style = (Style)FindResource("Btn"), Margin = new Thickness(6, 0, 0, 0) };
        btnBar.Children.Add(btnApply);
        btnBar.Children.Add(btnCancel);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);

        // 内容
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = patch.File,
            Foreground = DimBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        if (patch.Edits is { Count: > 0 })
        {
            foreach (var e in patch.Edits!)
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
        else
        {
            body.Children.Add(new TextBlock { Text = "没有可自动回写的改动。", Foreground = YellowBrushRef() });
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

        btnApply.Click += (_, _) =>
        {
            _session.SendCommand("APPLY");
            AppendLog("已请求写入源码");
            win.Close();
        };
        btnCancel.Click += (_, _) => win.Close();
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

        MessageBox.Show("未找到 VSCode（code 命令不可用），路径已复制到剪贴板", "QScope");
        try { Clipboard.SetText(srcPath); } catch { /* ignore */ }
    }

    // ---------------- 日志 ----------------

    private void AppendLog(string msg)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {msg}\n";
        TxtLog.AppendText(line);
        // 限制行数
        if (TxtLog.LineCount > 500)
        {
            TxtLog.Text = string.Join("\n", TxtLog.Text.Split('\n').TakeLast(400));
        }
        TxtLog.ScrollToEnd();
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

    protected override void OnClosed(EventArgs e)
    {
        try { _session.Stop(); } catch { /* ignore */ }
        try { SaveSettings(); } catch { /* ignore */ }
        base.OnClosed(e);
    }
}
