// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;
using QScope.Arch.Wpf;
using QScope.Sdk;

namespace WpfAcceptance;

/// <summary>
/// WPF 通用验收：不针对某个夹具的具体控件名，只验证「任意 WPF 工程都能跑通」这条底线。
///
/// 为什么不复用 WpfSmoke：那套 79 项是 wpf_demo 专用深度冒烟，里面写死了 TxtTitle /
/// BtnPrimary / 甚至 SrcLine==16 之类的具体位置。换一个真实工程（wpf_app）跑，前 6 项过了
/// 第 7 项就 IndexOutOfRange——它测的是「控件类型覆盖」，不是「接入能力」。
///
/// 这里只断言与工程无关的性质：能起来、能读树、树规模合理、命名密度正常、能定位到 xaml、
/// 能改一个属性并回显、能正常关闭。任何真实 WPF 工程都应该满足。
/// </summary>
internal static class Program
{
    private static int _pass;
    private static int _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        string fixture = args.Length > 0
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "tests", "fixtures", "wpf_app"));

        if (!Directory.Exists(fixture))
        {
            Console.WriteLine("找不到 fixture：" + fixture);
            return 2;
        }

        Console.WriteLine("---- WPF 通用验收 ----");
        Console.WriteLine($"       工程：{fixture}");

        string entryName = Directory.GetFiles(fixture, "*.csproj").FirstOrDefault() is { } projPath
            ? Path.GetFileName(projPath)
            : "WpfDemo.csproj";

        using var session = new WpfProbeSession();
        var first = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnTree += snap => first.TrySetResult(snap);

        var ctx = new ProbeLaunchContext
        {
            WorkDir = fixture,
            Entry = entryName,
            DataDir = Path.Combine(Path.GetTempPath(), "qscope-wpfacceptance"),
        };

        bool started = session.Start(ctx);
        Check("启动成功", started);
        if (!started) return Finish();

        var snap = first.Task.Wait(TimeSpan.FromSeconds(20)) ? first.Task.Result : null;
        Check("收到树快照", snap != null);
        if (snap == null) return Finish();

        var nodes = new List<UiNode>();
        void Walk(UiNode n)
        {
            nodes.Add(n);
            foreach (var c in n.Children ?? new()) Walk(c);
        }
        foreach (var w in snap.Windows ?? new()) Walk(w);

        Check("至少一个窗口", (snap.Windows?.Count ?? 0) >= 1, $"count={snap.Windows?.Count}");
        Check("节点规模像真实工程（>=20）", nodes.Count >= 20, $"count={nodes.Count}");

        var named = nodes.Where(n => !string.IsNullOrWhiteSpace(n.ObjectName)).ToList();
        Check("具名节点占比 >= 10%", nodes.Count > 0 && named.Count * 10 >= nodes.Count,
            $"具名 {named.Count} / 共 {nodes.Count}");

        Check("每个节点都有类型名", nodes.All(n => !string.IsNullOrWhiteSpace(n.Cls)),
            string.Join(",", nodes.Where(n => string.IsNullOrWhiteSpace(n.Cls)).Take(3).Select(n => n.Id)));

        var located = nodes.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n.SrcPath) && n.SrcPath.Contains(".xaml:", StringComparison.Ordinal));
        Check("至少一个节点定位到 xaml 源码", located != null, located?.SrcPath ?? "没有任何节点带 SrcPath");

        // ---- 控件能力矩阵：每个控件类型都试一遍 text / enabled / fontSize ----
        // 只断言与工程无关的字段（Name / Enabled / Font.Size），不写死控件名。
        Console.WriteLine();
        Console.WriteLine($"---- 控件能力矩阵（{named.Count} 个具名节点）----");
        var groups = named.GroupBy(n => n.Cls).OrderBy(g => g.Key).ToList();
        int echoCount = 0, noEchoCount = 0, rejected = 0;

        foreach (var grp in groups)
        {
            var target = grp.First();
            if (string.IsNullOrWhiteSpace(target.Id)) continue;
            string raw = target.Id[1..];

            foreach (var prop in new[] { "text", "enabled", "fontSize" })
            {
                if (prop == "text" && string.IsNullOrWhiteSpace(target.Name)) continue;

                string expect = prop switch { "text" => "矩阵改写", "enabled" => "false", _ => "33" };
                session.SendCommand($"SET:{raw}:{prop}:{expect}");

                bool ok = WaitUntil(() =>
                {
                    var tree = SendAndWait(session, "TREE");
                    if (tree == null) return false;
                    var flat = new List<UiNode>();
                    void W2(UiNode n) { flat.Add(n); foreach (var c in n.Children ?? new()) W2(c); }
                    foreach (var w in tree.Windows ?? new()) W2(w);
                    var hit = flat.FirstOrDefault(n => n.Id == target.Id);
                    if (hit == null) return false;
                    return prop switch
                    {
                        "text" => hit.Name == "矩阵改写",
                        "enabled" => !hit.Enabled,
                        _ => hit.Font?.Size == 33,
                    };
                }, 4_000);

                if (ok) { echoCount++; Console.WriteLine($"  [+OK] {grp.Key}.{target.ObjectName}.{prop} 回显"); }
                else
                {
                    // 容器的 text/fontSize 改不动是**预期**：ToolBarTray / UniformGrid 这类
                    // 根本没有 Text / FontSize，探针实际改的是只读的 x:Name 标识，改完自然不回显。
                    // 树里区分不出"控件无此属性"和"改了没生效"，所以这里只统计、不判失败，
                    // 改由「回显项数」这条覆盖度断言兜底。
                    noEchoCount++;
                    Console.WriteLine($"  [--] {grp.Key}.{target.ObjectName}.{prop} 无此属性/未回显");
                }

                // 还原
                string restore = prop switch { "text" => target.Name, "enabled" => "true", _ => (target.Font?.Size ?? 12).ToString() };
                session.SendCommand($"SET:{raw}:{prop}:{restore}");
                Thread.Sleep(120);
            }
        }

        Console.WriteLine($"       矩阵：{groups.Count} 类控件，回显 {echoCount} 项，无此属性 {noEchoCount} 项");
        // 覆盖度阈值：19 类控件里至少要有 30 项真回显，低于这个数说明探针大面积失效。
        Check("控件能力矩阵覆盖足够（回显 >= 30 项）", echoCount >= 30,
            $"回显 {echoCount} 项，无此属性 {noEchoCount} 项");
        _ = rejected;

        session.Stop();
        Check("停止后会话不再运行", !session.IsRunning);

        return Finish();
    }

    private static TreeSnapshot? SendAndWait(WpfProbeSession session, string cmd)
    {
        TreeSnapshot? got = null;
        var done = new ManualResetEventSlim(false);
        void OnTree(TreeSnapshot s) { got = s; done.Set(); }
        session.OnTree += OnTree;
        try
        {
            session.SendCommand(cmd);
            done.Wait(TimeSpan.FromSeconds(8));
            return got;
        }
        finally
        {
            session.OnTree -= OnTree;
        }
    }

    private static bool WaitUntil(Func<bool> cond, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (cond()) return true;
            Thread.Sleep(120);
        }
        return false;
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"  [{(ok ? "+OK" : "FAIL")}] {name}" + (ok || detail.Length == 0 ? "" : $"：{detail}"));
    }

    private static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine(_fail == 0 ? $"WPFACCEPTANCE PASS（{_pass} 项）" : $"WPFACCEPTANCE FAIL（{_fail} 项失败）");
        return _fail == 0 ? 0 : 1;
    }
}
