using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using QScope.Host.Views;

namespace QScope.Host.Web;

/// <summary>
/// 网页工程探测器主窗口：内嵌浏览器（自有 WebView2 实例）+ DOM 树 + 属性面板。
/// 与 PyQt 模式完全独立：本窗口所有逻辑只经 WebBridge 与页面交互，
/// 不触碰 PyQt 模式的任何类型。
/// </summary>
public partial class WebStudioWindow : Window
{
    private readonly WebBridge _bridge = new();
    private readonly ObservableCollection<WebNode> _rootList = new();
    private readonly HashSet<string> _expandedIds = new();
    private WebNode? _selected;
    private bool _rendering;
    private bool _syncingFromPick;
    private string? _workdir;
    private string? _pendingPickPath;

    private readonly System.Windows.Threading.DispatcherTimer _treeRefreshTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(250),
    };

    public WebStudioWindow()
    {
        InitializeComponent();
        Tree.ItemsSource = _rootList;
        _treeRefreshTimer.Tick += async (_, _) =>
        {
            _treeRefreshTimer.Stop();
            await PullTreeAsync("set");
        };

        _bridge.OnLog += msg => Dispatcher.Invoke(() => AppendLog(msg));
        _bridge.OnPicked += path => Dispatcher.Invoke(() => SelectFromPick(path));
        _bridge.OnPickStateChanged += on => Dispatcher.Invoke(() =>
        {
            if (BtnPick.IsChecked != on) BtnPick.IsChecked = on; // 页面侧 ESC 退出同步回开关
        });
        _bridge.OnPageReady += () => Dispatcher.InvokeAsync(async () => await PullTreeAsync("page"));

        AppendLog("网页工程模式：选择一个包含 index.html 的文件夹开始。");
    }

    // ---------------- 工程打开 ----------------

    private async void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择网页工程文件夹（含 index.html）" };
        if (dlg.ShowDialog(this) != true) return;
        await OpenProjectAsync(dlg.FolderName);
    }

    private async void BtnReload_Click(object sender, RoutedEventArgs e)
    {
        if (_workdir == null) return;
        await PullTreeAsync("manual");
        AppendLog("已重新拉取页面结构");
    }

    private async Task OpenProjectAsync(string folder)
    {
        var entry = WebBridge.FindEntry(folder);
        if (entry == null)
        {
            MessageBox.Show(this,
                $"该文件夹内没有找到入口文件：\n{string.Join(" / ", WebBridge.EntryCandidates)}",
                "QScope · 网页工程", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true);
        try
        {
            await _bridge.OpenProjectAsync(Browser, folder);
            _workdir = folder;
            TxtWorkdir.Text = folder;
            _rootList.Clear();
            _expandedIds.Clear();
            _selected = null;
            ClearProps("页面加载中…");
            BtnReload.IsEnabled = true;
            BtnPick.IsEnabled = true;
            DotState.Fill = (Brush)FindResource("OkBrush");
            TxtState.Text = "已打开";
        }
        catch (Exception ex)
        {
            DotState.Fill = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x70));
            TxtState.Text = "打开失败";
            MessageBox.Show(this,
                "内嵌浏览器初始化失败：" + ex.Message +
                "\n\n请确认已安装 Microsoft WebView2 Runtime（多数 Windows 10/11 已内置）。",
                "QScope · 网页工程", MessageBoxButton.OK, MessageBoxImage.Error);
            AppendLog("打开失败：" + ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    // ---------------- 树拉取与合并 ----------------

    private async Task PullTreeAsync(string reason)
    {
        var snap = await _bridge.GetTreeAsync();
        if (snap?.Tree == null) return;

        foreach (var n in Traverse(_rootList))
            if (n.IsExpanded) _expandedIds.Add(n.Path);

        // body 的直接子元素作为顶层（与 PyQt 模式的「顶层窗口列表」对称）
        var topLevel = snap.Tree.Children;
        WebTreeMerge.Merge(_rootList, topLevel);
        foreach (var r in _rootList) r.IsExpanded = true;

        var liveIds = new HashSet<string>(Traverse(_rootList).Select(n => n.Path));
        _expandedIds.IntersectWith(liveIds);

        TxtStats.Text = $"{snap.Title}  ·  元素 {snap.Count}";

        // 恢复选中 / 拾取待定位（容器生成后）
        var restoreId = _selected?.Path;
        var pickId = _pendingPickPath;
        _ = Dispatcher.BeginInvoke(new Action(() =>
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
                else _selected = null;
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

        ApplyFilter();
    }

    private async void ScheduleTreeRefresh()
    {
        // SET 后的防抖刷新：连续编辑合并为一次拉取
        _treeRefreshTimer.Stop();
        _treeRefreshTimer.Start();
        await Task.CompletedTask;
    }

    private static IEnumerable<WebNode> Traverse(IEnumerable<WebNode> roots)
    {
        foreach (var r in roots)
        {
            yield return r;
            foreach (var d in Traverse(r.Kids)) yield return d;
        }
    }

    // ---------------- 选择与联动 ----------------

    private async void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (Tree.SelectedItem is not WebNode node) return;
        _selected = node;
        RenderProps(node);
        if (!_syncingFromPick && _workdir != null)
            await _bridge.LocateAsync(node.Path); // 点树 → 页面滚动定位 + 描边
    }

    private void SelectFromPick(string path)
    {
        AppendLog("◀ 拾取元素：" + path);
        var node = WebTreeMerge.FindById(_rootList, path);
        if (node == null)
        {
            _pendingPickPath = path;
            AppendLog("树中暂无该元素，刷新后自动定位");
            _ = PullTreeAsync("pick");
            return;
        }
        var p = node.Parent;
        while (p != null) { p.IsExpanded = true; p = p.Parent; }
        _syncingFromPick = true;
        Dispatcher.BeginInvoke(new Action(() =>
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
        Tree.UpdateLayout();
        var tvi = GetTreeViewItem(Tree, node);
        if (tvi != null)
        {
            tvi.IsSelected = true;
            tvi.BringIntoView();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Tree.UpdateLayout();
                var tvi2 = GetTreeViewItem(Tree, node);
                if (tvi2 != null) { tvi2.IsSelected = true; tvi2.BringIntoView(); }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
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

    // ---------------- 拾取开关 ----------------

    private async void BtnPick_Checked(object sender, RoutedEventArgs e)
    {
        AppendLog("拾取模式：在页面里点击任意元素（点击会被拦截）");
        await _bridge.SetPickAsync(true);
    }

    private async void BtnPick_Unchecked(object sender, RoutedEventArgs e)
    {
        await _bridge.SetPickAsync(false);
    }

    // ---------------- 过滤 ----------------

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        string kw = TxtSearch.Text.Trim();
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
            n.UIVisible = visible ? Visibility.Visible : Visibility.Collapsed;
            if (kidVisible && kw.Length > 0) n.IsExpanded = true;
            return visible;
        }
        foreach (var r in _rootList) Eval(r);
    }

    // ---------------- 属性面板 ----------------

    private void RenderProps(WebNode n)
    {
        n.PropsDirty = false;
        double savedOffset = PropsScroll.VerticalOffset;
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
            Dispatcher.BeginInvoke(new Action(() =>
                PropsScroll.ScrollToVerticalOffset(savedOffset)),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void RenderPropsCore(WebNode n)
    {
        PropsPanel.Children.Clear();

        // 标识
        var idGroup = NewGroup("元素");
        AddRow(idGroup, "标签", n.Tag);
        AddRow(idGroup, "id", string.IsNullOrEmpty(n.IdAttr) ? "（无）" : n.IdAttr);
        AddRow(idGroup, "class", string.IsNullOrEmpty(n.ClassAttr) ? "（无）" : n.ClassAttr);
        AddRow(idGroup, "CSS 路径", n.Path);
        AddRow(idGroup, "位置尺寸", n.RectText);
        AddRow(idGroup, "显示", n.Visible ? "可见" : "隐藏");

        // 文字与颜色
        var textGroup = NewGroup("文字与颜色（回车实时改）");
        if (!string.IsNullOrEmpty(n.Text))
            AddRow(textGroup, "文本", MakeEditor(n.Text, "text"));
        AddColorRow(textGroup, "文字颜色", n.Style.Color, "color");
        AddColorRow(textGroup, "背景颜色", n.Style.Background, "background-color");
        AddRow(textGroup, "字号", MakeNum(n.Style.FontSize > 0 ? ((int)n.Style.FontSize).ToString() : "", "font-size", min: 1, max: 300));
        AddRow(textGroup, "字体", MakeEditor(n.Style.FontFamily, "font-family"));
        var styleRow = new StackPanel { Orientation = Orientation.Horizontal };
        styleRow.Children.Add(MakeCheck("加粗", n.Style.Bold, "font-weight", "bold", "normal"));
        styleRow.Children.Add(MakeCheck("斜体", n.Style.Italic, "font-style", "italic", "normal"));
        AddRow(textGroup, "字形", styleRow);

        // 盒模型
        var box = NewGroup("盒模型（px，回车实时改）");
        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        sizeRow.Children.Add(MakeNum(RectAt(n, 2) > 0 ? RectAt(n, 2).ToString() : "", "width", min: 0, max: 8000, width: 70));
        sizeRow.Children.Add(new TextBlock { Text = " × ", VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush });
        sizeRow.Children.Add(MakeNum(RectAt(n, 3) > 0 ? RectAt(n, 3).ToString() : "", "height", min: 0, max: 8000, width: 70));
        AddRow(box, "宽 × 高", sizeRow);
        AddFour(box, "外边距", "margin");
        AddFour(box, "内边距", "padding");

        // 说明
        var note = NewGroup("说明");
        AddRow(note, "修改方式", "所有修改立即在页面生效；源码回写在保存时统一进行");
    }

    private static int RectAt(WebNode n, int idx)
        => n.Rect is { Count: 4 } r && idx >= 0 && idx < 4 ? r[idx] : 0;

    private void AddFour(GroupBox gb, string label, string prefix)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        string[] suffixes = { "top", "right", "bottom", "left" };
        string[] marks = { " 上", " 右", " 下", " 左" };
        for (int i = 0; i < 4; i++)
        {
            row.Children.Add(MakeNum("", $"{prefix}-{suffixes[i]}", min: 0, max: 2000, width: 52));
            row.Children.Add(new TextBlock { Text = marks[i], VerticalAlignment = VerticalAlignment.Center, Foreground = DimBrush, FontSize = 11 });
        }
        AddRow(gb, label, row);
    }

    // ---------------- 编辑器工厂 ----------------

    private TextBox MakeEditor(string value, string prop)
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
            _ = ApplySet(prop, v);
            original = v;
        }
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        tb.LostFocus += (_, _) => Commit();
        return tb;
    }

    private TextBox MakeNum(string value, string prop, double min, double max, double width = 70)
    {
        var tb = MakeEditor(value, prop);
        tb.Width = width;
        tb.ToolTip = $"范围 {min}–{max}";
        return tb;
    }

    private CheckBox MakeCheck(string label, bool initial, string prop, string onValue, string offValue)
    {
        var chk = new CheckBox
        {
            Content = label,
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        chk.Checked += (_, _) => { if (!_rendering) _ = ApplySet(prop, onValue); };
        chk.Unchecked += (_, _) => { if (!_rendering) _ = ApplySet(prop, offValue); };
        return chk;
    }

    private void AddColorRow(GroupBox gb, string label, string hex, string prop)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var tb = MakeEditor(string.IsNullOrWhiteSpace(hex) ? "" : hex.ToUpperInvariant(), prop);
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
                var dlg = new ColorPickerDialog(color) { Owner = this };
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

    private async Task ApplySet(string prop, string value)
    {
        if (_selected == null) return;
        bool ok = await _bridge.SetPropAsync(_selected.Path, prop, value);
        if (ok) ScheduleTreeRefresh();
    }

    // ---------------- 小工具 ----------------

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
        PropsPanel.Children.Clear();
        PropsPanel.Children.Add(new TextBlock
        {
            Text = hint, Margin = new Thickness(6, 8, 0, 0), Foreground = DimBrush,
        });
    }

    private void SetBusy(bool busy)
    {
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
    }

    private void AppendLog(string msg)
    {
        TxtStatusLog.Text = $"[{DateTime.Now:HH:mm:ss}] {msg}";
    }

    private static readonly Brush DimBrush = (Brush)Application.Current.FindResource("TextDimBrush");
    private static readonly Brush WhiteBrush = (Brush)Application.Current.FindResource("TextBrush");
}
