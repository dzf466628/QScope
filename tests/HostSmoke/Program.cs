using System.IO;
using QScope.Host.Models;
using QScope.Host.Services;

// 端到端冒烟：直接引用主程序真实的 ProbeSession / UiNode 代码，
// 启动被测 PyQt 工程（注入探针），收树、发 TREE / SELECT / PICK 命令，验证整条链路。
// 工程根目录解析顺序：命令行参数 > 环境变量 QSCOPE_TEST_APP > 桌面常见目录猜测。
string? root = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("QSCOPE_TEST_APP");
if (string.IsNullOrEmpty(root))
{
    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    string[] guesses =
    {
        Path.Combine(desktop, "RepoPulse测试工程"),
        Path.Combine(desktop, "RepoPulse"),
    };
    root = guesses.FirstOrDefault(Directory.Exists);
}

if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
{
    Console.Error.WriteLine("[smoke] 未找到被测 PyQt 工程根目录。");
    Console.Error.WriteLine("        用法: HostSmoke <工程根目录>，或设置环境变量 QSCOPE_TEST_APP");
    if (!string.IsNullOrEmpty(root))
        Console.Error.WriteLine($"        指定路径不存在: {root}");
    return 64;
}

string? agent = ProbeSession.LocateAgentDir();
Console.WriteLine($"[smoke] agentDir = {agent}");
string py = Environment.GetEnvironmentVariable("QSCOPE_TEST_PYTHON")
    ?? Path.Combine(root, ".venv", "Scripts", "python.exe");
Console.WriteLine($"[smoke] python   = {py} (exists={File.Exists(py)})");
Console.WriteLine($"[smoke] root     = {root}");
if (string.IsNullOrEmpty(agent) || !File.Exists(Path.Combine(agent!, "sitecustomize.py")))
{
    Console.Error.WriteLine("[smoke] agent 探针目录缺失（应在仓库根 agent\\ 下）");
    return 64;
}
if (!File.Exists(py))
{
    Console.Error.WriteLine($"[smoke] python.exe 不存在: {py}");
    Console.Error.WriteLine("        可设置环境变量 QSCOPE_TEST_PYTHON 指向可用的 python.exe");
    return 64;
}

var session = new ProbeSession();
TreeSnapshot? snap = null;
var gotTree = new ManualResetEventSlim(false);
int treeCount = 0;
int clickCount = 0;

session.OnLog += m => Console.WriteLine($"[log] {m}");
session.OnTree += s =>
{
    treeCount++;
    snap = s;
    Console.WriteLine($"[tree] v{s.Version} windows={s.Windows?.Count} count={s.Count}");
    gotTree.Set();
};
session.OnClick += n =>
{
    clickCount++;
    Console.WriteLine($"[click] {n.Cls} '{n.ObjectName}/{n.Name}' src={n.SrcPath}");
};
session.OnStateChanged += running => Console.WriteLine($"[state] running={running}");

string entry = Path.Combine(root, "main.py");
bool ok = session.Start(agent!, py, root, entry);
if (!ok)
{
    Console.WriteLine("[smoke] START FAILED");
    return 1;
}

if (!gotTree.Wait(TimeSpan.FromSeconds(25)))
{
    Console.WriteLine("[smoke] TIMEOUT waiting for first tree");
    session.Stop();
    return 2;
}

Console.WriteLine("---- 顶层窗口清单 ----");
foreach (var w in snap!.Windows!)
{
    Console.WriteLine($"  [{(w.Internal == true ? "internal" : w.WindowKind),-8}] " +
                      $"{w.Cls,-22} title='{w.WindowTitle}' visible={w.Visible,-5} " +
                      $"modal={w.Modal} kids={w.ChildCount}");
}

Console.WriteLine("---- 测试 TREE 命令 ----");
session.SendCommand("TREE");
Thread.Sleep(2000);

Console.WriteLine("---- 测试 SELECT 命令（选中主窗口，应回传 click）----");
var main = snap.Windows.FirstOrDefault(w => w.WindowKind == "main");
if (main != null)
{
    session.SendCommand($"SELECT:{main.Id[1..]}");
    Thread.Sleep(1500);
}

Console.WriteLine("---- 测试 PICK_ON / PICK_OFF ----");
session.SendCommand("PICK_ON");
Thread.Sleep(400);
session.SendCommand("PICK_OFF");
session.SendCommand("CLEAR");
Thread.Sleep(400);

Console.WriteLine($"---- 结果：共收树 {treeCount} 次，click 回传 {clickCount} 次 ----");
bool pass = treeCount >= 2 && clickCount >= 1 && snap.Windows!.Any(w => w.WindowKind == "main");
Console.WriteLine(pass ? "HOSTSMOKE PASS" : "HOSTSMOKE FAIL");

session.Stop();
Thread.Sleep(1000);
return pass ? 0 : 3;
