// PyQt 模式：属性面板每条分支 + 树 + 过滤
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QScope.Host;
using QScope.Host.Models;
using QScope.Host.Services;
using QScope.Sdk;

internal static class ScenesQt
{
    static List<int> M(int a, int b, int c, int d) => new() { a, b, c, d };

    public static void Run()
    {
        // ---------- 1. 按钮：可改文本 ----------
        var p = Ctx.Qt("qt-01-按钮", new UiNode
        {
            Id = "q1", Cls = "QPushButton", Role = "Button", ObjectName = "btnSave", Name = "保存",
            Visible = true, Enabled = true, TextEditable = true, ValueEditable = false,
            X = 120, Y = 48, W = 88, H = 30, ScreenX = 120, ScreenY = 48,
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 },
            Fg = "#FFFFFF", Bg = "#2A2A30", Alignment = 132, ToolTip = "保存当前修改",
            StyleSheet = "QPushButton { border-radius: 6px; padding: 4px 12px; }",
            SizeHint = new SizeInfo { W = 88, H = 30 },
            SizePolicy = new SizePolicyInfo { H = "Fixed", V = "Fixed" },
            SrcFile = "main.py", SrcPath = @"C:/proj/main.py:42", SrcLine = 42,
            Layout = new LayoutInfo { Type = "QHBoxLayout", Margin = M(9, 9, 9, 9), Spacing = 6 },
        });
        Ctx.Check("按钮：文本是输入框（可改）", Ctx.Count<TextBox>(p) > 0 && p.Children.Count > 0);
        Ctx.Check("按钮：有外观组（文字颜色/背景色/对齐/工具提示）",
            Ctx.HasText(p, "文字颜色") && Ctx.HasText(p, "文字对齐") && Ctx.HasText(p, "工具提示"));
        Ctx.Check("按钮：源码定位显示 main.py:42", Ctx.HasText(p, "main.py:42"));
        Ctx.Check("按钮面板有「圆角」行",
    Ctx.HasText((DependencyObject)p, "圆角"));
Ctx.Check("按钮：有 QSS 样式表组", Ctx.HasGroup(p, "QSS"));

        // ---------- 2. 主窗口：窗口段 ----------
        p = Ctx.Qt("qt-02-主窗口", new UiNode
        {
            Id = "q2", Cls = "QMainWindow", Role = "Window", Name = "主窗口",
            IsWindow = true, WindowKind = "main", WindowTitle = "素材工坊", Modal = false, Hwnd = 678912,
            Visible = true, Enabled = true, W = 900, H = 680,
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 }, Fg = "#FFFFFF", Bg = "#1E1E22",
        });
        Ctx.Check("窗口：有「窗口」组（类型/标题/模态/HWND）",
            Ctx.HasText(p, "HWND") && Ctx.HasText(p, "模态") && Ctx.HasText(p, "窗口"));
        Ctx.Check("窗口：标题可直接编辑", Ctx.All<TextBox>(p).Any(t => t.Text == "素材工坊"));

        // ---------- 3. 表格控件：只读文本 + 数据组 ----------
        p = Ctx.Qt("qt-03-表格", Table());
        Ctx.Check("表格：文本行是只读（不是输入框）",
            Ctx.HasText(p, "文本（只读）") && Ctx.All<TextBox>(p).All(t => t.Text != "3 行 × 3 列"));
        Ctx.Check("表格：数据组齐全（规模/条数/已列出）",
            Ctx.HasText(p, "规模") && Ctx.HasText(p, "条数") && Ctx.HasText(p, "已列出"));

        // ---------- 4. 下拉框：只读文本 + 当前项 ----------
        p = Ctx.Qt("qt-04-下拉框", new UiNode
        {
            Id = "q4", Cls = "QComboBox", Role = "ComboBox", ObjectName = "cmbCity", Name = "上海",
            Visible = true, Enabled = true, TextEditable = false, ValueEditable = false,
            ItemCount = 3, CurrentIndex = 1, ChildCount = 3, W = 120, H = 28,
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 }, Fg = "#FFFFFF", Bg = "#2A2A30",
            PlaceholderText = "请选择城市",
        });
        Ctx.Check("下拉框：文本只读 + 显示当前项", Ctx.HasText(p, "文本（只读）") && Ctx.HasText(p, "上海"));
        Ctx.Check("下拉框：占位符仍可编辑（setPlaceholderText 存在）",
            Ctx.All<TextBox>(p).Any(t => t.Text == "请选择城市"));

        // ---------- 5-7. 数据项三类 ----------
        p = Ctx.Qt("qt-05-数据项-表格行", new UiNode
        {
            Id = "d1:r0", Cls = "QTableRow", Role = "Item", IsItem = true,
            Name = "第 1 行：1 | 登录页 | 已完成", Selected = true, Visible = true, Enabled = true,
            TextEditable = false, ValueEditable = false,
        });
        Ctx.Check("数据项-表格行：只读面板 + 类型/内容/状态",
            Ctx.HasText(p, "数据项（只读）") && Ctx.HasText(p, "表格行")
            && Ctx.HasText(p, "第 1 行") && Ctx.HasText(p, "当前项"));

        p = Ctx.Qt("qt-06-数据项-下拉项", new UiNode
        {
            Id = "d2:c1", Cls = "QComboBoxItem", Role = "Item", IsItem = true,
            Name = "上海（当前）", Selected = true, Visible = true, Enabled = true,
            TextEditable = false, ValueEditable = false,
        });
        Ctx.Check("数据项-下拉项：标出当前项", Ctx.HasText(p, "下拉选项") && Ctx.HasText(p, "当前项"));

        p = Ctx.Qt("qt-07-数据项-表头", new UiNode
        {
            Id = "d3:h0", Cls = "QHeaderSection", Role = "Item", IsItem = true,
            Name = "列A", Visible = true, Enabled = true, TextEditable = false, ValueEditable = false,
        });
        Ctx.Check("数据项-表头段：类型识别正确", Ctx.HasText(p, "表头段") && Ctx.HasText(p, "列A"));

        // ---------- 8. 菜单项：只读 ----------
        p = Ctx.Qt("qt-08-菜单项", new UiNode
        {
            Id = "a1", Cls = "QAction", Role = "Action", IsAction = true, Name = "自动保存",
            Shortcut = "Ctrl+S", Enabled = false, Checkable = true, Checked = true,
            HasSubmenu = false, Visible = true, TextEditable = false,
        });
        Ctx.Check("菜单项：只读面板 + 快捷键 + 禁用 + 勾选",
            Ctx.HasText(p, "菜单项（只读）") && Ctx.HasText(p, "Ctrl+S")
            && Ctx.HasText(p, "已禁用") && Ctx.HasText(p, "已勾选"));

        // ---------- 9. 富文本 QLabel：片段编辑 ----------
        p = Ctx.Qt("qt-09-富文本", new UiNode
        {
            Id = "q9", Cls = "QLabel", Role = "Label", Name = "素材工坊 v2",
            Visible = true, Enabled = true, TextEditable = true,
            RichText = "<span style='color:#FF3296;font-size:22px'>素材</span><span style='color:#FFFFFF'>工坊</span>",
            RichSegments = new List<RichSegmentInfo>
            {
                new() { Index = 0, Text = "素材", Color = "#FF3296", FontSize = 22 },
                new() { Index = 1, Text = "工坊", Color = "#FFFFFF", FontSize = 22 },
            },
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 22 },
            W = 240, H = 40,
        });
        Ctx.Check("富文本：有「文本 HTML」编辑器与「富文本片段」段",
            Ctx.HasText(p, "富文本片段") && Ctx.HasText(p, "片段 1") && Ctx.HasText(p, "片段 2"));

        // ---------- 10. 密码框 ----------
        p = Ctx.Qt("qt-10-密码框", new UiNode
        {
            Id = "q10", Cls = "QLineEdit", Role = "Input", Name = "••••", Masked = true,
            Visible = true, Enabled = true, TextEditable = true, PlaceholderText = "请输入密码",
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 }, W = 180, H = 28,
        });
        Ctx.Check("密码框：内容隐藏（不给可编辑明文）",
            Ctx.HasText(p, "密码输入框，内容已隐藏") && Ctx.All<TextBox>(p).All(t => t.Text != "••••"));

        // ---------- 11. 图片控件 ----------
        p = Ctx.Qt("qt-11-图片", new UiNode
        {
            Id = "q11", Cls = "QLabel", Role = "Label", Name = "", ObjectName = "lblLogo",
            Visible = true, Enabled = true, TextEditable = true, ValueEditable = false,
            HasPixmap = true, PixmapPath = @"assets/logo.png", PixmapSize = new SizeInfo { W = 128, H = 128 },
            ScaledContents = true, HasIcon = true, IconPath = @"assets/icon.png",
            IconSize = new SizeInfo { W = 24, H = 24 }, W = 128, H = 128,
        });
        Ctx.Check("图片：有「图片与图标」组", Ctx.HasGroup(p, "图片"));
        Ctx.Check("图片：路径与尺寸都能看到（在编辑器里）",
            Ctx.All<TextBox>(p).Any(t => (t.Text ?? "").Contains("assets/"))
            && Ctx.HasText(p, "图片尺寸"));

        // ---------- 12. 布局内控件：几何只读 ----------
        p = Ctx.Qt("qt-12-布局内", new UiNode
        {
            Id = "q12", Cls = "QPushButton", Role = "Button", Name = "确定", InLayout = true,
            Visible = true, Enabled = true, TextEditable = true, W = 88, H = 30,
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 },
            ParentLayout = new ParentLayoutInfo
            {
                Type = "QVBoxLayout", Margin = M(12, 12, 12, 12), Spacing = 8, Index = 2, Stretch = 1,
            },
        });
        Ctx.Check("布局内控件：几何说明为只读 + 父布局参数可见",
            Ctx.HasText(p, "父级布局") && Ctx.HasText(p, "受父布局管理"));

        // ---------- 13. 进度条 ----------
        p = Ctx.Qt("qt-13-进度条", new UiNode
        {
            Id = "q13", Cls = "QProgressBar", Role = "Progress", Name = "55%", Value = 55,
            Visible = true, Enabled = true, TextEditable = true, ValueEditable = true,
            Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 }, W = 240, H = 18,
        });
        Ctx.Check("进度条：有当前值编辑 + 进度段", Ctx.HasText(p, "当前值"));

        // ---------- 14. 纯容器 ----------
        p = Ctx.Qt("qt-14-纯容器", new UiNode
        {
            Id = "q14", Cls = "QWidget", Role = "Panel", Name = "", Visible = true, Enabled = true,
            TextEditable = false, ValueEditable = false, ChildCount = 4,
            Layout = new LayoutInfo { Type = "QVBoxLayout", Margin = M(6, 6, 6, 6), Spacing = 4 },
        });
        Ctx.Check("纯容器：不摆改不动的文本框", !Ctx.HasText(p, "文本（只读）") && !Ctx.HasText(p, "文本 HTML"));

        // ---------- 15. SVG 文本控件 ----------
        p = Ctx.Qt("qt-15-SVG", new UiNode
        {
            Id = "q15", Cls = "QLabel", Role = "Label", Name = "图标",
            Visible = true, Enabled = true, TextEditable = true,
            RichText = "<svg viewBox='0 0 24 24'><path stroke='#FF3296' stroke-width='2' d='M4 4h16v16H4z'/></svg>",
            SvgStroke = "#FF3296", SvgStrokeWidth = "2", W = 24, H = 24,
        });
        Ctx.Check("SVG：描边颜色与宽度可改", Ctx.HasText(p, "描边颜色") && Ctx.HasText(p, "描边宽度"));

        CheckFocusVisuals();
        CheckFilter();
        CheckTree();
    }

    // ---------- 键盘聚焦虚线是否真的关掉了 ----------
    // FocusVisualStyle 不是继承属性：Window 上设一次不会传给子元素，
    // 只能按控件类型逐个给。这里真的把控件建出来，读解析后的值。
    static void CheckFocusVisuals()
    {
        var host = new StackPanel { Width = 320 };
        var ctrls = new List<Control>
        {
            new Button { Content = "按钮" },
            new ToggleButton { Content = "开关" },
            new TextBox { Text = "输入" },
            new CheckBox { Content = "勾选" },
            new ComboBox(),
            new Slider(),
            new ListBoxItem { Content = "列表项" },
        };
        foreach (var c in ctrls) host.Children.Add(c);
        // 必须走一次测量，样式才会从 Application.Resources 解析到元素上
        host.Measure(new System.Windows.Size(320, double.PositiveInfinity));
        host.Arrange(new System.Windows.Rect(0, 0, 320, 300));
        host.UpdateLayout();

        foreach (var c in ctrls)
        {
            Ctx.Check($"{c.GetType().Name}：没有键盘聚焦虚线", c.FocusVisualStyle == null,
                c.FocusVisualStyle == null ? "" : "FocusVisualStyle 仍未置空");
        }
    }

    static UiNode Table() => new()
    {
        Id = "q3", Cls = "QTableWidget", Role = "Table", ObjectName = "tblTasks", Name = "3 行 × 3 列",
        Visible = true, Enabled = true, TextEditable = false, ValueEditable = false,
        ItemCount = 3, RowCount = 3, ColumnCount = 3, ChildCount = 6,
        W = 420, H = 200, Font = new FontInfo { Family = "Microsoft YaHei", Size = 9 },
        Fg = "#FFFFFF", Bg = "#252529",
        Layout = new LayoutInfo { Type = "QVBoxLayout", Margin = M(9, 9, 9, 9), Spacing = 6 },
        SrcPath = @"C:/proj/views/main_window.py:88", SrcFile = "main_window.py", SrcLine = 88,
    };

    // ---------- 树过滤（四个条件叠加） ----------
    static void CheckFilter()
    {
        UiNode N(string cls, string text, bool visible = true, bool? internalWin = null, bool isItem = false,
                 string role = "", params UiNode[] kids)
        {
            var n = new UiNode { Cls = cls, Name = text, Visible = visible, Internal = internalWin,
                IsItem = isItem, Role = role };
            foreach (var k in kids) n.Kids.Add(k);
            return n;
        }

        var btn = N("QPushButton", "保存");
        var row = N("QTableRow", "第 1 行：A1", isItem: true, role: "Item");
        var hidden = N("QLabel", "隐藏文字", visible: false);
        var inner = N("QWidget", "qt_scrollarea_viewport", internalWin: true);
        var root = N("QWidget", "", kids: new[] { btn, row, hidden, inner });

        UiTreeFilter.Apply(new[] { root }, "保存", false, false);
        Ctx.Check("过滤-关键字：命中项可见、其余收起",
            btn.UIVisible == System.Windows.Visibility.Visible
            && row.UIVisible == System.Windows.Visibility.Collapsed);

        UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: true);
        Ctx.Check("过滤-显示隐藏：隐藏项才出现", hidden.UIVisible == System.Windows.Visibility.Visible);
        UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: false);
        Ctx.Check("过滤-默认：隐藏项不出", hidden.UIVisible == System.Windows.Visibility.Collapsed);

        UiTreeFilter.Apply(new[] { root }, "", showInternal: true, showHidden: true);
        Ctx.Check("过滤-内部件：勾选后才显示", inner.UIVisible == System.Windows.Visibility.Visible);
        UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: true);
        Ctx.Check("过滤-内部件：默认收起", inner.UIVisible == System.Windows.Visibility.Collapsed);

        UiTreeFilter.Apply(new[] { root }, "", false, true, ElementCategory.Item);
        Ctx.Check("过滤-类别=数据项：只留数据项", row.UIVisible == System.Windows.Visibility.Visible
            && btn.UIVisible == System.Windows.Visibility.Collapsed);

        UiTreeFilter.Apply(new[] { root }, "", false, true, null);
        Ctx.Check("过滤-清空类别：全部恢复", btn.UIVisible == System.Windows.Visibility.Visible);
    }

    // ---------- 树渲染 ----------
    static void CheckTree()
    {
        var snap = new TreeSnapshot
        {
            Reason = "screenshot", Pid = 1234, Workdir = @"C:/proj", Count = 9,
            Windows = new List<UiNode>
            {
                new() { Id = "q100", Cls = "QMainWindow", Role = "Window", Name = "素材工坊",
                        IsWindow = true, WindowKind = "main", WindowTitle = "素材工坊", Visible = true, Enabled = true,
                        Children = new List<UiNode>
                        {
                            new() { Id = "q101", Cls = "QPushButton", Role = "Button", Name = "保存按钮",
                                    Visible = true, Enabled = true, SrcFile = "main.py", SrcPath = "main.py:42" },
                            new() { Id = "q102", Cls = "QComboBox", Role = "ComboBox", Name = "上海",
                                    Visible = true, Enabled = true },
                            new() { Id = "q103", Cls = "QTableWidget", Role = "Table", Name = "3 行 × 3 列",
                                    Visible = true, Enabled = true, ItemCount = 3, RowCount = 3, ColumnCount = 3,
                                    Children = new List<UiNode>
                                    {
                                        new() { Id = "d:r0", Cls = "QTableRow", Role = "Item", IsItem = true,
                                                Name = "第 1 行：1 | 登录页 | 已完成", Visible = true, Enabled = true,
                                                Selected = true },
                                        new() { Id = "d:r1", Cls = "QTableRow", Role = "Item", IsItem = true,
                                                Name = "第 2 行：2 | 设置页 | 进行中", Visible = true, Enabled = true },
                                    } },
                            new() { Id = "q104", Cls = "QTabWidget", Role = "Tab", Name = "关于",
                                    Visible = true, Enabled = true, ItemCount = 2, CurrentIndex = 1 },
                            new() { Id = "q105", Cls = "QPushButton", Role = "Button", Name = "删除按钮",
                                    Visible = true, Enabled = false },
                            new() { Id = "q106", Cls = "QWidget", Role = "Panel", Name = "qt_scrollarea_viewport",
                                    Visible = true, Enabled = true, Internal = true },
                        } },
                new() { Id = "q200", Cls = "QMenu", Role = "Menu", Name = "文件", IsWindow = true,
                        WindowKind = "menu", WindowTitle = "", Visible = true, Transient = true,
                        Children = new List<UiNode>
                        {
                            new() { Id = "a1", Cls = "QAction", Role = "Action", IsAction = true, Name = "新建",
                                    Shortcut = "Ctrl+N", Visible = true, Enabled = true },
                            new() { Id = "a2", Cls = "QAction", Role = "Action", IsAction = true, Separator = true,
                                    Visible = true, Enabled = true },
                        } },
            },
        };

        var renderTree = typeof(MainWindow).GetMethod("RenderTree", BindingFlags.NonPublic | BindingFlags.Instance);
        var tree = (TreeView)Ctx.Field(Ctx.Win, "Tree");
        renderTree.Invoke(Ctx.Win, new object[] { snap });
        // Tree 的 Height 是 NaN（由父容器给），不能走"按内容高度"那条路：给定尺寸直接排。
        tree.Measure(new System.Windows.Size(430, 620));
        tree.Arrange(new System.Windows.Rect(0, 0, 430, 620));
        tree.UpdateLayout();
        Ctx.Element("qt-16-控件树", tree, 430, measureHeight: false, fixedHeight: 620);

        Ctx.Check("树：渲染出根窗口与控件节点", tree.Items.Count >= 2);
        foreach (var it in tree.Items)
            Console.WriteLine($"TREE-ITEM|{it?.GetType().Name}|{(it as UiNode)?.Cls}|{(it as UiNode)?.DisplayTitle}"
                              + $"|kids={(it as UiNode)?.Kids.Count}");
        var roots = tree.Items.Cast<UiNode>().ToList();
        var main = roots.FirstOrDefault(r => r.Cls == "QMainWindow");
        Ctx.Check("树：主窗口节点标题带窗口名", main != null && main.DisplayTitle == "素材工坊");
        var table = main?.Kids.FirstOrDefault(k => k.Cls == "QTableWidget");
        Ctx.Check("树：数据行显示为内容而非空壳",
            table != null && table.Kids.Any(k => k.DisplayTitle.Contains("第 1 行：1 | 登录页")));
        Ctx.Check("树：数据行字形是 ▪、菜单项是 ▸",
            table?.Kids.FirstOrDefault()?.KindGlyph == "▪"
            && roots.FirstOrDefault(r => r.Cls == "QMenu")?.Kids.FirstOrDefault()?.KindGlyph == "▸");
        Ctx.Check("树：禁用控件带「禁用」状态字",
            main != null && main.Kids.Any(k => k.StatusGlyph == "禁用"));
        Ctx.Check("树：内部件节点被标 internal（默认会收起）",
            main != null && main.Kids.Any(k => k.Internal == true));
        Ctx.Check("树：菜单项显示「新建   Ctrl+N」",
            roots.FirstOrDefault(r => r.Cls == "QMenu")?.Kids.FirstOrDefault()?.DisplayTitle == "新建   Ctrl+N");
        Ctx.Check("树：类别徽标（表格=列表表格、数据行=数据项）",
            table?.CategoryLabel == "列表表格"
            && table?.Kids.FirstOrDefault(k => k.IsItem)?.CategoryLabel == "数据项");

        // ---------- 样式剪贴板：复制/粘贴（此前 WPF 模式整段缺失，这里钉住 Qt 通道） ----------
        RunStyleClipTests();
    }

    private static void RunStyleClipTests()
    {
        var win = Ctx.Win;
        var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(MainWindow).GetField("_mode", bf)!.SetValue(win, "pyqt");
        var src = new UiNode
        {
            Id = "qclip1", Cls = "QPushButton", Role = "Button", Name = "来源",
            Visible = true, Enabled = true,
            Fg = "#FF0000", Bg = "#00FF00", Radius = "8", HoverBg = "#112233",
            Font = new FontInfo { Family = "Arial", Size = 10 },
        };
        typeof(MainWindow).GetField("_selected", bf)!.SetValue(win, src);
        typeof(MainWindow).GetMethod("MenuCopyStyle_Click", bf)!.Invoke(win, new object[] { win, new RoutedEventArgs() });
        var statusLog = Ctx.Field(win, "TxtStatusLog") as System.Windows.Controls.TextBlock;
        string afterCopy = statusLog?.Text ?? "";
        Ctx.Check("样式剪贴板：复制收集 9 项（含 underline 常规项）",
            afterCopy.Contains("已复制 9 项外观样式", StringComparison.Ordinal), afterCopy);

        var dst = new UiNode { Id = "qclip2", Cls = "QPushButton", Role = "Button", Name = "目标", Visible = true, Enabled = true };
        typeof(MainWindow).GetField("_selected", bf)!.SetValue(win, dst);
        typeof(MainWindow).GetMethod("MenuPasteStyle_Click", bf)!.Invoke(win, new object[] { win, new RoutedEventArgs() });

        string afterPaste = statusLog?.Text ?? "";
        Ctx.Check("样式剪贴板：粘贴走 SETMANY 通道",
            afterPaste.Contains("粘贴 9 项样式", StringComparison.Ordinal), afterPaste);
        typeof(MainWindow).GetField("_mode", bf)!.SetValue(win, "");
    }
}
