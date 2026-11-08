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

        // 改一个具名节点的字号，再看树里有没有回显。选第一层里第一个带 id 的节点，
        // 不针对具体控件名。
        var target = nodes.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.ObjectName));
        if (target != null)
        {
            string raw = target.Id[1..];
            session.SendCommand($"SET:{raw}:fontSize:37");
            bool echoed = WaitUntil(() =>
            {
                var tree = SendAndWait(session, "TREE");
                if (tree == null) return false;
                var flat = new List<UiNode>();
                void W(UiNode n) { flat.Add(n); foreach (var c in n.Children ?? new()) W(c); }
                foreach (var w in tree.Windows ?? new()) W(w);
                return flat.Any(n => n.Id == target.Id && n.Font?.Size == 37);
            }, 10_000);
            Check($"改字号回显（{target.ObjectName}）", echoed, "树里没等到 fontSize=37");
        }
        else
        {
            Check("改字号回显", false, "没有可用的具名节点");
        }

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
