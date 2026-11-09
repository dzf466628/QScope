// WinFormsSmoke：WinForms 探针链路的端到端测试——
// 启动 demos/winforms-app（dotnet build + 钩子注入）→ 收树 → SET Text/BackColor → 收新树验证。
// 探针在目标进程内落盘树快照；本测试模拟宿主侧会话行为。
using QScope.Arch.Winforms;
using QScope.Sdk;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine(ok ? $"  [+OK] {name}" : $"  [FAIL] {name}  {detail}");
    if (ok) pass++; else fail++;
}

string workdir = "E:/工程源文件/QScope/demos/winforms-app";
string agentDir = "E:/工程源文件/QScope/plugins/qscope.arch.winforms/bin/Release/net8.0-windows/agent";
if (!Directory.Exists(Path.Combine(agentDir, "probe")))
    agentDir = "E:/工程源文件/QScope/plugins/qscope.arch.winforms/bin/Release/net8.0-windows/agent";
Check("agent 目录存在", Directory.Exists(Path.Combine(agentDir, "probe")), agentDir);

var session = new WinFormsProbeSession();
var treeTcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
session.OnTree += snap => treeTcs.TrySetResult(snap);
session.OnLog += msg => Console.WriteLine("      " + msg);

var startTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
session.OnStateChanged += running => { if (running) startTcs.TrySetResult(true); };

var ok = session.Start(agentDir, "", workdir, "");
Check("会话启动（构建 + 注入 + 进程拉起）", ok && startTcs.Task.Wait(15_000) && startTcs.Task.Result,
    "start=" + ok);

TreeSnapshot? first = null;
try { first = await treeTcs.Task.WaitAsync(TimeSpan.FromSeconds(15)); } catch { }
Check("收到第一棵树", first is { Windows.Count: > 0 }, first?.Windows.Count.ToString() ?? "null");

UiNode? FindByCls(TreeSnapshot? snap, string cls)
{
    if (snap == null) return null;
    UiNode? Walk(UiNode n)
    {
        if (n.Cls == cls) return n;
        foreach (var c in n.Children ?? new()) { var r = Walk(c); if (r != null) return r; }
        return null;
    }
    foreach (var w in snap.Windows) { var r = Walk(w); if (r != null) return r; }
    return null;
}

var btnNode = FindByCls(first, "Button");
Check("树里有 Button", btnNode != null, "count=" + first?.Count);
Check("Button 文本正确回显", btnNode?.Name == "点我", btnNode?.Name ?? "null");

// SET Text：改按钮文本 → 等新树 → 验证
var newTreeTcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
session.OnTree += snap => newTreeTcs.TrySetResult(snap);
session.SendCommand($"SET|{btnNode!.Id}|Text|被 QScope 改过");
TreeSnapshot? second = null;
try { second = await newTreeTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
var btn2 = FindByCls(second, "Button");
Check("SET Text 生效（新树回显）", btn2?.Name == "被 QScope 改过", btn2?.Name ?? "null");

// SET BackColor
var colorTcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
session.OnTree += snap => colorTcs.TrySetResult(snap);
session.SendCommand($"SET|{btnNode.Id}|BackColor|#3B82F6");
TreeSnapshot? third = null;
try { third = await colorTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
var btn3 = FindByCls(third, "Button");
Check("SET BackColor 生效", btn3?.Bg == "#3B82F6", btn3?.Bg ?? "null");

session.Stop();
Console.WriteLine();
Console.WriteLine(fail == 0 ? $"WINFORMS_SMOKE PASS（{pass} 项断言）" : $"WINFORMS_SMOKE FAIL（过 {pass} / 败 {fail}）");
return fail == 0 ? 0 : 2;
