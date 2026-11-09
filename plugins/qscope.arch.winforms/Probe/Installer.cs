// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// WinForms 探针：DOTNET_STARTUP_HOOKS 注入后按 QSCOPE_WINFORMS_PROBE 加载。
/// 与 WPF 探针同一文件协议（前缀 winforms）：树快照 QSCOPE_winforms_tree_{sid}.json、
/// 命令 QSCOPE_winforms_cmd_{sid}.txt、日志 QSCOPE_winforms_log_{sid}.txt。
/// 支持的命令：TREE / UNDO / SET|id|prop|value（Text/BackColor/ForeColor/Enabled/Visible）。
/// 高亮/拾取/缩略图是 WPF 特化，WinForms 第一版不做（未知命令静默忽略）。
/// </summary>
public static class Installer
{
    private static string _sid = "nosession";
    private static long _lastCmdSeq;
    private static readonly Dictionary<string, WeakReference<Control>> _nodes = new();
    private static readonly List<Action> _undo = new();
    private static readonly Dictionary<string, string> _orig = new();
    private static readonly Dictionary<string, DiffEntry> _diff = new();

    public static void Install()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("QSCOPE_AGENT") != "1") return;
            _sid = Environment.GetEnvironmentVariable("QSCOPE_SESSION") ?? "nosession";

            // 关键：启动钩子阶段**绝不创建任何 WinForms 对象**——demo 的
            // ApplicationConfiguration.Initialize() 里 SetCompatibleTextRenderingDefault
            // 要求它必须是第一个 IWin32Window，探针抢建 Timer 会让目标程序启动即崩。
            // 后台线程轮询等窗体出现，全部 UI 操作经 Form.Invoke 切回 UI 线程。
            new Thread(() =>
            {
                try
                {
                    Form main = null;
                    for (int i = 0; i < 100; i++)
                    {
                        main = Application.OpenForms.OfType<Form>().FirstOrDefault();
                        if (main != null) break;
                        Thread.Sleep(100);
                    }
                    if (main == null) { Log("no form appeared in 10s"); return; }
                    Log("main form ready: " + main.Name);
                    main.Invoke(() => { DumpTree(); StartCommandPoller(main); });
                }
                catch (Exception ex) { Log("install failed: " + ex); }
            }) { IsBackground = true }.Start();
        }
        catch (Exception ex) { Log("install failed: " + ex); }
    }

    private static void Log(string msg)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_log_" + _sid + ".txt"),
                DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
        }
        catch { /* 日志失败不影响目标 */ }
    }

    private static void DumpTree()
    {
        _nodes.Clear();
        var roots = new List<Node>();
        int wi = 0;
        foreach (Form f in Application.OpenForms.OfType<Form>().ToList())
        {
            var node = Walk(f, "w" + wi, 0);
            if (node != null)
            {
                node.WindowTitle = f.Text ?? "";
                roots.Add(node);
            }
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
        string path = Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_tree_" + _sid + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        Log("tree written nodes=" + Count(roots));
    }

    private static int Count(List<Node> nodes) => nodes.Count + nodes.Sum(n => Count(n.Children));

    private static Node Walk(Control ctl, string id, int depth)
    {
        if (depth > 40 || ctl == null) return null;
        var node = new Node
        {
            Id = id,
            Cls = ctl.GetType().Name,
            ObjectName = ctl.Name ?? "",
            Name = ctl.AccessibleName ?? "",
            Text = ctl.Text ?? "",
            X = ctl.Location.X, Y = ctl.Location.Y,
            W = ctl.Width, H = ctl.Height,
            ScreenX = ctl.PointToScreen(Point.Empty).X,
            ScreenY = ctl.PointToScreen(Point.Empty).Y,
            Visible = ctl.Visible,
            Enabled = ctl.Enabled,
            Depth = depth,
            Role = RoleOf(ctl),
            Fg = Hex(ctl.ForeColor),
            Bg = Hex(ctl.BackColor),
            BgEditable = true,
        };
        if (ctl is CheckBox cb) node.Checked = cb.Checked;
        if (ctl is TextBox tb) node.Value = 0;
        _nodes[id] = new WeakReference<Control>(ctl);
        node.Children = new List<Node>();
        foreach (Control child in ctl.Controls)
        {
            var cn = Walk(child, id + "_" + node.Children.Count, depth + 1);
            if (cn != null) node.Children.Add(cn);
        }
        return node;
    }

    private static string RoleOf(Control c) => c switch
    {
        Button => "button",
        CheckBox or RadioButton => "toggle",
        TextBox => "input",
        Label => "label",
        Panel or GroupBox or TableLayoutPanel or FlowLayoutPanel => "container",
        _ => "control",
    };

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static void StartCommandPoller(Form main)
    {
        // 命令轮询也在后台线程；命令的执行（DumpTree/Apply）经 main.Invoke 切 UI 线程
        string file = Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_cmd_" + _sid + ".txt");
        new Thread(() =>
        {
            // 窗口对账：WinForms 没有 WPF 那种窗口级事件可挂，只能在轮询里按
            // 「窗口句柄 + 标题长度 + 直接子控件数」做指纹。变化就重抓一次，
            // 保证运行中弹出的对话框「出现即入树」，而不是等用户按 F5。
            long lastSignature = FormSignature();
            DateTime lastScan = DateTime.UtcNow;
            while (true)
            {
                try
                {
                    if (main.IsDisposed || !main.IsHandleCreated) return;
                    if (File.Exists(file))
                    {
                        foreach (string line in File.ReadAllLines(file))
                        {
                            int bar = line.IndexOf('|');
                            if (bar <= 0) continue;
                            if (!long.TryParse(line[..bar], out long seq)) continue;
                            if (seq <= _lastCmdSeq) continue;
                            _lastCmdSeq = seq;
                            var payload = line[(bar + 1)..].Trim();
                            main.Invoke(() =>
                            {
                                try { HandleCommand(payload); }
                                catch (Exception ex) { Log("cmd failed: " + ex.Message); }
                            });
                        }
                    }

                    if ((DateTime.UtcNow - lastScan).TotalSeconds >= 2)
                    {
                        lastScan = DateTime.UtcNow;
                        long sig = FormSignature();
                        if (sig != lastSignature)
                        {
                            lastSignature = sig;
                            main.Invoke(() => { try { DumpTree(); } catch (Exception ex) { Log("reconcile failed: " + ex.Message); } });
                        }
                    }
                }
                catch { /* 文件占用/窗口销毁：退出或下一轮 */ }
                Thread.Sleep(150);
            }
        }) { IsBackground = true }.Start();
    }

    /// <summary>当前窗口集合的轻量指纹（句柄 / 标题长度 / 直接子控件数）。</summary>
    private static long FormSignature()
    {
        long hash = 17;
        try
        {
            foreach (Form f in Application.OpenForms)
            {
                hash = hash * 31 + f.Handle.ToInt64();
                hash = hash * 31 + (f.Text?.Length ?? 0);
                hash = hash * 31 + f.Controls.Count;
            }
        }
        catch { /* 枚举期间有窗口销毁：本轮指纹不准，下轮会补 */ }
        return hash;
    }

    private static void HandleCommand(string cmd)
    {
        if (cmd.Equals("TREE", StringComparison.OrdinalIgnoreCase)) { DumpTree(); return; }
        if (cmd.Equals("UNDO", StringComparison.OrdinalIgnoreCase)) { Undo(); DumpTree(); return; }
        if (cmd.Equals("CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            _undo.Clear();
            _orig.Clear();
            _diff.Clear();
            try { File.Delete(DiffPath()); } catch { }
            DumpTree();
            return;
        }
        if (cmd.StartsWith("SET|", StringComparison.Ordinal))
        {
            var parts = cmd.Split('|', 4);
            if (parts.Length == 4 && _nodes.TryGetValue(parts[1], out var wr) && wr.TryGetTarget(out var ctl))
            {
                string err = Apply(parts[1], ctl, parts[2], parts[3]);
                if (err.Length > 0) Log("set rejected: " + err);
            }
            DumpTree();
            return;
        }
        // PICK/SELECT/THUMB/HOVERAT 是 WPF 特化：WinForms 第一版静默忽略
    }

    private static string Apply(string id, Control ctl, string prop, string value)
    {
        prop = prop.ToLowerInvariant();
        string key = id + "." + prop;
        if (!_orig.ContainsKey(key))
        {
            _orig[key] = prop switch
            {
                "text" => ctl.Text ?? "",
                "backcolor" => Hex(ctl.BackColor),
                "forecolor" => Hex(ctl.ForeColor),
                "enabled" => ctl.Enabled.ToString(),
                "visible" => ctl.Visible.ToString(),
                _ => "",
            };
        }
        switch (prop)
        {
            case "text":
                ctl.Text = value;
                break;
            case "backcolor":
                if (!TryParseColor(value, out var bg)) return "bad color: " + value;
                ctl.BackColor = bg;
                break;
            case "forecolor":
                if (!TryParseColor(value, out var fg)) return "bad color: " + value;
                ctl.ForeColor = fg;
                break;
            case "enabled":
                ctl.Enabled = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                break;
            case "visible":
                ctl.Visible = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                break;
            default:
                return "unsupported prop: " + prop;
        }
        _diff[id + "|" + prop] = new DiffEntry
        {
            Id = id,
            Prop = prop,
            Old = _orig.TryGetValue(key, out var oldVal) ? oldVal : "",
            New = value,
        };
        WriteDiff();
        _undo.Add(() =>
        {
            if (!_orig.TryGetValue(key, out var old)) return;
            switch (prop)
            {
                case "text": ctl.Text = old; break;
                case "backcolor": if (TryParseColor(old, out var b)) ctl.BackColor = b; break;
                case "forecolor": if (TryParseColor(old, out var f)) ctl.ForeColor = f; break;
                case "enabled": ctl.Enabled = old == "True"; break;
                case "visible": ctl.Visible = old == "True"; break;
            }
        });
        Log($"set {id}.{prop} = {value}");
        return "";
    }

    private static void Undo()
    {
        for (int i = _undo.Count - 1; i >= 0; i--)
        {
            try { _undo[i](); } catch { }
        }
        _undo.Clear();
        _orig.Clear();
    }

    private static bool TryParseColor(string s, out Color color)
    {
        color = Color.White;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        try
        {
            if (s.StartsWith("#") && (s.Length == 7 || s.Length == 9))
            {
                color = Color.FromArgb(
                    Convert.ToInt32(s.Substring(1, 2), 16),
                    Convert.ToInt32(s.Substring(3, 2), 16),
                    Convert.ToInt32(s.Substring(5, 2), 16));
                return true;
            }
            var named = Color.FromName(s);
            if (named.IsKnownColor) { color = named; return true; }
        }
        catch { }
        return false;
    }

    private static string DiffPath()
        => Path.Combine(Path.GetTempPath(), "QSCOPE_winforms_diff_" + _sid + ".json");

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
        public List<Node> Children { get; set; } = new();
    }
}
