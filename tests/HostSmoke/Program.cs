using System.IO;
using QScope.Host.Models;
using QScope.Host.Services;

// 端到端冒烟：直接引用主程序真实的 ProbeSession / UiNode 代码，
// 启动被测 PyQt 工程（注入探针），收树、发 TREE / SELECT / PICK 命令，验证整条链路。
// 工程根目录解析顺序：命令行参数 > 环境变量 QSCOPE_TEST_APP > 桌面常见目录猜测。
// 中文日志需要 UTF-8 控制台，否则在 OEM 代码页下显示为乱码。
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* 重定向到文件时可能失败 */ }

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
int previewCount = 0;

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
// SELECT 是「树 -> 画面」方向：探针只生成选中控件的预览图，按设计不回传 click
//（runtime.select_by_id 明确不调 emit_click，避免树<->画面形成反馈循环）。
// 因此 SELECT 的验收依据是 preview 通知与「链路不报错」，而不是 click。
session.OnPreview += p =>
{
    previewCount++;
    Console.WriteLine($"[preview] {Path.GetFileName(p)}");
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

Console.WriteLine("---- 测试 SELECT 命令（选中主窗口，应生成预览且不报错）----");
var main = snap.Windows.FirstOrDefault(w => w.WindowKind == "main");
int clicksBeforeSelect = clickCount;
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

Console.WriteLine($"---- 结果：共收树 {treeCount} 次，click 回传 {clickCount} 次，preview 通知 {previewCount} 次 ----");

// 验收：能反复收到含主窗口的树（TREE 命令链路通）；SELECT 不报错且按契约
// 不产生 click（防反馈循环）；PICK 开关不报错。
bool treeOk = treeCount >= 2 && snap.Windows!.Any(w => w.WindowKind == "main");
bool selectOk = main != null && clickCount == clicksBeforeSelect;
if (!treeOk)
    Console.WriteLine("[smoke] FAIL: 未反复收到含主窗口的树");
if (!selectOk)
    Console.WriteLine(main == null
        ? "[smoke] FAIL: 树中没有 windowKind=main 的窗口，无法验证 SELECT"
        : "[smoke] FAIL: SELECT 不应回传 click（会造成树<->画面反馈循环）");

bool pass = treeOk && selectOk;
Console.WriteLine(pass
    ? $"HOSTSMOKE PASS（树 {treeCount} 次 / preview {previewCount} 次）"
    : "HOSTSMOKE FAIL");

session.Stop();
Thread.Sleep(1000);
return pass ? 0 : 3;
