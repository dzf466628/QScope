// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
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

    public static void Install()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("QSCOPE_AGENT") != "1") return;
            _sid = Environment.GetEnvironmentVariable("QSCOPE_SESSION") ?? "nosession";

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
        var roots = new List<Node>();
        int wi = 0;
        foreach (Window w in Application.Current.Windows)
        {
            var node = Walk(w, "w" + wi, 0);
            if (node != null) node.WindowTitle = w.Title ?? "";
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

    private static int Count(List<Node> nodes)
        => nodes.Count + nodes.Sum(n => Count(n.Children));

    private static Node? Walk(DependencyObject obj, string id, int depth)
    {
        if (depth > 40) return null;
        if (obj is not FrameworkElement fe) return null;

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
            Visible = fe.IsVisible,
            Enabled = fe.IsEnabled,
            Depth = depth,
        };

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
            }
        }
        catch { /* 未布局/不在树上 */ }

        if (string.IsNullOrEmpty(node.Name))
            node.Name = fe.Name;

        int count = VisualTreeHelper.GetChildrenCount(fe);
        for (int i = 0; i < count; i++)
        {
            AddChild(node, VisualTreeHelper.GetChild(fe, i), id + "_" + i, depth + 1);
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
        ContentControl cc when cc.Content is string s => s,
        HeaderedContentControl hc when hc.Header is string hs => hs,
        _ => "",
    };

    /// <summary>宿主通过 %TEMP%\QSCOPE_wpf_cmd_&lt;sid&gt;.txt 下发命令（M1 只支持 TREE）。</summary>
    private static void StartCommandPoller()
    {
        string file = Path.Combine(Path.GetTempPath(), "QSCOPE_wpf_cmd_" + _sid + ".txt");
        string last = "";
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (!File.Exists(file)) return;
                string cmd = File.ReadAllText(file).Trim();
                if (cmd == last) return;
                last = cmd;
                if (cmd.Equals("TREE", StringComparison.OrdinalIgnoreCase))
                    DumpTree();
            }
            catch (Exception ex) { Log("cmd failed: " + ex.Message); }
        };
        timer.Start();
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
        public bool Visible { get; set; }
        public bool Enabled { get; set; }
        public string WindowTitle { get; set; } = "";
        public int Depth { get; set; }
        public List<Node> Children { get; set; } = new();
    }
}
