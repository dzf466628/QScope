// QScope 全功能离屏检查：不显示任何窗口，把每个界面渲染成图片并断言关键值。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QScope.Host;

internal static class Ctx
{
    // 输出目录以前写死成 C:/Users/Administrator/...，换一台机器（或换个账户跑）
    // 直接 UnauthorizedAccessException，整个离屏检查还没开始就退出。
    // 现在按当前用户的临时目录拼，另留环境变量给 CI / 沙箱指路。
    public static readonly string OutDir =
        Environment.GetEnvironmentVariable("QSCOPE_UISMOKE_OUT") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Path.GetTempPath(), "qscope-uismoke-shots");
    public static MainWindow Win;
    public static Panel Props;
    public static MethodInfo RenderQt;
    public static MethodInfo RenderWeb;
    public static object Web;

    static int _pass, _fail;
    static readonly List<string> Fails = new();
    static readonly List<string> Shots = new();

    public static void Init()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Directory.CreateDirectory(OutDir);

        var app = new App();
        app.InitializeComponent();          // 只加载样式资源，不 Run → 不抢单实例锁
        Win = new MainWindow();             // 只构造，不 Show

        Props = (Panel)Field(Win, "PropsPanel");
        Web = Field(Win, "_web");
        RenderQt = typeof(MainWindow).GetMethod("RenderPropsCore", BindingFlags.NonPublic | BindingFlags.Instance);
        RenderWeb = Web.GetType().GetMethod("RenderPropsCore", BindingFlags.NonPublic | BindingFlags.Instance);
    }

    public static object Field(object obj, string name)
    {
        var f = obj.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
        if (f == null) throw new InvalidOperationException("找不到字段 " + name);
        return f.GetValue(obj);
    }

    /// <summary>渲染 PyQt 属性面板。</summary>
    public static Panel Qt(string name, object node)
    {
        Props.Children.Clear();
        RenderQt.Invoke(Win, new[] { node });
        Render(Props, 620, name);
        Measure.Panel(Props, name);
        return Props;
    }

    /// <summary>渲染网页属性面板。</summary>
    public static Panel WebPanel(string name, object node)
    {
        Props.Children.Clear();
        RenderWeb.Invoke(Web, new[] { node });
        Render(Props, 620, name);
        Measure.Panel(Props, name);
        return Props;
    }

    /// <summary>渲染任意元素（整窗 / 弹窗内容 / 子树）。</summary>
    public static void Element(string name, FrameworkElement el, double width, bool measureHeight = true,
        double fixedHeight = 0)
    {
        if (fixedHeight > 0)
        {
            el.Measure(new Size(width, fixedHeight));
            el.Arrange(new Rect(0, 0, width, fixedHeight));
            el.UpdateLayout();
            Save(el, (int)Math.Ceiling(width), (int)Math.Ceiling(fixedHeight), name);
            return;
        }
        Render(el, width, name, measureHeight);
    }

    /// <summary>整窗内容按给定尺寸布局后渲染（不 Show 窗口）。</summary>
    public static void WindowShot(string name, Window w, int width, int height)
    {
        var content = (FrameworkElement)w.Content;
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
        Save(content, width, height, name);
    }

    static void Render(FrameworkElement el, double width, string name, bool measureHeight = true)
    {
        if (el is Panel p) p.Background ??= new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        el.Measure(new Size(width, measureHeight ? double.PositiveInfinity : el.Height));
        double h = el.DesiredSize.Height;
        if (double.IsInfinity(h) || h < 1) h = 600;
        el.Arrange(new Rect(0, 0, width, h));
        el.UpdateLayout();
        Save(el, (int)Math.Ceiling(width), (int)Math.Ceiling(h), name);
    }

    static void Save(Visual visual, int w, int h, string name)
    {
        var bmp = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        string path = Path.Combine(OutDir, name + ".png");
        using (var fs = File.Create(path)) enc.Save(fs);
        Shots.Add(name);
        Console.WriteLine($"SHOT|{name}|{w}x{h}");
    }

    public static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; Console.WriteLine($"CHECK|OK|{name}"); }
        else
        {
            _fail++; Fails.Add(name + (string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            Console.WriteLine($"CHECK|FAIL|{name}|{detail}");
        }
    }

    // ---- 面板内元素查询 ----
    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T hit) yield return hit;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in All<T>(VisualTreeHelper.GetChild(root, i))) yield return c;
    }

    public static bool HasText(DependencyObject root, string text)
        => All<TextBlock>(root).Any(t => (t.Text ?? "").Contains(text, StringComparison.Ordinal));

    public static bool HasLabel(DependencyObject root, string label)
        => All<TextBlock>(root).Any(t => (t.Text ?? "").Trim() == label);

    public static int Count<T>(DependencyObject root) where T : DependencyObject => All<T>(root).Count();

    /// <summary>分组标题是 GroupBox.Header（字符串或 TextBlock），不是普通 TextBlock。</summary>
    public static bool HasGroup(DependencyObject root, string text)
        => All<GroupBox>(root).Any(g => HeaderText(g).Contains(text, StringComparison.Ordinal));

    /// <summary>分组标题可能是字符串、TextBlock，或（可折叠段）一个 ToggleButton。</summary>
    public static string HeaderText(GroupBox g) => g.Header switch
    {
        string s => s,
        TextBlock tb => tb.Text ?? "",
        ContentControl cc => cc.Content as string ?? "",
        _ => g.Name ?? "",
    };

    public static string Dump()
        => $"通过 {_pass} 项，失败 {_fail} 项" + (_fail > 0 ? "；失败：" + string.Join(" / ", Fails) : "")
           + $"\n截图 {Shots.Count} 张 → {OutDir}";
}
