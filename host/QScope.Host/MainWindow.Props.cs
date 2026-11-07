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

// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// MainWindow 的 partial 拆分（OPT-044）：属性检查器（RenderProps 全家 + 编辑器工厂）
// 只做剪切-粘贴，不改任何逻辑；所有实例成员与主文件共享同一个 partial 类。
public partial class MainWindow : Window
{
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

    /// <summary>
    /// 安卓节点的属性面板：**只读展示 + 写回入口**，用的是和 PyQt 同一套分组/行样式。
    ///
    /// 为什么没有输入框：uiautomator 给的是无障碍树，只有 class / resource-id / text /
    /// content-desc / bounds，**没有字号、颜色、padding**。能改的只有布局 XML 里的属性，
    /// 而且改完必须重新构建安装——所以这里不摆一堆改不动的框，只留一个明确的
    /// 「改属性（写回 XML）…」入口，点进去就是那个能改的窗口。
    /// </summary>
    private void RenderAndroidProps(UiNode n)
    {
        var src = n.AndroidSource;
        if (src == null) return;

        PreviewLabel.Text = $"{src.ShortClass}  {src.ShortId}";

        var id = NewGroup("标识");
        AddRow(id, "类名", src.Cls);
        AddRow(id, "resource-id", string.IsNullOrEmpty(src.ResourceId) ? "（无）" : src.ResourceId);
        AddRow(id, "包名", string.IsNullOrEmpty(src.Package) ? "（空）" : src.Package);

        var content = NewGroup("内容");
        AddRow(content, "文字", string.IsNullOrEmpty(src.Text) ? "（空）" : src.Text);
        AddRow(content, "content-desc", string.IsNullOrEmpty(src.ContentDesc) ? "（空）" : src.ContentDesc);
        AddRow(content, "状态", AndroidStatusText(src));

        var geo = NewGroup("位置与尺寸");
        AddRow(geo, "bounds", string.IsNullOrEmpty(src.BoundsRaw) ? "（空）" : src.BoundsRaw);
        AddRow(geo, "尺寸", $"{src.Width} × {src.Height}");
        AddRow(geo, "中心点", $"{src.Left + src.Width / 2}, {src.Top + src.Height / 2}");

        // ---- 源码定位：有 resource-id 且建过索引，才能给出文件:行号 ----
        var loc = NewCollapsibleGroup("源码定位", expanded: true);
        var matches = string.IsNullOrEmpty(n.ObjectName) || !_android.HasLayoutIndex
            ? new List<AndroidLayoutMatch>()
            : _android.FindLayout(n.ObjectName).ToList();
        if (string.IsNullOrEmpty(n.ObjectName))
            AddRow(loc, "布局", "这个节点没有 resource-id，映射不到布局里的元素，改不了源码。");
        else if (!_android.HasLayoutIndex)
            AddRow(loc, "布局", "还没建索引。工具 → 连接 Android 设备 → 工程目录 → 建索引。");
        else if (matches.Count == 0)
            AddRow(loc, "布局", $"索引里没有 {n.ObjectName}（可能是代码里 new 出来的控件）。");
        else
        {
            foreach (var m in matches.Take(4)) AddRow(loc, "位置", m.Display);
            if (matches.Count > 4) AddRow(loc, "", $"…… 还有 {matches.Count - 4} 处");
        }

        // ---- 操作 ----
        var act = NewGroup("操作");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        var btnTap = new Button { Content = "点击", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 8, 0) };
        var btnLong = new Button { Content = "长按", Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 8, 0) };
        var btnCopy = new Button { Content = "复制属性", Style = (Style)FindResource("Btn") };
        btnTap.Click += (_, _) => RunAndroidAction($"点击 {src.ShortClass}", () => _android.Tap(n));
        btnLong.Click += (_, _) => RunAndroidAction($"长按 {src.ShortClass}", () => _android.LongPress(n));
        btnCopy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_android.Describe(src));
                AppendLog("属性已复制到剪贴板。");
            }
            catch (Exception ex) { AppendLog("复制失败：" + ex.Message); }
        };
        buttons.Children.Add(btnTap);
        buttons.Children.Add(btnLong);
        buttons.Children.Add(btnCopy);
        AddRow(act, "运行", buttons);

        var btnProps = new Button
        {
            Content = "改属性（写回布局 XML）…",
            Style = (Style)FindResource("AccentBtn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 2),
        };
        btnProps.IsEnabled = !string.IsNullOrEmpty(n.ObjectName) && _android.HasLayoutIndex;
        btnProps.Click += (_, _) =>
        {
            _android.ShowPropsDialog(Window.GetWindow(this) ?? this, n.ObjectName);

            // 回写会改变 XML 内容，行号可能整体位移。重建一次索引（未改动文件走缓存，
            // 只重解析刚改的那一个），否则下一次「改属性」会按旧行号写错位置。
            if (_android.BuildIndex(out string indexAfterEdit)) AppendLog(indexAfterEdit);
            else AppendLog("布局索引重建失败：" + indexAfterEdit);

            // 改属性可能触发"重新构建 + 安装"，设备上的界面已经变了：
            // 自动重抓一次（带上当前节点 id 以保留选中），截图与标注一起跟上。
            if (_android.IsConnected)
            {
                AppendLog("属性窗口已关闭，自动重抓界面…");
                ReloadAndroidTree(n.Id);
            }
        };
        AddRow(act, "", btnProps);
        if (!btnProps.IsEnabled)
            AddRow(act, "说明", string.IsNullOrEmpty(n.ObjectName)
                ? "没有 resource-id，无法回写。"
                : "先建布局索引，才知道这个控件定义在哪个 XML 里。");

        var note = NewCollapsibleGroup("说明");
        AddRow(note, "能改什么",
            "只能改布局 XML 里声明的属性（text / textSize / textColor…），"
            + "改完需要「重新构建并安装」才生效。代码里 setText / setTextSize 设的值会覆盖 XML。");
        AddRow(note, "看不到什么",
            "无障碍树没有字号、颜色、padding——这是 uiautomator 的信息边界，不是 QScope 没做。");
    }

    private static string AndroidStatusText(AndroidUiNode n)
    {
        var flags = new List<string>();
        if (n.Clickable) flags.Add("可点");
        if (!n.Enabled) flags.Add("禁用");
        if (n.Checked) flags.Add("已勾选");
        if (n.Selected) flags.Add("已选中");
        if (n.Scrollable) flags.Add("可滚动");
        if (n.Password) flags.Add("密码框");
        return flags.Count > 0 ? string.Join(" · ", flags) : "普通";
    }

    /// <summary>
    /// 跑一条安卓设备操作（adb 调用在后台线程），完成后重抓树与截图。
    /// 重抓是为了让用户立刻看到"点完之后界面变成什么样"，也让属性面板跟上新状态。
    /// </summary>
    private void RunAndroidAction(string what, Func<(bool Ok, string Message)> action)
    {
        if (!_android.IsConnected) { AppendLog("还没有连接设备。"); return; }
        string? keepId = _selected?.Id;
        AppendLog($"{what}…");
        _ = Task.Run(() =>
        {
            var (ok, message) = action();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                AppendLog(message);
                if (ok) ReloadAndroidTree(keepId);
            }));
        });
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
        // 安卓真机节点：只读展示 + 「改属性（写回 XML）」入口
        if (n.IsAndroidNode)
        {
            RenderAndroidProps(n);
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
            if (n.Internal == true) AddRow(g, "备注", "框架内部顶层窗口（非用户代码创建）");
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
        if (n.BgEditable)
            AddColorEditable(look, "背景色", string.IsNullOrEmpty(n.Bg) ? "#1B1B1F" : n.Bg!, "bg", n.Id);

        // 圆角：走 QSS border-radius（与颜色/字号同一条注入通道，回写进源码 setStyleSheet）
        if (n.RadiusEditable)
            AddRow(look, "圆角", MakeNumericEditor(n.Radius, "radius", n.Id, min: 0, max: 500, step: 1, width: 80));

        // 悬浮态（QSS :hover 伪状态）：有文字的控件才给（按钮/标签类最有意义）
        if (hasText && n.HoverEditable)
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
        }

        // WPF 专用样式：Qt 走 QSS，不看这一段；属性都是 Control/Border 真有的，不做假象
        if (n.StyleEditable)
        {
            var wpfStyle = NewGroup("WPF 样式（回车实时改）");
            if (n.Padding != null)
                AddRow(wpfStyle, "内边距", MakeEditor(n.Padding, "padding", n.Id));
            if (n.BorderThickness != null)
                AddRow(wpfStyle, "边框粗细", MakeEditor(n.BorderThickness, "borderThickness", n.Id));
            if (n.BorderBrush != null)
                AddColorEditable(wpfStyle, "边框颜色", string.IsNullOrEmpty(n.BorderBrush) ? "#000000" : n.BorderBrush, "borderBrush", n.Id);
            if (n.ShadowColor != null)
            {
                AddRow(wpfStyle, "阴影", MakeStyleCheck("启用", n.HasShadow, "shadow", n.Id));
                AddColorEditable(wpfStyle, "阴影颜色", string.IsNullOrEmpty(n.ShadowColor) ? "#80000000" : n.ShadowColor, "shadowColor", n.Id);
                AddRow(wpfStyle, "阴影模糊", MakeEditor(n.ShadowBlur ?? "10", "shadowBlur", n.Id));
                AddRow(wpfStyle, "阴影深度", MakeEditor(n.ShadowDepth ?? "4", "shadowDepth", n.Id));
            }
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
            _editorKeys[box] = EditorKeys.Of("styleSheet");   // 面板重建后恢复焦点/光标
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
            bool isWpfProject = _current?.Kind == "wpf";
            AddRow(src, "创建位置", isWpfProject
                ? "未找到（控件没有 x:Name，或由模板/代码创建）"
                : "无（Qt 内部创建，非用户代码）");
        }

        // 说明：告诉用户面板为什么长这样（段落按元素类型组织）
        // 低频：讲解性文字，看一遍就够，折叠起来
        var note = NewCollapsibleGroup("说明");
        AddRow(note, "元素类别", ElementProfile.CategoryLabel(ElementProfile.Dominant(facts))
            + "（段落按元素类型组织：没文字语义的控件不再摆改不动的文本框）");
        bool wpfMode = _current?.Kind == "wpf";
        AddRow(note, "修改方式", wpfMode
            ? "属性改动实时生效；点「保存修改」时写回 XAML。改错了可以 Ctrl+Z 单步撤销。"
            : "数值类属性回车实时改；文字停顿 300ms 或回车即提交；"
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
        _editorKeys[tb] = EditorKeys.Of(prop);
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
        _editorKeys[tb] = EditorKeys.Of(prop, segmentIndex);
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
        _editorKeys[tb] = EditorKeys.Of("richText");   // 面板重建后恢复焦点/光标（内容由失焦时落地）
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
        _editorKeys[tb] = EditorKeys.Of(prop);

        void Step(double delta)
        {
            if (_rendering) return;
            // 与网页侧 MakeNum 共用同一份步进语义（见 NumericStep）
            string v = NumericStep.Next(tb.Text, delta, min, max);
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
}
