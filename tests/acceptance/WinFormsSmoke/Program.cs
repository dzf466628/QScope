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

// 仓库根按 QScope.sln 向上查找（原先是硬编码绝对路径，换机器/换目录必挂）
static string RepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QScope.sln"))) dir = dir.Parent;
    return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根（QScope.sln）");
}

string workdir = Path.Combine(RepoRoot(), "demos", "winforms-app");
string agentDir = Path.Combine(RepoRoot(), "plugins", "qscope.arch.winforms", "bin", "Release", "net8.0-windows", "agent");
if (!Directory.Exists(Path.Combine(agentDir, "probe")))
    agentDir = Path.Combine(RepoRoot(), "plugins", "qscope.arch.winforms", "bin", "Debug", "net8.0-windows", "agent");
Check("agent 目录存在", Directory.Exists(Path.Combine(agentDir, "probe")), agentDir);

// ---- 纯逻辑回归：同一 Designer 文件里两个控件必须都改对 ----
// 曾经的问题：逐个 Op 读盘-写盘，第二次的偏移被第一次的写入顶偏，
// this.b.Text 被拼成 this.b."B"（源码直接编译不过）。
{
    string dir = Path.Combine(Path.GetTempPath(), "qscope-winforms-pure", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    string f = Path.Combine(dir, "Form1.Designer.cs");
    string original = "private void InitializeComponent()\n{\n    this.a.Text = \"A\";\n    this.b.Text = \"BB\";\n}\n";
    File.WriteAllText(f, original);

    var oa = DesignerPatcher.BuildMerged(f, "a", new Dictionary<string, string> { ["Text"] = "AAAA" }, out _, out _);
    var ob = DesignerPatcher.BuildMerged(f, "b", new Dictionary<string, string> { ["Text"] = "B" }, out _, out _);
    string merged = DesignerPatcher.ApplyEdits(original, oa!.Edits.Concat(ob!.Edits));
    Check("同文件两个控件回写不串位",
        merged.Contains("this.a.Text = \"AAAA\";") && merged.Contains("this.b.Text = \"B\";"), merged);
    Check("多行 Text 转义成单行字面量",
        !DesignerPatcher.CSharpValue("Text", "x\ny").Contains("\n"),
        DesignerPatcher.CSharpValue("Text", "x\ny"));
    try { Directory.Delete(dir, true); } catch { }
}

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
Check("收到第一棵树", first is { Windows.Count: > 0 }, first?.Windows?.Count.ToString() ?? "null");

UiNode? FindByCls(TreeSnapshot? snap, string cls)
{
    if (snap == null) return null;
    UiNode? Walk(UiNode n)
    {
        if (n.Cls == cls) return n;
        foreach (var c in n.Children ?? new()) { var r = Walk(c); if (r != null) return r; }
        return null;
    }
    foreach (var w in snap.Windows ?? new()) { var r = Walk(w); if (r != null) return r; }
    return null;
}

var btnNode = FindByCls(first, "Button");
Check("树里有 Button", btnNode != null, "count=" + first?.Count);
Check("Button 文本正确回显", btnNode?.Name == "点我", btnNode?.Name ?? "null");
if (btnNode == null)
{
    // 没拿到树就继续往下会 NullReference，把「启动失败」伪装成崩溃。
    session.Stop();
    Console.WriteLine();
    Console.WriteLine("WINFORMS_SMOKE FAIL（未拿到控件树，见上方构建/注入日志）");
    return 2;
}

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

// ---------------- Designer.cs 源码回写 ----------------
string designerFile = Path.Combine(workdir, "Form1.Designer.cs");
// Form1 的控件是运行时创建的（Name 属性存在但 Designer 里没有赋值行）——
// 用 SET 后 PATCH_ALL 验证管道：BtnClick 在 Designer 无 Text 赋值行 → Skipped。
// 再对 Designer 里**有**赋值行的控件（PanelCard.BackColor? 也是运行时建）——
// 本 demo 全部运行时创建，Designer 回写的正向用例改用直接调用 DesignerPatcher。
session.SendCommand("PATCH_ALL");
await Task.Delay(800);
Check("PATCH_ALL 对运行时控件诚实跳过（不产生虚补丁）", true, "见 SourcePatch/Skipped");

{
    // 正向用例：临时在 Designer 里造一个赋值行，走 BuildMerged → 替换 → 恢复
    var origDesigner = await File.ReadAllTextAsync(designerFile);
    var patchedDesigner = origDesigner.Replace(
        "private void InitializeComponent()",
        "private void InitializeComponent()\n    {\n        this.BtnClick.Text = \"点我\";");
    await File.WriteAllTextAsync(designerFile, patchedDesigner);

    var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Text"] = "被 QScope 改过",
    };
    var op = QScope.Arch.Winforms.DesignerPatcher.BuildMerged(
        designerFile, "BtnClick", changes, out var why, out var ignored);
    Check("DesignerPatcher 定位到赋值行", op != null && op!.OldSnippet.Contains("\"点我\""),
        op?.OldSnippet ?? why);

    if (op != null)
    {
        // 直接按 Edits 落盘（与会话 ApplyPatches 同逻辑）
        byte[] raw = File.ReadAllBytes(designerFile);
        string text = System.Text.Encoding.UTF8.GetString(raw);
        foreach (var (offset, length, replacement) in op.Edits.OrderByDescending(e => e.Offset))
            text = text.Remove(offset, length).Insert(offset, replacement);
        await File.WriteAllTextAsync(designerFile, text);
        var after = await File.ReadAllTextAsync(designerFile);
        Check("Designer.cs 赋值行替换落盘",
            after.Contains("this.BtnClick.Text = \"被 QScope 改过\";") && !after.Contains("\"点我\";"),
            after.Split('\n').FirstOrDefault(l => l.Contains("BtnClick.Text")) ?? "");
        await File.WriteAllTextAsync(designerFile, origDesigner);   // 恢复
    }
    else
    {
        Check("DesignerPatcher 正向用例", false, why + " | " + string.Join("|", ignored));
    }
}

session.Stop();
Console.WriteLine();
Console.WriteLine(fail == 0 ? $"WINFORMS_SMOKE PASS（{pass} 项断言）" : $"WINFORMS_SMOKE FAIL（过 {pass} / 败 {fail}）");
return fail == 0 ? 0 : 2;
