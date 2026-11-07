// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace QScope.Arch.Wpf.Probe;

/// <summary>
/// WPF 进程内探针（M1：只做读树 + 落盘，验证注入与树枚举）。
/// 由启动钩子反射调用 <see cref="Install"/>；所有异常都必须吞掉，不能影响被测程序。
/// </summary>
public static class Installer
{
    private static string _sid = "nosession";
    private static int _ticks;
    /// x:Name → (相对路径, 绝对路径, 行号)；启动时扫一遍工程里的 .xaml
    private static readonly Dictionary<string, (string Rel, string Abs, int Line)> _srcIndex = new(StringComparer.Ordinal);

    /// 节点 id → 控件弱引用；每次出树重建。弱引用保证目标关闭后不吊住控件。
    private static readonly Dictionary<string, WeakReference<FrameworkElement>> _nodes = new();
    /// 最近的 SET 撤销动作（栈顶=最近一次），上限 50 条。
    private static readonly List<Action> _undo = new();
    /// 宿主撤销用：同一个 (id, prop) 只记第一次改动前的值（UNSET 时还原）
    private static readonly Dictionary<string, string> _orig = new();
    /// 尚未写回源码的改动（id|prop → 原值/新值）；PATCH_ALL 时由此生成 XAML 补丁
    private static readonly Dictionary<string, DiffEntry> _diff = new();
    /// 控件 → 节点 id（拾取时从命中元素往上找）；每次出树重建
    private static readonly Dictionary<FrameworkElement, string> _byElement = new(ReferenceEqualityComparer.Instance);
    private static bool _picking;
    private static bool _pickHandlerReady;
    private static Adorner? _pickAdorner;
    // 与 Qt 架构统一：选中 #FF3296、悬停 #3B82F6，1.5px 虚线
    private static readonly Color SelectHighlight = Color.FromRgb(0xFF, 0x32, 0x96);
    private static readonly Color HoverHighlight = Color.FromRgb(0x3B, 0x82, 0xF6);
    private static FrameworkElement? _hoverElement;
    private static FrameworkElement? _selectedElement;   // 树选中的元素：非拾取状态也画红框
    /// 下划线/删除线状态（框架没有统一的“文本装饰”抽象，TextBlock 才有 TextDecorations）
    private static readonly Dictionary<FrameworkElement, (bool U, bool S)> _deco = new();
    /// TextBlock 没有 Background：运行时用一层 Border 包住它（不改 Name/x:Name，树 id 也不变）
    private static readonly Dictionary<FrameworkElement, Border> _bgWraps = new();
    /// Button 圆角：受控小模板（保留背景/边框/内边距，加圆角与状态透明度）
    private static readonly Dictionary<FrameworkElement, double> _btnRadius = new();
    private static readonly Dictionary<FrameworkElement, ControlTemplate?> _btnOrigTemplate = new();
    /// 阴影：记录原始 Effect，关闭时恢复（不影响控件原有特效）
    private static readonly Dictionary<FrameworkElement, Effect?> _origEffect = new();
    private const string BgWrapTag = "qscope-bg-wrap";
    /// 悬浮态：进入时记下原色，离开恢复（WPF 没有 QSS :hover，改不了 Style 就用事件模拟）
    private static readonly Dictionary<FrameworkElement, HoverState> _hover = new();

    public static void Install()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("QSCOPE_AGENT") != "1") return;
            _sid = Environment.GetEnvironmentVariable("QSCOPE_SESSION") ?? "nosession";
            BuildSourceIndex(Environment.GetEnvironmentVariable("QSCOPE_WORKDIR") ?? "");

            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = TimeSpan.FromMilliseconds(100),
            };
            timer.Tick += (_, _) =>
            {
                _ticks++;
                if (Application.Current == null || Application.Current.Windows.Count == 0)
                {
                    if (_ticks > 100) timer.Stop();   // 最长等 10 秒
                    return;
                }
                timer.Stop();
                try { DumpTree(); }
                catch (Exception ex) { Log("dump failed: " + ex); }
                StartCommandPoller();
            };
            timer.Start();
        }
        catch (Exception ex)
        {
            Log("install failed: " + ex);
        }
    }

    private static void DumpTree()
    {
        _nodes.Clear();
        _byElement.Clear();
        var roots = new List<Node>();
        int wi = 0;
        foreach (Window w in Application.Current.Windows)
        {
            var node = Walk(w, "w" + wi, 0);
            if (node != null)
            {
                node.WindowTitle = w.Title ?? "";
                node.WindowOpacity = w.Opacity;
            }
            if (node != null) roots.Add(node);
            wi++;
        }

        var payload = new
        {
            session = _sid,
            pid = Environment.ProcessId,
            runtime = Environment.Version.ToString(),
            nodeCount = Count(roots),
            roots,
        };
        string path = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_tree_" + _sid + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        Log("tree written: " + path + " nodes=" + Count(roots));
    }

    /// <summary>扫工程里的 .xaml，建 x:Name → 文件:行号 索引（启动一次）。</summary>
    private static void BuildSourceIndex(string workdir)
    {
        if (string.IsNullOrEmpty(workdir) || !Directory.Exists(workdir)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(workdir, "*.xaml", SearchOption.AllDirectories))
            {
                string lower = file.Replace('\\', '/').ToLowerInvariant();
                if (lower.Contains("/bin/") || lower.Contains("/obj/")) continue;
                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }
                foreach (System.Text.RegularExpressions.Match m in
                         System.Text.RegularExpressions.Regex.Matches(text, "x:Name\\s*=\\s*\"([^\"]+)\""))
                {
                    string name = m.Groups[1].Value;
                    if (_srcIndex.ContainsKey(name)) continue;
                    int line = 1;
                    for (int i = 0; i < m.Index; i++) if (text[i] == '\n') line++;
                    _srcIndex[name] = (Path.GetRelativePath(workdir, file), file, line);
                }
            }
            Log("source index: " + _srcIndex.Count + " names");
        }
        catch (Exception ex) { Log("source index failed: " + ex.Message); }
    }

    private static int Count(List<Node> nodes)
        => nodes.Count + nodes.Sum(n => Count(n.Children));

    private static Node? Walk(DependencyObject obj, string id, int depth)
    {
        if (depth > 40) return null;
        if (obj is not FrameworkElement fe) return null;

        // 自己加的背景包装层：透明穿过，不占 id 段，TextBlock 的 id/名字都不变
        if (fe is Border { Tag: BgWrapTag } wrap && wrap.Child is FrameworkElement inner)
            return Walk(inner, id, depth);

        // 视觉树里的纯基础设施，不是用户写的控件
        string cls = fe.GetType().Name;
        if (cls is "TextBoxView" or "AdornerLayer" or "ScrollContentPresenter" or "DrawingVisual")
            return null;

        var node = new Node
        {
            Id = id,
            Cls = cls,
            ObjectName = fe.Name ?? "",
            Name = AutomationProperties.GetName(fe) ?? "",
            Text = TextOf(fe),
            Role = RoleOf(fe),
            Masked = fe is PasswordBox,
            Fg = BrushHex(ForegroundOf(fe)),
            Bg = BrushHex(BackgroundOf(fe)),
            BgEditable = fe is TextBlock tbEd
                ? (tbEd.Parent is Panel || tbEd.Parent is Border)   // 只有能包 Border 的父级才给背景编辑
                : BackgroundOf(fe) != null,
            Checked = fe is System.Windows.Controls.Primitives.ToggleButton tb ? tb.IsChecked : null,
            Value = fe is RangeBase rb ? rb.Value : null,
            Radius = fe is Border brd ? brd.CornerRadius.TopLeft.ToString("0.###")
                : fe is Button btnR && _btnRadius.TryGetValue(btnR, out var rv) ? rv.ToString("0.###") : "",
            StyleEditable = fe is Control or Border or TextBlock,
            HasShadow = fe.Effect is DropShadowEffect,
            ShadowColor = fe.Effect is DropShadowEffect se ? ColorHex(se.Color) : "#80000000",
            ShadowBlur = fe.Effect is DropShadowEffect sb ? sb.BlurRadius.ToString("0.#") : "10",
            ShadowDepth = fe.Effect is DropShadowEffect sd ? sd.ShadowDepth.ToString("0.#") : "4",
            Padding = fe is Control cp ? ThicknessText(cp.Padding) : fe is Border bp ? ThicknessText(bp.Padding) : null,
            BorderBrush = BrushHex(fe is Control cb ? cb.BorderBrush : fe is Border bb ? bb.BorderBrush : null),
            BorderThickness = fe is Control ct ? ThicknessText(ct.BorderThickness) : fe is Border bt ? ThicknessText(bt.BorderThickness) : null,
            InLayout = fe.Parent is Panel,
            Visible = fe.IsVisible,
            Enabled = fe.IsEnabled,
            Depth = depth,
            Font = FontOf(fe),
        };
        _nodes[id] = new WeakReference<FrameworkElement>(fe);
        _byElement[fe] = id;

        try
        {
            var win = Window.GetWindow(fe) ?? fe as Window;
            if (win != null)
            {
                var p = fe.TransformToAncestor(win).Transform(new Point(0, 0));
                node.X = (int)p.X;
                node.Y = (int)p.Y;
                node.W = (int)fe.ActualWidth;
                node.H = (int)fe.ActualHeight;
                var screen = fe.PointToScreen(new Point(0, 0));
                node.ScreenX = (int)screen.X;
                node.ScreenY = (int)screen.Y;
            }
        }
        catch { /* 未布局/不在树上 */ }

        if (string.IsNullOrEmpty(node.Name))
            node.Name = fe.Name ?? "";

        int count = VisualTreeHelper.GetChildrenCount(fe);
        for (int i = 0; i < count; i++)
        {
            AddChild(node, VisualTreeHelper.GetChild(fe, i), id + "_" + i, depth + 1);
        }
        // 有 x:Name 且能在工程 XAML 里找到 → 带出“文件:行号”；未命名控件留空由宿主解释
        if (!string.IsNullOrEmpty(fe.Name) && _srcIndex.TryGetValue(fe.Name, out var src))
        {
            node.SrcFile = src.Rel;
            node.SrcPath = src.Abs + ":" + src.Line;
            node.SrcLine = src.Line;
        }
        return node;
    }

    /// <summary>
    /// 模板生成的元素（TemplatedParent 非空）不建节点，但把它的子元素透传到当前节点：
    /// 窗口/Button 的模板会把用户内容包在 Border/ContentPresenter 里，整棵跳过会连内容一起丢；
    /// 只跳包装层，既保持「只列用户写的控件」，又不会把 Button 拆成模板碎片。
    /// </summary>
    private static void AddChild(Node parent, DependencyObject child, string id, int depth)
    {
        if (child is FrameworkElement cfe && cfe.TemplatedParent != null)
        {
            int n = VisualTreeHelper.GetChildrenCount(child);
            for (int i = 0; i < n; i++)
                AddChild(parent, VisualTreeHelper.GetChild(child, i), id + "t" + i, depth);
            return;
        }

        var childNode = Walk(child, id, depth);
        if (childNode != null) parent.Children.Add(childNode);
    }

    private static string TextOf(FrameworkElement fe) => fe switch
    {
        TextBlock tb => tb.Text ?? "",
        TextBox tx => tx.Text ?? "",
        PasswordBox => "********",
        ContentControl cc when cc.Content is TextBlock it => it.Text,
        ContentControl cc when cc.Content is string s => s,
        HeaderedContentControl hc when hc.Header is string hs => hs,
        _ => "",
    };

    /// <summary>
    /// 命令队列：一行一条（`序号|命令`）。会话只追加不覆盖，探针按序号递增消费；
    /// 150ms 轮询间隔内连发多条 SET 也不会丢（覆盖写会只剩最后一条）。
    /// </summary>
    private static long _lastCmdSeq;

    private static void StartCommandPoller()
    {
        string file = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_cmd_" + _sid + ".txt");
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        timer.Tick += (_, _) =>
        {
            string[] lines;
            try
            {
                if (!File.Exists(file)) return;
                lines = File.ReadAllLines(file);
            }
            catch { return; }   // 会话正在追加，下一拍再读

            foreach (string line in lines)
            {
                int bar = line.IndexOf('|');
                if (bar <= 0) continue;
                if (!long.TryParse(line[..bar], out long seq)) continue;
                if (seq <= _lastCmdSeq) continue;
                _lastCmdSeq = seq;
                try { HandleCommand(line[(bar + 1)..].Trim()); }
                catch (Exception ex) { Log("cmd failed: " + ex.Message); }
            }
        };
        timer.Start();
    }

    private static void HandleCommand(string cmd)
    {
        if (cmd.Equals("TREE", StringComparison.OrdinalIgnoreCase)) { DumpTree(); return; }
        if (cmd.Equals("UNDO", StringComparison.OrdinalIgnoreCase)) { Undo(); DumpTree(); return; }
        if (cmd.StartsWith("SET|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 4);
            Log("set: " + (parts.Length == 4 ? parts[1] + "." + parts[2] : cmd));
            if (parts.Length == 4 && _nodes.TryGetValue(parts[1], out var wr) && wr.TryGetTarget(out var fe))
            {
                string err = Apply(parts[1], fe, parts[2], parts[3]);
                if (err.Length > 0) Log("set rejected: " + err);
            }
            DumpTree();
            return;
        }
        if (cmd.Equals("PICK_ON", StringComparison.OrdinalIgnoreCase))
        {
            EnsurePickHandler();
            _picking = true;
            try { Mouse.OverrideCursor = Cursors.Cross; } catch { }
            Log("pick on");
            return;
        }
        if (cmd.Equals("PICK_OFF", StringComparison.OrdinalIgnoreCase))
        {
            _picking = false;
            _hoverElement = null;
            try { Mouse.OverrideCursor = null; } catch { }
            if (_selectedElement != null && IsAlive(_selectedElement)) ShowAdorner(_selectedElement, SelectHighlight);
            else RemoveAdorner();
            Log("pick off");
            return;
        }
        if (cmd.StartsWith("SELECT|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 3);
            if (parts.Length == 3 && _nodes.TryGetValue(parts[1], out var wr) && wr.TryGetTarget(out var fe))
            {
                _selectedElement = fe;
                RenderElement(fe, parts[2]);
                Log(ShowAdorner(fe, SelectHighlight)
                    ? $"select-highlight: {parts[1]} #FF3296"
                    : "select-highlight-skip: " + parts[1]);
            }
            return;
        }
        if (cmd.StartsWith("THUMB|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 3);
            if (parts.Length >= 2) CaptureThumb(parts[1]);
            return;
        }
        if (cmd.StartsWith("HOVERAT|", StringComparison.Ordinal))
        {
            var hp = cmd.Split('|', 3);
            if (hp.Length == 3 && int.TryParse(hp[1], out int hx) && int.TryParse(hp[2], out int hy))
            {
                var fe = FindAt(hx, hy);
                if (fe != null)
                {
                    ApplyHover(fe, true);
                    ShowAdorner(fe, HoverHighlight);
                    Log("hover-highlight: " + (_byElement.TryGetValue(fe, out var hid) ? hid : "?") + " #3B82F6");
                }
                DumpTree();
            }
            return;
        }
        if (cmd.Equals("HOVER_OFF", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var fe in _hover.Keys.ToList()) ApplyHover(fe, false);
            DumpTree();
            return;
        }
        if (cmd.StartsWith("PICKAT|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 3);
            if (parts.Length == 3 && int.TryParse(parts[1], out int px) && int.TryParse(parts[2], out int py))
                PickAt(px, py);
            return;
        }
        if (cmd.Equals("CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            _undo.Clear();
            _orig.Clear();
            _diff.Clear();
            _picking = false;
            _hoverElement = null;
            _selectedElement = null;
            try { Mouse.OverrideCursor = null; } catch { }
            RemoveAdorner();
            try { File.Delete(DiffPath()); } catch { }
            DumpTree();   // 让宿主立刻拿到“未保存归零”的新树
            return;
        }
        if (cmd.StartsWith("UNSET|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 3);
            if (parts.Length == 3 && _nodes.TryGetValue(parts[1], out var wr) && wr.TryGetTarget(out var fe))
            {
                string key = parts[1] + "|" + parts[2];
                if (_orig.TryGetValue(key, out string? old))
                {
                    Apply(parts[1], fe, parts[2], old, record: false);
                    _orig.Remove(key);
                    _diff.Remove(key);
                    WriteDiff();
                }
            }
            DumpTree();
        }
    }

    /// <summary>属性名 → 对应的 DependencyProperty（用于检测绑定覆盖）。</summary>
    private static DependencyProperty? DpFor(FrameworkElement fe, string prop) => prop switch
    {
        "text" => fe switch
        {
            Window => Window.TitleProperty,          // Window 也是 ContentControl，必须先匹配
            TextBlock => TextBlock.TextProperty,
            TextBox => TextBox.TextProperty,
            HeaderedContentControl => HeaderedContentControl.ContentProperty,
            ContentControl => ContentControl.ContentProperty,
            _ => null,
        },
        "windowTitle" => Window.TitleProperty,
        "fg" => fe is TextBlock ? TextBlock.ForegroundProperty : Control.ForegroundProperty,
        "bg" => fe switch
        {
            TextBlock => null,
            Border => Border.BackgroundProperty,
            Panel => Panel.BackgroundProperty,
            Control => Control.BackgroundProperty,
            _ => null,
        },
        "fontSize" => fe is TextBlock ? TextBlock.FontSizeProperty : Control.FontSizeProperty,
        "fontFamily" => fe is TextBlock ? TextBlock.FontFamilyProperty : Control.FontFamilyProperty,
        "bold" => fe is TextBlock ? TextBlock.FontWeightProperty : Control.FontWeightProperty,
        "italic" => fe is TextBlock ? TextBlock.FontStyleProperty : Control.FontStyleProperty,
        "toolTip" => FrameworkElement.ToolTipProperty,
        "opacity" => UIElement.OpacityProperty,
        "visible" => UIElement.VisibilityProperty,
        "enabled" => UIElement.IsEnabledProperty,
        "width" => FrameworkElement.WidthProperty,
        "height" => FrameworkElement.HeightProperty,
        "padding" => fe is Border ? Border.PaddingProperty : Control.PaddingProperty,
        "borderBrush" => fe is Border ? Border.BorderBrushProperty : Control.BorderBrushProperty,
        "borderThickness" => fe is Border ? Border.BorderThicknessProperty : Control.BorderThicknessProperty,
        _ => null,
    };

    /// <summary>同时写探针日志与 stdout：会话会把它转成宿主底部日志，用户能看见。</summary>
    private static void Notice(string msg)
    {
        Log("notice: " + msg);
        // WinExe 的 Console.Out 在重定向下不可靠，改用会话轮询的 notice 文件
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_notice_" + _sid + ".txt"),
                msg.Replace('\n', ' ') + "\n");
        }
        catch { }
    }

    private const string ButtonTemplateBody = @"<ControlTemplate TargetType=""Button""
        xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
  <Border x:Name=""bd""
          Background=""{TemplateBinding Background}""
          BorderBrush=""{TemplateBinding BorderBrush}""
          BorderThickness=""{TemplateBinding BorderThickness}""
          Padding=""{TemplateBinding Padding}""
          CornerRadius=""__R__""
          SnapsToDevicePixels=""True"">
    <ContentPresenter HorizontalAlignment=""{TemplateBinding HorizontalContentAlignment}""
                      VerticalAlignment=""{TemplateBinding VerticalContentAlignment}""
                      RecognizesAccessKey=""True""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.92""/>
    </Trigger>
    <Trigger Property=""IsPressed"" Value=""True"">
      <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.82""/>
    </Trigger>
    <Trigger Property=""IsEnabled"" Value=""False"">
      <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.5""/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

    private static DropShadowEffect EnsureShadow(FrameworkElement fe)
    {
        if (fe.Effect is DropShadowEffect existing) return existing;
        if (!_origEffect.ContainsKey(fe)) _origEffect[fe] = fe.Effect;
        var eff = new DropShadowEffect
        {
            Color = Color.FromArgb(0x80, 0, 0, 0),
            BlurRadius = 10,
            ShadowDepth = 4,
            Direction = 270,
            Opacity = 1,
        };
        fe.Effect = eff;
        return eff;
    }

    private static string ColorHex(Color c)
        => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void ApplyButtonRadius(Button btn, double radius)
    {
        if (!_btnOrigTemplate.ContainsKey(btn)) _btnOrigTemplate[btn] = btn.Template;
        string xaml = ButtonTemplateBody.Replace("__R__", radius.ToString("0.###"));
        btn.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
    }

    private static void RestoreButtonTemplate(Button btn)
    {
        if (_btnOrigTemplate.TryGetValue(btn, out var original))
        {
            btn.Template = original;
            _btnOrigTemplate.Remove(btn);
        }
        _btnRadius.Remove(btn);
    }

    private static Border? BackgroundHost(TextBlock tb)
    {
        if (_bgWraps.TryGetValue(tb, out var wrap) && wrap.Child == tb) return wrap;
        if (tb.Parent is Border parent && parent.Child == tb) return parent;   // XAML 里已经包好的 Border
        return null;
    }

    private static Border? EnsureBackgroundHost(TextBlock tb)
    {
        var existing = BackgroundHost(tb);
        if (existing != null) return existing;
        if (tb.Parent is not Panel panel) return null;

        int index = panel.Children.IndexOf(tb);
        if (index < 0) return null;

        var border = new Border
        {
            Tag = BgWrapTag,
            SnapsToDevicePixels = true,
            Width = tb.Width,
            Height = tb.Height,
            MinWidth = tb.MinWidth,
            MinHeight = tb.MinHeight,
            MaxWidth = tb.MaxWidth,
            MaxHeight = tb.MaxHeight,
            Margin = tb.Margin,
            HorizontalAlignment = tb.HorizontalAlignment,
            VerticalAlignment = tb.VerticalAlignment,
            Padding = new Thickness(0),
        };

        // 迁移布局附加属性，避免包一层后掉到 (0,0)
        Grid.SetRow(border, Grid.GetRow(tb));
        Grid.SetColumn(border, Grid.GetColumn(tb));
        Grid.SetRowSpan(border, Grid.GetRowSpan(tb));
        Grid.SetColumnSpan(border, Grid.GetColumnSpan(tb));
        Canvas.SetLeft(border, Canvas.GetLeft(tb));
        Canvas.SetTop(border, Canvas.GetTop(tb));
        DockPanel.SetDock(border, DockPanel.GetDock(tb));
        Panel.SetZIndex(border, Panel.GetZIndex(tb));

        tb.Width = double.NaN; tb.Height = double.NaN;
        tb.MinWidth = 0; tb.MinHeight = 0;
        tb.MaxWidth = double.PositiveInfinity; tb.MaxHeight = double.PositiveInfinity;
        tb.Margin = new Thickness(0);
        tb.HorizontalAlignment = HorizontalAlignment.Stretch;
        tb.VerticalAlignment = VerticalAlignment.Stretch;

        panel.Children.RemoveAt(index);
        border.Child = tb;
        panel.Children.Insert(index, border);
        _bgWraps[tb] = border;
        Log("bg-wrap: " + (tb.Name ?? ""));
        return border;
    }

    private static string ThicknessText(Thickness t)
        => $"{t.Left:0.###},{t.Top:0.###},{t.Right:0.###},{t.Bottom:0.###}";

    private static bool TryThickness(string text, out Thickness t)
    {
        t = default;
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        try
        {
            if (parts.Length == 1 && double.TryParse(parts[0], out double a)) { t = new Thickness(a); return true; }
            if (parts.Length == 2 && double.TryParse(parts[0], out double h) && double.TryParse(parts[1], out double v))
            { t = new Thickness(h, v, h, v); return true; }
            if (parts.Length == 4
                && double.TryParse(parts[0], out double l) && double.TryParse(parts[1], out double tp)
                && double.TryParse(parts[2], out double r) && double.TryParse(parts[3], out double b))
            { t = new Thickness(l, tp, r, b); return true; }
        }
        catch { }
        return false;
    }

    private static Brush? ForegroundOf(FrameworkElement fe) => fe switch
    {
        TextBlock t => t.Foreground,
        Control c => c.Foreground,
        _ => null,
    };

    private static Brush? BackgroundOf(FrameworkElement fe)
    {
        if (fe is TextBlock tb)
        {
            var host = BackgroundHost(tb);
            if (host != null) return host.Background;
        }
        return fe switch
    {
        Window w => w.Background,
        Border b => b.Background,
        Panel p => p.Background,
        Control c => c.Background,
        _ => null,
    };
    }

    private static string BrushHex(Brush? brush)
    {
        if (brush is not SolidColorBrush s) return "";
        var c = s.Color;
        return c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private static bool TrySetBrush(FrameworkElement fe, string value, bool foreground)
    {
        try
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(value)!;
            if (foreground)
            {
                switch (fe)
                {
                    case TextBlock t: t.Foreground = brush; return true;
                    case Control c: c.Foreground = brush; return true;
                    default: return false;
                }
            }
            switch (fe)
            {
                case Window w: w.Background = brush; return true;
                case Border b: b.Background = brush; return true;
                case Panel p: p.Background = brush; return true;
                case Control c: c.Background = brush; return true;
                default: return false;
            }
        }
        catch { return false; }
    }

    private static string RoleOf(FrameworkElement fe) => fe switch
    {
        Window => "Window",
        TextBlock => "Label",
        TextBox => "Input",
        PasswordBox => "Input",
        Button => "Button",
        CheckBox => "CheckBox",
        RadioButton => "Radio",
        ComboBox => "ComboBox",
        Slider => "Slider",
        ProgressBar => "Progress",
        ListBox or ListView or DataGrid => "ListTable",
        _ => "",
    };

    private static FontDto? FontOf(FrameworkElement fe)
    {
        FontFamily? family = fe switch
        {
            Control c => c.FontFamily,
            TextBlock t => t.FontFamily,
            _ => null,
        };
        if (family == null) return null;

        double size = fe switch { Control c => c.FontSize, TextBlock t => t.FontSize, _ => 12 };
        bool bold = fe switch { Control c => c.FontWeight.ToOpenTypeWeight() >= 600, TextBlock t => t.FontWeight.ToOpenTypeWeight() >= 600, _ => false };
        bool italic = fe switch { Control c => c.FontStyle != FontStyles.Normal, TextBlock t => t.FontStyle != FontStyles.Normal, _ => false };
        var deco = DecoTextBlock(fe, create: false);
        bool underline = deco?.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true;
        bool strike = deco?.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true;
        return new FontDto
        {
            Family = family.Source, Size = (int)Math.Round(size),
            Bold = bold, Italic = italic, Underline = underline, Strikeout = strike,
        };
    }

    /// <summary>应用一个属性改动；返回空串表示成功，否则是拒绝原因。</summary>
    private static string Apply(string id, FrameworkElement fe, string prop, string value, bool record = true)
    {
        // 绑定属性：本地值会覆盖绑定。必须让用户看见，否则“运行一段时间又变回去”无法解释。
        var dp = DpFor(fe, prop);
        if (dp != null && BindingOperations.GetBindingExpression(fe, dp) != null)
            Notice($"“{prop}”原本由绑定驱动，已用本地值覆盖；保存源码后绑定仍在，重新运行会恢复绑定值");

        string? old = record ? ReadProp(fe, prop) : null;
        string key = id + "|" + prop;
        // 首次改动也要进撤销栈：旧值为 null 记成 ""，UNSET 时空串 = 清除该效果
        if (record && !_orig.ContainsKey(key)) _orig[key] = old ?? "";
        try
        {
            // 撤销到“从未改过”：清除效果，而不是把空串当合法值写入
            if (value.Length == 0)
            {
                if (prop is "hoverFg" or "hoverBg" && _hover.TryGetValue(fe, out var hs))
                {
                    if (prop == "hoverFg") hs.Fg = ""; else hs.Bg = "";
                    return "";
                }
                if (prop is "shadow" or "shadowColor" or "shadowBlur" or "shadowDepth")
                {
                    if (_origEffect.TryGetValue(fe, out var origEff)) { fe.Effect = origEff; _origEffect.Remove(fe); }
                    else fe.Effect = null;
                    return "";
                }
                if (prop == "radius" && fe is Button rb) { RestoreButtonTemplate(rb); return ""; }
            }
            switch (prop)
            {
                case "text":
                    if (fe is Window w) { w.Title = value; }
                    else if (fe is TextBlock tb) { tb.Text = value; }
                    else if (fe is TextBox tx) { tx.Text = value; }
                    else if (fe is PasswordBox pb) { pb.Password = value; }
                    else if (fe is ContentControl cc)
                    {
                        if (cc.Content is TextBlock inner) inner.Text = value;
                        else cc.Content = value;
                    }
                    else if (fe is HeaderedContentControl hc) { hc.Header = value; }
                    else return "该控件不支持改文本";
                    break;
                case "windowTitle":
                    if (fe is Window w2) w2.Title = value; else return "不是窗口";
                    break;
                case "toolTip":
                    fe.ToolTip = value;
                    break;
                case "fg":
                    if (!TrySetBrush(fe, value, foreground: true)) return "前景色只支持支持文字的控件";
                    break;
                case "hoverFg":
                case "hoverBg":
                    EnsureHover(fe);
                    if (prop == "hoverFg") _hover[fe].Fg = value;
                    else _hover[fe].Bg = value;
                    if (fe.IsMouseOver) ApplyHover(fe, true);
                    break;
                case "bg" when string.IsNullOrEmpty(value):
                    if (fe is TextBlock tbg0)
                    {
                        var host0 = BackgroundHost(tbg0);
                        if (host0 != null) host0.Background = null;
                    }
                    else if (fe is Border bd0) bd0.Background = null;
                    else if (fe is Panel pn0) pn0.Background = null;
                    else if (fe is Control ct0) ct0.Background = null;
                    else if (fe is Window wd0) wd0.Background = null;
                    break;
                case "bg":
                    if (fe is TextBlock tbg)
                    {
                        var host = EnsureBackgroundHost(tbg);
                        if (host == null) return "这个 TextBlock 的父级不支持包 Border";
                        try
                        {
                            host.Background = (Brush)new BrushConverter().ConvertFromString(value)!;
                            Log("bg-set: " + value + " -> " + BrushHex(host.Background));
                        }
                        catch { return "背景色格式无效"; }
                        break;
                    }
                    if (!TrySetBrush(fe, value, foreground: false)) return "该控件没有背景色";
                    break;
                case "x":
                    if (fe is Window wx && double.TryParse(value, out var xv)) wx.Left = xv; else return "X 只支持窗口";
                    break;
                case "y":
                    if (fe is Window wy && double.TryParse(value, out var yv)) wy.Top = yv; else return "Y 只支持窗口";
                    break;
                case "w":
                    if (double.TryParse(value, out var wv)) fe.Width = wv; else return "宽度需要数字";
                    break;
                case "h":
                    if (double.TryParse(value, out var hv)) fe.Height = hv; else return "高度需要数字";
                    break;
                case "windowOpacity":
                    if (fe is Window wo && double.TryParse(value, out var ov)) wo.Opacity = Math.Clamp(ov, 0, 1);
                    else return "窗口透明度需要 0~1";
                    break;
                case "checked":
                    if (fe is System.Windows.Controls.Primitives.ToggleButton tk) tk.IsChecked = value is "1" or "true";
                    else return "该控件没有勾选状态";
                    break;
                case "radius":
                    if (fe is Border bd && double.TryParse(value, out var rv))
                        bd.CornerRadius = new CornerRadius(rv);
                    else if (fe is Button btn && double.TryParse(value, out var br))
                    {
                        if (br <= 0) RestoreButtonTemplate(btn);
                        else ApplyButtonRadius(btn, br);
                        _btnRadius[btn] = br;
                    }
                    else return "圆角支持 Border / Button";
                    break;
                case "shadow":
                    if (value is "1" or "true") EnsureShadow(fe);
                    else
                    {
                        if (_origEffect.TryGetValue(fe, out var origEff)) { fe.Effect = origEff; _origEffect.Remove(fe); }
                        else fe.Effect = null;
                    }
                    break;
                case "shadowColor":
                    try
                    {
                        var eff = EnsureShadow(fe);
                        eff.Color = (Color)ColorConverter.ConvertFromString(value)!;
                    }
                    catch { return "阴影颜色格式无效"; }
                    break;
                case "shadowBlur":
                    if (double.TryParse(value, out var blur)) EnsureShadow(fe).BlurRadius = Math.Clamp(blur, 0, 100);
                    else return "阴影模糊需要数字";
                    break;
                case "shadowDepth":
                    if (double.TryParse(value, out var dep)) EnsureShadow(fe).ShadowDepth = Math.Clamp(dep, 0, 50);
                    else return "阴影深度需要数字";
                    break;
                case "padding":
                    if (TryThickness(value, out var pad))
                    {
                        if (fe is Control pc) pc.Padding = pad;
                        else if (fe is Border pb) pb.Padding = pad;
                        else return "该控件没有内边距";
                    }
                    else return "内边距格式：1 或 左,上,右,下";
                    break;
                case "borderBrush":
                    try
                    {
                        var bb = (Brush)new BrushConverter().ConvertFromString(value)!;
                        if (fe is Control bc) bc.BorderBrush = bb;
                        else if (fe is Border bb2) bb2.BorderBrush = bb;
                        else return "该控件没有边框";
                    }
                    catch { return "边框颜色格式无效"; }
                    break;
                case "borderThickness":
                    if (TryThickness(value, out var bt))
                    {
                        if (fe is Control tc) tc.BorderThickness = bt;
                        else if (fe is Border tb) tb.BorderThickness = bt;
                        else return "该控件没有边框";
                    }
                    else return "边框粗细格式：1 或 左,上,右,下";
                    break;
                case "opacity":
                    if (fe is UIElement uie && double.TryParse(value, out var op)) uie.Opacity = Math.Clamp(op, 0, 1);
                    else return "透明度需要 0~1 的数字";
                    break;
                case "visible":
                    fe.Visibility = value is "1" or "true" ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "enabled":
                    fe.IsEnabled = value is "1" or "true";
                    break;
                case "fontSize":
                    if (fe is Control c1 && double.TryParse(value, out var fs)) c1.FontSize = fs;
                    else if (fe is TextBlock t1 && double.TryParse(value, out var fs2)) t1.FontSize = fs2;
                    else return "字号需要一个数字";
                    break;
                case "fontFamily":
                    if (fe is Control c2) c2.FontFamily = new FontFamily(value);
                    else if (fe is TextBlock t2) t2.FontFamily = new FontFamily(value);
                    else return "该控件没有字体";
                    break;
                case "bold":
                    SetWeight(fe, value is "1" or "true");
                    break;
                case "italic":
                    SetItalic(fe, value is "1" or "true");
                    break;
                case "underline":
                case "strikeout":
                {
                    var cur = _deco.TryGetValue(fe, out var d) ? d : default;
                    bool on = value is "1" or "true";
                    _deco[fe] = prop == "underline" ? (on, cur.S) : (cur.U, on);
                    if (!ApplyDecorations(fe)) return "该控件没有可装饰的文字";
                    break;
                }
                case "value":
                    if (fe is RangeBase rb && double.TryParse(value, out var v)) rb.Value = v;
                    else return "该控件没有数值";
                    break;
                case "width":
                case "height":
                case "minWidth":
                case "minHeight":
                case "maxWidth":
                case "maxHeight":
                    if (!double.TryParse(value, out var dv)) return "尺寸需要一个数字";
                    switch (prop)
                    {
                        case "width": fe.Width = dv; break;
                        case "height": fe.Height = dv; break;
                        case "minWidth": fe.MinWidth = dv; break;
                        case "minHeight": fe.MinHeight = dv; break;
                        case "maxWidth": fe.MaxWidth = dv; break;
                        case "maxHeight": fe.MaxHeight = dv; break;
                    }
                    break;
                default:
                    return "WPF 探针暂不支持属性 " + prop;
            }
            if (record && old != null)
            {
                _diff[id + "|" + prop] = new DiffEntry
                {
                    Id = id,
                    Prop = prop,
                    Old = _orig.TryGetValue(id + "|" + prop, out var keepOld) ? keepOld : old,
                    New = value,
                };
                WriteDiff();
                _undo.Add(() => Apply(id, fe, prop, old, false));
                if (_undo.Count > 50) _undo.RemoveAt(0);
            }
            return "";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>读取属性当前值（撤销用）；暂不支持的属性返回 null（不记录撤销）。</summary>
    private static string? ReadProp(FrameworkElement fe, string prop)
    {
        try
        {
            switch (prop)
            {
                case "text":
                    return fe switch
                    {
                        Window w => w.Title,
                        TextBlock tb => tb.Text,
                        TextBox tx => tx.Text,
                        PasswordBox pb => pb.Password,
                        HeaderedContentControl hc => hc.Header as string,
                        ContentControl cc => cc.Content is TextBlock it ? it.Text : cc.Content as string,
                        _ => null,
                    };
                case "windowTitle": return fe is Window w2 ? w2.Title : null;
                case "toolTip": return fe.ToolTip as string;
                case "fg": return BrushHex(ForegroundOf(fe));
                case "hoverFg": return _hover.TryGetValue(fe, out var hf) ? hf.Fg : null;
                case "hoverBg": return _hover.TryGetValue(fe, out var hb) ? hb.Bg : null;
                case "bg":
                    if (fe is TextBlock) return BrushHex(BackgroundOf(fe)) ?? "";   // 首次改背景也要有“空旧值”，否则撤销栈记不到
                    return BrushHex(BackgroundOf(fe));
                case "x": return fe is Window wx ? wx.Left.ToString("0.###") : null;
                case "y": return fe is Window wy ? wy.Top.ToString("0.###") : null;
                case "w": return fe.Width.ToString("0.###");
                case "h": return fe.Height.ToString("0.###");
                case "windowOpacity": return (fe as Window)?.Opacity.ToString("0.###");
                case "checked": return fe is System.Windows.Controls.Primitives.ToggleButton tc
                    ? (tc.IsChecked == true ? "1" : "0") : null;
                case "radius":
                    if (fe is Border br) return br.CornerRadius.TopLeft.ToString("0.###");
                    if (fe is Button btn) return _btnRadius.TryGetValue(btn, out var r) ? r.ToString("0.###") : "0";
                    return null;
                case "padding": return fe is Control cp ? ThicknessText(cp.Padding) : fe is Border bp ? ThicknessText(bp.Padding) : null;
                case "shadow": return fe.Effect is DropShadowEffect ? "1" : "0";
                case "shadowColor": return fe.Effect is DropShadowEffect sc ? ColorHex(sc.Color) : null;
                case "shadowBlur": return fe.Effect is DropShadowEffect sbl ? sbl.BlurRadius.ToString("0.#") : null;
                case "shadowDepth": return fe.Effect is DropShadowEffect sdp ? sdp.ShadowDepth.ToString("0.#") : null;
                case "borderBrush": return BrushHex(fe is Control cb ? cb.BorderBrush : fe is Border bb ? bb.BorderBrush : null);
                case "borderThickness": return fe is Control ct ? ThicknessText(ct.BorderThickness) : fe is Border bt ? ThicknessText(bt.BorderThickness) : null;
                case "opacity": return (fe as UIElement)?.Opacity.ToString("0.###");
                case "visible": return fe.Visibility == Visibility.Visible ? "1" : "0";
                case "enabled": return fe.IsEnabled ? "1" : "0";
                case "fontSize":
                    double? fsz = fe switch { Control c => c.FontSize, TextBlock t => t.FontSize, _ => null };
                    return fsz?.ToString("0.###");
                case "fontFamily":
                    return fe switch { Control c => c.FontFamily.Source, TextBlock t => t.FontFamily.Source, _ => null };
                case "bold":
                    return fe switch
                    {
                        Control c => c.FontWeight.ToOpenTypeWeight() >= 600 ? "1" : "0",
                        TextBlock t => t.FontWeight.ToOpenTypeWeight() >= 600 ? "1" : "0",
                        _ => null,
                    };
                case "italic":
                    return fe switch
                    {
                        Control c => c.FontStyle != FontStyles.Normal ? "1" : "0",
                        TextBlock t => t.FontStyle != FontStyles.Normal ? "1" : "0",
                        _ => null,
                    };
                case "underline":
                {
                    var tb2 = DecoTextBlock(fe, create: false);
                    return tb2?.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true ? "1" : "0";
                }
                case "strikeout":
                {
                    var tb2 = DecoTextBlock(fe, create: false);
                    return tb2?.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true ? "1" : "0";
                }
                case "value": return (fe as RangeBase)?.Value.ToString("0.###");
                case "width": return fe.Width.ToString("0.###");
                case "height": return fe.Height.ToString("0.###");
                case "minWidth": return fe.MinWidth.ToString("0.###");
                case "minHeight": return fe.MinHeight.ToString("0.###");
                case "maxWidth": return fe.MaxWidth.ToString("0.###");
                case "maxHeight": return fe.MaxHeight.ToString("0.###");
                default: return null;
            }
        }
        catch { return null; }
    }

    private static void SetWeight(FrameworkElement fe, bool bold)
    {
        if (fe is Control c) c.FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
        else if (fe is TextBlock t) t.FontWeight = bold ? FontWeights.Bold : FontWeights.Normal;
    }

    private static void SetItalic(FrameworkElement fe, bool italic)
    {
        if (fe is Control c) c.FontStyle = italic ? FontStyles.Italic : FontStyles.Normal;
        else if (fe is TextBlock t) t.FontStyle = italic ? FontStyles.Italic : FontStyles.Normal;
    }

    // ---------------- 缩略图 / 拾取 ----------------

    private static void CaptureThumb(string path)
    {
        try
        {
            Window? win = Application.Current.Windows.Cast<Window>().FirstOrDefault(w => w.IsActive)
                ?? Application.Current.Windows.Cast<Window>().FirstOrDefault();
            if (win == null) { Log("thumb: no window"); return; }
            win.UpdateLayout();   // 刚显示/刚改过布局时直接 Render 可能得到空白图
            RenderToPng(win, (int)win.ActualWidth, (int)win.ActualHeight, path);
            Log("thumb: " + path);
        }
        catch (Exception ex) { Log("thumb failed: " + ex.Message); }
    }

    /// <summary>选中控件的预览图：渲染元素本身；尺寸为 0（未布局）时退回窗口。</summary>
    private static void RenderElement(FrameworkElement fe, string path)
    {
        try
        {
            // TextBlock 被包了 Border 时，预览要带背景：渲染外层 Border
            if (fe is TextBlock tb && BackgroundHost(tb) is Border host && host.ActualWidth > 1)
                fe = host;
            int w = (int)Math.Round(fe.ActualWidth);
            int h = (int)Math.Round(fe.ActualHeight);
            if (w < 2 || h < 2)
            {
                var win = Window.GetWindow(fe);
                if (win != null) { RenderToPng(win, (int)win.ActualWidth, (int)win.ActualHeight, path); return; }
                w = 1; h = 1;
            }
            RenderToPng(fe, w, h, path);
            Log("select: " + fe.GetType().Name + " " + w + "x" + h);
        }
        catch (Exception ex) { Log("select failed: " + ex.Message); }
    }

    private static void RenderToPng(Visual visual, int w, int h, string path)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        encoder.Save(fs);
    }

    private static void EnsurePickHandler()
    {
        if (_pickHandlerReady) return;
        _pickHandlerReady = true;
        EventManager.RegisterClassHandler(typeof(UIElement), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler((s, e) =>
            {
                if (!_picking) return;
                var fe = FindNodeOwner(e.OriginalSource as DependencyObject);
                if (fe == null) return;
                e.Handled = true;
                EmitPick(fe);
            }), true);

        // 悬停识别线：拾取模式下鼠标移到哪，红框就跟到哪（不用先点一下）
        EventManager.RegisterClassHandler(typeof(UIElement), Mouse.PreviewMouseMoveEvent,
            new MouseEventHandler((s, e) =>
            {
                if (!_picking) return;
                var fe = FindNodeOwner(e.OriginalSource as DependencyObject);
                if (fe == null || ReferenceEquals(fe, _hoverElement)) return;
                _hoverElement = fe;
                ShowAdorner(fe, HoverHighlight);
            }), true);
    }

    /// <summary>若元素在某个 ContentPresenter 里，返回它的 TemplatedParent（宿主控件）。</summary>
    private static FrameworkElement? ContentHostOf(DependencyObject obj)
    {
        DependencyObject? cur = obj;
        while (cur != null)
        {
            // 注意排除窗口模板的 ContentPresenter：树里所有元素都挂在它下面，
            // 否则点任何文本都会归属到 Window。
            if (cur is ContentPresenter cp
                && cp.TemplatedParent is FrameworkElement host
                && host is not Window
                && _byElement.ContainsKey(host))
                return host;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static FrameworkElement? FindNodeOwner(DependencyObject? obj)
    {
        // 命中自己加的背景包装 Border 时，命中的其实是里面的 TextBlock
        if (obj is Border { Tag: BgWrapTag, Child: FrameworkElement wrapped })
            obj = wrapped;
        while (obj != null && obj is not FrameworkElement fe)
            obj = VisualTreeHelper.GetParent(obj);
        while (obj is FrameworkElement cur)
        {
            if (_byElement.ContainsKey(cur))
            {
                // 命中按钮/勾选框里的文字时，用户想选的是宿主控件，不是模板里的 TextBlock
                var host = ContentHostOf(cur);
                if (host != null && _byElement.ContainsKey(host)) return host;
                return cur;
            }
            obj = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            if (obj == null) break;
            while (obj != null && obj is not FrameworkElement) obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }

    private static void PickAt(int screenX, int screenY)
    {
        try
        {
            foreach (Window win in Application.Current.Windows)
            {
                if (!win.IsVisible) continue;
                var p = win.PointFromScreen(new Point(screenX, screenY));
                if (p.X < 0 || p.Y < 0 || p.X > win.ActualWidth || p.Y > win.ActualHeight) continue;
                var hit = VisualTreeHelper.HitTest(win, p)?.VisualHit;
                var fe = FindNodeOwner(hit);
                if (fe != null) { EmitPick(fe); return; }
            }
            Log("pickat: no hit");
        }
        catch (Exception ex) { Log("pickat failed: " + ex.Message); }
    }

    private static void EmitPick(FrameworkElement fe)
    {
        try
        {
            if (!_byElement.TryGetValue(fe, out string? id)) return;
            _selectedElement = fe;   // 拾取点中的控件 = 选中节点，退出拾取后保留红框
            var payload = new { id, cls = fe.GetType().Name, name = TextOf(fe) };
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_pick_" + _sid + ".json"),
                JsonSerializer.Serialize(payload));
            ShowAdorner(fe, SelectHighlight);
            Log("picked: " + id + " " + payload.cls);
        }
        catch (Exception ex) { Log("pick emit failed: " + ex.Message); }
    }

    private static bool ShowAdorner(FrameworkElement fe, Color color)
    {
        try
        {
            RemoveAdorner();
            var layer = AdornerLayer.GetAdornerLayer(fe);
            if (layer == null) return false;
            _pickAdorner = new PickBox(fe, color);
            layer.Add(_pickAdorner);
            return true;
        }
        catch { return false; }
    }

    /// <summary>找到可装饰的 TextBlock：TextBlock 自身，或 ContentControl 的字符串内容被包成 TextBlock。</summary>
    private static TextBlock? DecoTextBlock(FrameworkElement fe, bool create)
    {
        if (fe is TextBlock t) return t;
        if (fe is ContentControl cc)
        {
            if (cc.Content is TextBlock inner) return inner;
            if (create && cc.Content is string s)
            {
                var tb = new TextBlock { Text = s };   // 字体/前景色从父级继承，无需逐个复制
                cc.Content = tb;
                return tb;
            }
        }
        return null;
    }

    private static bool ApplyDecorations(FrameworkElement fe)
    {
        var tb = DecoTextBlock(fe, create: true);
        if (tb == null) return false;
        var (u, s) = _deco.TryGetValue(fe, out var d) ? d : (false, false);
        var col = new TextDecorationCollection();
        if (u) col.Add(TextDecorations.Underline[0]);
        if (s) col.Add(TextDecorations.Strikethrough[0]);
        tb.TextDecorations = col.Count > 0 ? col : null;
        return true;
    }

    private sealed class HoverState
    {
        public string Fg = "";
        public string Bg = "";
        public Brush? NormalFg;
        public Brush? NormalBg;
        public bool Active;
    }

    private static void EnsureHover(FrameworkElement fe)
    {
        if (_hover.ContainsKey(fe)) return;
        _hover[fe] = new HoverState();
        fe.MouseEnter += (_, _) => ApplyHover(fe, true);
        fe.MouseLeave += (_, _) => ApplyHover(fe, false);
    }

    private static void ApplyHover(FrameworkElement fe, bool on)
    {
        if (!_hover.TryGetValue(fe, out var st)) return;
        if (on)
        {
            if (st.Active) return;
            st.NormalFg = ForegroundOf(fe);
            st.NormalBg = BackgroundOf(fe);
            st.Active = true;
            if (st.Fg.Length > 0) TrySetBrush(fe, st.Fg, foreground: true);
            if (st.Bg.Length > 0) TrySetBrush(fe, st.Bg, foreground: false);
        }
        else
        {
            if (!st.Active) return;
            st.Active = false;
            if (st.NormalFg != null) TrySetBrushBrush(fe, st.NormalFg, foreground: true);
            if (st.NormalBg != null) TrySetBrushBrush(fe, st.NormalBg, foreground: false);
        }
    }

    private static void TrySetBrushBrush(FrameworkElement fe, Brush brush, bool foreground)
    {
        try
        {
            if (foreground)
            {
                if (fe is TextBlock t) { t.Foreground = brush; return; }
                if (fe is Control c) { c.Foreground = brush; return; }
            }
            else
            {
                if (fe is Window w) { w.Background = brush; return; }
                if (fe is Border b) { b.Background = brush; return; }
                if (fe is Panel p) { p.Background = brush; return; }
                if (fe is Control c) { c.Background = brush; return; }
            }
        }
        catch { }
    }

    private static FrameworkElement? FindAt(int screenX, int screenY)
    {
        foreach (Window win in Application.Current.Windows)
        {
            if (!win.IsVisible) continue;
            var p = win.PointFromScreen(new Point(screenX, screenY));
            if (p.X < 0 || p.Y < 0 || p.X > win.ActualWidth || p.Y > win.ActualHeight) continue;
            var hit = VisualTreeHelper.HitTest(win, p)?.VisualHit;
            var fe = FindNodeOwner(hit);
            if (fe != null) return fe;
        }
        return null;
    }

    /// <summary>元素还在可视树上吗（切换节点/关窗口后旧引用会失效）。</summary>
    private static bool IsAlive(FrameworkElement fe)
    {
        try { return fe.IsVisible && PresentationSource.FromVisual(fe) != null; }
        catch { return false; }
    }

    private static void RemoveAdorner()
    {
        try
        {
            if (_pickAdorner == null) return;
            AdornerLayer.GetAdornerLayer(_pickAdorner.AdornedElement)?.Remove(_pickAdorner);
            _pickAdorner = null;
        }
        catch { }
    }

    private sealed class PickBox : Adorner
    {
        private readonly Color _color;
        public PickBox(UIElement adorned, Color color) : base(adorned)
        {
            _color = color;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            // 与 Qt 探针一致：1.5px 虚线，内缩半个线宽避免被裁掉
            var r = new Rect(AdornedElement.RenderSize);
            r.Inflate(-0.75, -0.75);
            var pen = new Pen(new SolidColorBrush(_color), 1.5)
            {
                DashStyle = new DashStyle(new double[] { 4, 3 }, 0),
            };
            dc.DrawRectangle(null, pen, r);
        }
    }

    private static string DiffPath()
        => Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_diff_" + _sid + ".json");

    private static void WriteDiff()
    {
        try
        {
            File.WriteAllText(DiffPath(), JsonSerializer.Serialize(_diff.Values,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log("diff write failed: " + ex.Message); }
    }

    public sealed class DiffEntry
    {
        public string Id { get; set; } = "";
        public string Prop { get; set; } = "";
        public string Old { get; set; } = "";
        public string New { get; set; } = "";
    }

    private static void Undo()
    {
        if (_undo.Count == 0) { Log("undo: empty"); return; }
        int last = _undo.Count - 1;
        try { _undo[last](); } catch (Exception ex) { Log("undo failed: " + ex.Message); }
        _undo.RemoveAt(last);
    }

    private static void Log(string msg)
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_" + _sid + ".log");
            File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
        }
        catch { }
    }

    public sealed class FontDto
    {
        public string Family { get; set; } = "";
        public int Size { get; set; }
        public bool Bold { get; set; }
        public bool Italic { get; set; }
        public bool Underline { get; set; }
        public bool Strikeout { get; set; }
    }

    public sealed class Node
    {
        public string Id { get; set; } = "";
        public string Cls { get; set; } = "";
        public string ObjectName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Text { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        public int ScreenX { get; set; }
        public int ScreenY { get; set; }
        public bool Visible { get; set; }
        public bool Enabled { get; set; }
        public string WindowTitle { get; set; } = "";
        public double WindowOpacity { get; set; } = 1;
        public int Depth { get; set; }
        public string Role { get; set; } = "";
        public string Fg { get; set; } = "";
        public string Bg { get; set; } = "";
        public bool BgEditable { get; set; } = true;
        public bool? Checked { get; set; }
        public double? Value { get; set; }
        public string Radius { get; set; } = "";
        public bool StyleEditable { get; set; }
        public string? Padding { get; set; }
        public string? BorderBrush { get; set; }
        public string? BorderThickness { get; set; }
        public bool HasShadow { get; set; }
        public string ShadowColor { get; set; } = "#80000000";
        public string ShadowBlur { get; set; } = "10";
        public string ShadowDepth { get; set; } = "4";
        public string SrcFile { get; set; } = "";
        public string SrcPath { get; set; } = "";
        public int SrcLine { get; set; }
        public bool Masked { get; set; }
        public bool InLayout { get; set; }
        public FontDto? Font { get; set; }
        public List<Node> Children { get; set; } = new();
    }
}
