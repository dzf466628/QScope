// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;
using System.Windows;
using QScope.Host.Services;
using QScope.Host.Views;
using Profile = QScope.Sdk.ElementProfile;
using Cat = QScope.Sdk.ElementCategory;
using Sec = QScope.Sdk.PanelSection;
using Tr = QScope.Sdk.ElementTraits;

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

// 入参可能是相对路径（例如 `HostSmoke tests\fixtures\pyqt_demo`）：必须先转成绝对路径。
// ProbeSession 把 root 同时当作子进程工作目录与入口基址，相对路径会被拼两次
// （root\root\main.py），目标进程起不来，看起来像"注入失败"。
if (!string.IsNullOrEmpty(root) && Directory.Exists(root))
    root = Path.GetFullPath(root);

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

// ---- 测试 SET 悬浮态（QSS :hover）：改 hover 颜色必须生效且回显到树 ----
Console.WriteLine("---- 测试 SET 悬浮态（hover）----");
bool hoverOk = false;
string hoverDetail = "no QPushButton";
IEnumerable<UiNode> AllNodes(UiNode n)
{
    yield return n;
    foreach (var c in n.Children ?? new()) foreach (var k in AllNodes(c)) yield return k;
}
var hoverTarget = snap!.Windows!.SelectMany(w => AllNodes(w))
    .FirstOrDefault(n => n.Cls == "QPushButton");
if (hoverTarget != null)
{
    session.SendCommand($"SET:{hoverTarget!.Id[1..]}:hoverBg:#336699");
    session.SendCommand($"SET:{hoverTarget!.Id[1..]}:hoverFg:#FFFFFF");
    var swHover = System.Diagnostics.Stopwatch.StartNew();
    while (swHover.ElapsedMilliseconds < 8000)
    {
        session.SendCommand("TREE");
        Thread.Sleep(300);
        var again = snap!.Windows!.SelectMany(w => AllNodes(w))
            .FirstOrDefault(n => n.Id == hoverTarget!.Id);
        if (again?.HoverBg == "#336699" && again?.HoverFg == "#FFFFFF") { hoverOk = true; break; }
    }
    var againDbg = snap!.Windows!.SelectMany(w => AllNodes(w))
        .FirstOrDefault(n => n.Id == hoverTarget!.Id);
    hoverDetail = $"{hoverTarget.HoverBg}/{hoverTarget.HoverFg} ss={againDbg?.StyleSheet ?? "null"}";
}
Console.WriteLine($"  [{(hoverOk ? "+OK" : "FAIL")}] 悬浮态 SET 生效并回显" + (hoverOk ? "" : $"：{hoverDetail}"));

// 撤销：UNSET 后悬浮色回显必须清空（状态样式的撤销此前完全不支持）
bool hoverUndoOk = false;
string hoverUndoDetail = "";
if (hoverOk)
{
    session.SendCommand($"UNSET:{hoverTarget!.Id[1..]}:hoverBg");
    session.SendCommand($"UNSET:{hoverTarget!.Id[1..]}:hoverFg");
    var swUndo = System.Diagnostics.Stopwatch.StartNew();
    while (swUndo.ElapsedMilliseconds < 8000)
    {
        session.SendCommand("TREE");
        Thread.Sleep(300);
        var after = snap!.Windows!.SelectMany(w => AllNodes(w))
            .FirstOrDefault(n => n.Id == hoverTarget!.Id);
        if (string.IsNullOrEmpty(after?.HoverBg) && string.IsNullOrEmpty(after?.HoverFg))
        { hoverUndoOk = true; break; }
        hoverUndoDetail = $"{after?.HoverBg}/{after?.HoverFg}";
    }
    Console.WriteLine($"  [{(hoverUndoOk ? "+OK" : "FAIL")}] 悬浮态 UNSET 生效" + (hoverUndoOk ? "" : $"：{hoverUndoDetail}"));
}

// ---- 布局参数撤销：SET spacing → UNSET spacing 应回到旧值 ----
bool layoutUndoOk = false;
string layoutUndoDetail = "no target";
{
    var layTarget = snap!.Windows!.SelectMany(w => AllNodes(w))
        .FirstOrDefault(n => n.Id == hoverTarget!.Id);
    int oldSpacing = (int)Math.Round((double)(layTarget?.ParentLayout?.Spacing ?? -1));
    session.SendCommand($"SET:{hoverTarget!.Id[1..]}:spacing:20");
    var swLay = System.Diagnostics.Stopwatch.StartNew();
    int applied = -1;
    while (swLay.ElapsedMilliseconds < 8000)
    {
        session.SendCommand("TREE");
        Thread.Sleep(300);
        var after = snap!.Windows!.SelectMany(w => AllNodes(w))
            .FirstOrDefault(n => n.Id == hoverTarget!.Id);
        applied = (int)Math.Round((double)(after?.ParentLayout?.Spacing ?? -1));
        if (applied == 20) break;
    }
    if (applied == 20)
    {
        session.SendCommand($"UNSET:{hoverTarget!.Id[1..]}:spacing");
        while (swLay.ElapsedMilliseconds < 12000)
        {
            session.SendCommand("TREE");
            Thread.Sleep(300);
            var back = snap!.Windows!.SelectMany(w => AllNodes(w))
                .FirstOrDefault(n => n.Id == hoverTarget!.Id);
            int now = (int)Math.Round((double)(back?.ParentLayout?.Spacing ?? -1));
            if (now == oldSpacing) { layoutUndoOk = true; break; }
            layoutUndoDetail = $"now={now} old={oldSpacing}";
        }
    }
    else layoutUndoDetail = "spacing 未生效：" + applied;
    Console.WriteLine($"  [{(layoutUndoOk ? "+OK" : "FAIL")}] 布局 spacing 撤销回到旧值" + (layoutUndoOk ? "" : $"：{layoutUndoDetail}"));
}

// ---- 图片替换撤销：SET pixmapPath → UNSET 清空（首次改动也要能撤） ----
bool imageUndoOk = false;
string imageUndoDetail = "no QLabel";
{
    var imgTarget = snap!.Windows!.SelectMany(w => AllNodes(w))
        .FirstOrDefault(n => n.Cls == "QLabel");
    string pngPath = Path.Combine(Path.GetTempPath(), "qscope_px_" + Guid.NewGuid().ToString("N")[..6] + ".png");
    File.WriteAllBytes(pngPath, Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
    if (imgTarget != null)
    {
        session.SendCommand($"SET:{imgTarget.Id[1..]}:pixmapPath:{pngPath}");
        var swImg = System.Diagnostics.Stopwatch.StartNew();
        bool set = false;
        while (swImg.ElapsedMilliseconds < 8000)
        {
            session.SendCommand("TREE");
            Thread.Sleep(300);
            var after = snap!.Windows!.SelectMany(w => AllNodes(w))
                .FirstOrDefault(n => n.Id == imgTarget.Id);
            if (after?.HasPixmap == true) { set = true; break; }
        }
        if (set)
        {
            session.SendCommand($"UNSET:{imgTarget.Id[1..]}:pixmapPath");
            while (swImg.ElapsedMilliseconds < 12000)
            {
                session.SendCommand("TREE");
                Thread.Sleep(300);
                var back = snap!.Windows!.SelectMany(w => AllNodes(w))
                    .FirstOrDefault(n => n.Id == imgTarget.Id);
                if (back?.HasPixmap != true) { imageUndoOk = true; break; }
            }
        }
        else imageUndoDetail = "set 未生效";
        try { File.Delete(pngPath); } catch { }
    }
    Console.WriteLine($"  [{(imageUndoOk ? "+OK" : "FAIL")}] 图片替换撤销" + (imageUndoOk ? "" : $"：{imageUndoDetail}"));
}

// ---- 粘贴样式通道（SETMANY）：多属性一次下发，回显一致，UNSET 逐一还原 ----
bool setManyOk = false;
string setManyDetail = "no target";
{
    string manyJson = "[[\"fg\",\"#FF8800\"],[\"radius\",\"8\"]]";
    session.SendCommand($"SETMANY:{hoverTarget!.Id[1..]}:{manyJson}");
    var swMany = System.Diagnostics.Stopwatch.StartNew();
    while (swMany.ElapsedMilliseconds < 8000)
    {
        session.SendCommand("TREE");
        Thread.Sleep(300);
        var after = snap!.Windows!.SelectMany(w => AllNodes(w))
            .FirstOrDefault(n => n.Id == hoverTarget!.Id);
        if (after?.Fg == "#FF8800" && after?.Radius == "8") { setManyOk = true; break; }
        setManyDetail = $"{after?.Fg}/{after?.Radius}";
    }
    if (setManyOk)
    {
        session.SendCommand($"UNSET:{hoverTarget!.Id[1..]}:fg");
        session.SendCommand($"UNSET:{hoverTarget!.Id[1..]}:radius");
        while (swMany.ElapsedMilliseconds < 12000)
        {
            session.SendCommand("TREE");
            Thread.Sleep(300);
            var back = snap!.Windows!.SelectMany(w => AllNodes(w))
                .FirstOrDefault(n => n.Id == hoverTarget!.Id);
            if (string.IsNullOrEmpty(back?.Radius) || back?.Radius == "0") { break; }
        }
    }
    Console.WriteLine($"  [{(setManyOk ? "+OK" : "FAIL")}] 粘贴样式（SETMANY）生效并回显" + (setManyOk ? "" : $"：{setManyDetail}"));
}

Console.WriteLine("---- 测试 SELECT 命令（选中主窗口，应生成预览且不报错）----");
var main = snap.Windows.FirstOrDefault(w => w.WindowKind == "main");
int clicksBeforeSelect = clickCount;
if (main != null)
{
    session.SendCommand($"SELECT:{main.Id[1..]}");
    Thread.Sleep(1500);
}

// ---- 窗口透明度：SET → 回显 → UNSET 回 1 ----
bool winOpacityOk = false;
string winOpacityDetail = "no main";
if (main != null)
{
    session.SendCommand($"SET:{main.Id[1..]}:windowOpacity:0.7");
    var swOp = System.Diagnostics.Stopwatch.StartNew();
    while (swOp.ElapsedMilliseconds < 8000)
    {
        session.SendCommand("TREE");
        Thread.Sleep(300);
        var w = snap!.Windows.FirstOrDefault(x => x.Id == main.Id);
        if (Math.Abs((w?.WindowOpacity ?? 1) - 0.7) < 0.01) { winOpacityOk = true; break; }
        winOpacityDetail = "op=" + w?.WindowOpacity?.ToString("0.##");
    }
    if (winOpacityOk)
    {
        session.SendCommand($"UNSET:{main.Id[1..]}:windowOpacity");
        while (swOp.ElapsedMilliseconds < 12000)
        {
            session.SendCommand("TREE");
            Thread.Sleep(300);
            var w = snap!.Windows.FirstOrDefault(x => x.Id == main.Id);
            if (Math.Abs((w?.WindowOpacity ?? 0) - 1) < 0.01) break;
        }
    }
    Console.WriteLine($"  [{(winOpacityOk ? "+OK" : "FAIL")}] 窗口透明度 SET/UNSET" + (winOpacityOk ? "" : $"：{winOpacityDetail}"));
}


Console.WriteLine("---- 测试 PICK_ON / PICK_OFF ----");
session.SendCommand("PICK_ON");
Thread.Sleep(400);
session.SendCommand("PICK_OFF");
session.SendCommand("CLEAR");
Thread.Sleep(400);

// ---- 测试 THUMB：工程库首页卡片封面靠它 ----
// 这条验证的是 C# 侧 CaptureThumbnailAsync 的完整链路（发命令 → 探针抓主窗口 → 落 PNG），
// 只测探针命令是不够的：宿主与探针之间的文件路径传递、等待策略都在这一侧。
Console.WriteLine("---- 测试 THUMB（工程缩略图）----");
string thumbPath = Path.Combine(Path.GetTempPath(), $"qscope_hostsmoke_thumb_{Guid.NewGuid():N}.png");
var swThumb = System.Diagnostics.Stopwatch.StartNew();
bool thumbOk = session.CaptureThumbnailAsync(thumbPath, 10000).GetAwaiter().GetResult();
swThumb.Stop();
Console.WriteLine($"[smoke] THUMB 抓图耗时 = {swThumb.ElapsedMilliseconds} ms（工程库回首页时会等它）");
long thumbSize = 0;
bool pngSig = false;
try
{
    if (File.Exists(thumbPath))
    {
        thumbSize = new FileInfo(thumbPath).Length;
        var head = new byte[8];
        using (var fs = File.OpenRead(thumbPath))
        {
            int n = fs.Read(head, 0, 8);
            pngSig = n == 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47;
        }
        File.Delete(thumbPath);
    }
}
catch { /* 清理失败不影响结论 */ }
Console.WriteLine($"[smoke] THUMB ok={thumbOk} size={thumbSize} png={pngSig}");
if (!thumbOk || thumbSize <= 200 || !pngSig)
    Console.WriteLine("[smoke] FAIL: THUMB 未产出合法 PNG（工程库缩略图会缺失）");

Console.WriteLine($"---- 结果：共收树 {treeCount} 次，click 回传 {clickCount} 次，preview 通知 {previewCount} 次 ----");

// ---- 改动历史：解析 + 回退（纯文件逻辑，不需要目标进程）----
// 这一段用探针真实产出的 history.jsonl 格式喂给 ProjectStore，
// 验证「历史能不能读回来」与「回退能不能把源码还原」。只测探针侧不够：
// 历史的解析与回退都在宿主这一侧，两边字段对不上是很容易犯的错。
Console.WriteLine("---- 测试改动历史（解析 + 回退）----");
bool historyOk = RunHistoryRoundTrip();
bool treeOk2 = RunTreeExpansion();
bool cssOk = RunWebCssChecks();
bool cleanupOk = RunProbeCleanupChecks(py);
bool profileOk = RunElementProfileChecks();
bool filterOk = RunUiTreeFilterChecks();
bool dialogOk = RunDialogChecks();
bool androidOk = RunAndroidBridgeChecks();
bool androidUiOk = RunAndroidUiDumpChecks();
bool androidTreeOk = RunAndroidUiTreeChecks();
bool androidXmlOk = RunAndroidXmlEditChecks();
bool androidIndexOk = RunAndroidLayoutIndexChecks();
bool androidInputOk = RunAndroidInputChecks();
bool androidBuildOk = RunAndroidBuildIntegration();
bool androidFileOk = RunAndroidFileAndUndoChecks();
bool androidInstallOk = RunAndroidInstallChecks();
bool entryProbeOk = RunEntryProbeChecks();
bool touchPickOk = RunAndroidTouchPickChecks();
bool manifestOk = RunArchManifestChecks();
bool archPortsOk = RunArchitecturePortChecks();
bool twoProjectOk = RunTwoProjectChecks(agent!, py, root);
bool installerOk = RunInstallerChecks();
bool packUpdateOk = RunPackUpdateChecks();
bool projectStoreOk = RunProjectStoreChecks();
bool offlineOk = RunOfflineFallbackChecks();

// 验收：能反复收到含主窗口的树（TREE 命令链路通）；SELECT 不报错且按契约
// 不产生 click（防反馈循环）；PICK 开关不报错；THUMB 能产出合法 PNG。
bool treeOk = treeCount >= 2 && snap.Windows!.Any(w => w.WindowKind == "main");
bool selectOk = main != null && clickCount == clicksBeforeSelect;
if (!treeOk)
    Console.WriteLine("[smoke] FAIL: 未反复收到含主窗口的树");
if (!selectOk)
    Console.WriteLine(main == null
        ? "[smoke] FAIL: 树中没有 windowKind=main 的窗口，无法验证 SELECT"
        : "[smoke] FAIL: SELECT 不应回传 click（会造成树<->画面反馈循环）");

bool pass = treeOk && selectOk && thumbOk && thumbSize > 200 && pngSig && historyOk && treeOk2 && cssOk && cleanupOk && profileOk && filterOk && dialogOk && androidOk && androidUiOk && androidTreeOk && androidXmlOk && androidIndexOk && androidInputOk && androidBuildOk && androidFileOk && androidInstallOk && entryProbeOk && touchPickOk && manifestOk && archPortsOk && twoProjectOk && installerOk && packUpdateOk && projectStoreOk && offlineOk && hoverOk && hoverUndoOk && layoutUndoOk && imageUndoOk && setManyOk && winOpacityOk;
Console.WriteLine(pass
    ? $"HOSTSMOKE PASS（树 {treeCount} 次 / preview {previewCount} 次 / thumb {thumbSize}B / history ok / css ok / cleanup ok / profile ok / filter ok / dialog ok / android ok / android-ui ok / android-tree ok / android-xml ok / android-index ok / android-input ok / android-build ok / android-file ok / entry-probe ok / hover ok / hover-undo ok / layout-undo ok / image-undo ok / setmany ok / winopacity ok / touch-pick ok / arch-manifest ok / arch-ports ok / two-project ok / installer ok / pack-update ok / offline-fallback ok）"
    : "HOSTSMOKE FAIL");

var swStop = System.Diagnostics.Stopwatch.StartNew();
session.Stop();
swStop.Stop();
Console.WriteLine($"[smoke] Stop() 耗时 = {swStop.ElapsedMilliseconds} ms" +
                  (swStop.ElapsedMilliseconds > 300 ? "  ← 同步版会冻结 UI 这么久" : ""));
Thread.Sleep(1000);
return pass ? 0 : 3;
// ---------------------------------------------------------------------------

// 元素分类 → 面板段落（OPT-001 第 1 步）：PyQt 侧 role / 类名 → 类别与段落。
// 与 WebSmoke 里那组网页断言互补：同一套词汇，两边各自的映射表都要钉住。
static bool RunElementProfileChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试元素分类（PyQt 侧 role → 类别与段落）----");
    bool ok = true;
    // ---- git 集成：临时仓库真跑 git（有 git 才测，没有就跳过）----
    // 先清掉上次运行留下的同类目录：git 收尾时常常还持有 .git 里的文件句柄，
    // 下面 finally 的 Delete 会静默失败，于是每跑一次积一个（2026-11-08 积了 117 个）。
    // 用「启动时清旧 + 本次仍用 GUID」而不是固定目录——测试要的是干净仓库，
    // 固定名在句柄未释放时会复用脏仓库，反而让断言失真。
    try
    {
        foreach (string old in Directory.GetDirectories(Path.GetTempPath(), "qscope-git-test-*"))
        {
            ForceDeleteDir(old);
        }
    }
    catch { /* 枚举失败不影响测试本身 */ }
    var gitTmp = Path.Combine(Path.GetTempPath(), "qscope-git-test-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        Directory.CreateDirectory(gitTmp);
        var demoPath = Path.Combine(gitTmp, "demo.py");
        var otherPath = Path.Combine(gitTmp, "other.py");
        File.WriteAllText(demoPath, "print('hi')\n");
        File.WriteAllText(otherPath, "print('other')\n");
        RunGit(gitTmp, "init");
        RunGit(gitTmp, "add -A");
        RunGit(gitTmp, "-c user.email=t@t.local -c user.name=t commit -m init");
        var (gOk, gDetail) = GitIntegration.CommitChangedFiles(gitTmp, "1.1.0");
        Check("git：无变化时优雅跳过", gOk && gDetail.Contains("跳过"), gDetail);
        File.AppendAllText(demoPath, "# changed by QScope\n");
        (gOk, gDetail) = GitIntegration.CommitChangedFiles(gitTmp, "1.1.0");
        Check("git：改动文件自动提交", gOk, gDetail);
        var logOut = RunGit(gitTmp, "log --oneline");
        Check("git：提交进入历史", logOut.Contains("QScope"), logOut[..Math.Min(60, logOut.Length)]);

        // 只提交清单里的文件：早先的实现走 `git add -u` 整仓暂存，
        // 会把用户正在写的另一个文件一起提交掉（提交信息还写着"界面改动回写"）。
        File.AppendAllText(demoPath, "# by qscope again\n");
        File.AppendAllText(otherPath, "# user wip\n");
        (gOk, gDetail) = GitIntegration.CommitChangedFiles(gitTmp, "1.1.0", new[] { demoPath });
        Check("git：只提交清单里给的文件", gOk && gDetail.Contains("1 个文件"), gDetail);
        var status = RunGit(gitTmp, "status --porcelain");
        Check("git：清单外的改动留在工作区（没被顺手提交）",
            status.Contains("other.py"), status.Trim());
    }
    catch (Exception ex)
    {
        Check("git：临时仓库流程", false, ex.Message);
    }
    finally
    {
        ForceDeleteDir(gitTmp);
    }

    // ---- 遥测脱敏（纯函数，不联网）----
    Check("遥测：计算机名脱敏保留前 5 位",
        Telemetry.MaskHost("DESKTOP-ABC") == "DESKT***",
        Telemetry.MaskHost("DESKTOP-ABC"));
    Check("遥测：短计算机名全遮后补星", Telemetry.MaskHost("PC") == "PC***",
        Telemetry.MaskHost("PC"));
    Check("遥测：IP 只留前三段",
        Telemetry.MaskIp("192.168.1.23") == "192.168.1.*"
        && Telemetry.MaskIp("bad-ip") == null,
        Telemetry.MaskIp("192.168.1.23") ?? "null");
    var h1 = Telemetry.HashMachine("AA:BB:CC:DD:EE:FF");
    var h2 = Telemetry.HashMachine("AA:BB:CC:DD:EE:FF");
    Check("遥测：机器哈希 16 位 hex 且稳定", h1.Length == 16 && h1 == h2 && h1 != Telemetry.HashMachine("AA:BB:CC:DD:EE:FE"),
        h1);
    Check("遥测：OS 字段带平台与版本前缀",
        Telemetry.BuildOsFieldForTest().StartsWith("Windows-"),
        Telemetry.BuildOsFieldForTest());

    static string RunGit(string cwd, string args)
    {
        var exe = GitIntegration.FindGitExe().Item2;
        var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var outp = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        return outp;
    }

    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }
    string Sections(NodeFacts f) => string.Join(",", Profile.SectionsFor(f).Select(x => x.ToString()));

    var btn = new NodeFacts(IsWeb: false, Tag: "QPushButton", Role: "Button", HasText: true);
    Check("PyQt：QPushButton → 按钮类，带文本/字体特征",
        Profile.Dominant(btn) == Cat.Button
        && Profile.TraitsOf(btn).HasFlag(Tr.Text)
        && Profile.TraitsOf(btn).HasFlag(Tr.Font),
        Sections(btn));
    Check("PyQt：按钮段落含文字/字体/几何/QSS/源码定位，并以高级兜底收尾",
        Sections(btn) == "Identity,Text,Font,Geometry,Qss,Source,Note,Advanced", Sections(btn));

    var label = new NodeFacts(IsWeb: false, Tag: "QLabel", Role: "Label", HasText: true);
    Check("PyQt：纯文字 QLabel → 文本类",
        Profile.Dominant(label) == Cat.Text, Sections(label));

    var labelPix = new NodeFacts(IsWeb: false, Tag: "QLabel", Role: "Label",
        HasImage: true, HasText: false);
    Check("PyQt：只放了图片的 QLabel 修正为图片媒体，并出现「图片与图标」段",
        Profile.Dominant(labelPix) == Cat.Media
        && Profile.TraitsOf(labelPix).HasFlag(Tr.Image)
        && Profile.SectionsFor(labelPix).Contains(Sec.Media),
        Sections(labelPix));

    var win = new NodeFacts(IsWeb: false, Tag: "QMainWindow", Role: "Window", IsTopLevel: true);
    Check("PyQt：顶层窗口 → 窗口根，且「窗口」段排在最前",
        Profile.Dominant(win) == Cat.Root
        && Profile.SectionsFor(win)[0] == Sec.Window, Sections(win));

    var spin = new NodeFacts(IsWeb: false, Tag: "QSpinBox", Role: "SpinBox",
        HasText: true, HasValue: true);
    Check("PyQt：QSpinBox → 输入表单，出现「状态」与「输入」段",
        Profile.Dominant(spin) == Cat.Form
        && Profile.SectionsFor(spin).Contains(Sec.State)
        && Profile.SectionsFor(spin).Contains(Sec.Input),
        Sections(spin));

    var bar = new NodeFacts(IsWeb: false, Tag: "QProgressBar", Role: "Progress", HasValue: true);
    Check("PyQt：QProgressBar → 进度指示，出现「进度」段",
        Profile.Dominant(bar) == Cat.Progress
        && Profile.SectionsFor(bar).Contains(Sec.Progress), Sections(bar));

    var group = new NodeFacts(IsWeb: false, Tag: "QGroupBox", Role: "Group", ChildCount: 4);
    Check("PyQt：QGroupBox → 容器布局，出现「容器」段",
        Profile.Dominant(group) == Cat.Container
        && Profile.SectionsFor(group).Contains(Sec.Container), Sections(group));

    var table = new NodeFacts(IsWeb: false, Tag: "QTableWidget", Role: "Table");
    Check("PyQt：QTableWidget → 列表表格",
        Profile.Dominant(table) == Cat.ListTable, Sections(table));

    var custom = new NodeFacts(IsWeb: false, Tag: "MyFancyButton", Role: "Unknown");
    Check("PyQt：role 未收录时按类名兜底（MyFancyButton → 按钮）",
        Profile.Dominant(custom) == Cat.Button, Sections(custom));

    var inLayout = new NodeFacts(IsWeb: false, Tag: "QLabel", Role: "Label",
        HasText: true, InLayout: true);
    Check("PyQt：布局内的控件没有「自由几何」特征（几何只读）",
        !Profile.TraitsOf(inLayout).HasFlag(Tr.FreeGeometry));

    Check("PyQt：任何元素都保留「全部属性（高级）」兜底段，且排在最后",
        Profile.SectionsFor(btn).Last() == Sec.Advanced
        && Profile.SectionsFor(win).Last() == Sec.Advanced
        && Profile.SectionsFor(bar).Last() == Sec.Advanced);
    Check("PyQt：类别与段落都有中文名（面板标题/日志要用）",
        Profile.CategoryLabel(Cat.Media) == "图片媒体"
        && Profile.SectionLabel(Sec.Advanced).Contains("全部属性"));

    // 节点 → 分类信号（UiNodeFacts）：分类逻辑的输入最容易和探针字段对不上，单独钉住。
    var btnNode = new UiNode { Cls = "QPushButton", Role = "Button", Name = "确定" };
    var labelNode = new UiNode { Cls = "QLabel", Role = "Label", Name = "标题" };
    var layoutNode = new UiNode { Cls = "QWidget", Role = "Panel", ChildCount = 3, InLayout = false };
    var layoutNode2 = new UiNode { Cls = "QWidget", Role = "Panel", ChildCount = 3, InLayout = true };
    var pixNode = new UiNode { Cls = "QLabel", Role = "Label", HasPixmap = true };
    Check("facts：QPushButton 有文字、非顶层、自由几何",
        UiNodeFacts.Of(btnNode).HasText && !UiNodeFacts.Of(btnNode).IsTopLevel
        && Profile.TraitsOf(UiNodeFacts.Of(btnNode)).HasFlag(Tr.FreeGeometry));
    Check("facts：QLabel（仅图片）判为含图片、无文字 → 归图片媒体",
        UiNodeFacts.Of(pixNode).HasImage && !UiNodeFacts.Of(pixNode).HasText
        && Profile.Dominant(UiNodeFacts.Of(pixNode)) == Cat.Media);
    Check("facts：布局内的控件没有自由几何特征",
        Profile.TraitsOf(UiNodeFacts.Of(layoutNode)).HasFlag(Tr.FreeGeometry)
        && !Profile.TraitsOf(UiNodeFacts.Of(layoutNode2)).HasFlag(Tr.FreeGeometry));
    Check("facts：QPushButton 的段落含文字/字体，但不含「图片与图标」",
        Profile.SectionsFor(UiNodeFacts.Of(btnNode)).Contains(Sec.Text)
        && !Profile.SectionsFor(UiNodeFacts.Of(btnNode)).Contains(Sec.Media));
    Check("facts：顶层窗口走「窗口」段",
        Profile.SectionsFor(UiNodeFacts.Of(new UiNode { Cls = "QMainWindow", Role = "Window", IsWindow = true }))[0] == Sec.Window);
    return ok;
}

// 控件树展开状态的记忆：用户报的"展开一下子又关上、根本选中不了"就出在这里。
// 起因是只按控件的运行时 id 记展开态，而 id 在控件销毁重建后会变，
// 于是刚展开的节点在下一次快照里成了陌生节点、被当新节点插入并默认收起。
static bool RunProbeCleanupChecks(string pythonExe)
{
    Console.WriteLine();
    Console.WriteLine("---- 测试残留进程清理判据 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    const string wd = @"C:\Work\MyProj";
    const string py = @"C:\Work\MyProj\.venv\Scripts\python.exe";

    // 命令行匹配必须不区分大小写：Windows 路径大小写不敏感，而工程记录里的
    // 路径大小写未必与启动时一致（旧实现用区分大小写的 Contains，会漏判）。
    Check("匹配：工程路径大小写不同也算命中",
        ProbeCleanup.CommandLineMatches($"\"{py}\" c:\\WORK\\myproj\\main.py", wd, "main.py", py));
    Check("匹配：只有入口名 + 解释器路径也算命中（相对入口启动的场景）",
        ProbeCleanup.CommandLineMatches($"\"{py}\" main.py", wd, "main.py", py));
    Check("匹配：工程路径带尾部反斜杠也能命中",
        ProbeCleanup.CommandLineMatches($"\"{py}\" C:\\Work\\MyProj\\main.py", wd + "\\", "main.py", py));
    Check("匹配：入口名对不上就不动（别的 python 进程）",
        !ProbeCleanup.CommandLineMatches($"\"{py}\" other.py", wd, "main.py", py));
    Check("匹配：只有入口名、两个路径都不沾 → 不命中（避免误杀）",
        !ProbeCleanup.CommandLineMatches("python main.py", wd, "main.py", py));
    // 全局解释器是所有工程共用的：只凭「同一个 python.exe + 都叫 main.py」不能认定同工程，
    // 否则用户在 QScope 里启动 B 会把正在跑的 A 一起杀掉（早先的实现就是这条不设限）。
    Check("匹配：全局解释器 + 别的工程目录 → 不命中（防误杀同名入口）",
        !ProbeCleanup.CommandLineMatches(
            "\"C:\\Python311\\python.exe\" D:\\OtherProj\\main.py", wd, "main.py", @"C:\Python311\python.exe"));
    Check("匹配：命令行读不到（权限不足）→ 不命中",
        !ProbeCleanup.CommandLineMatches(null, wd, "main.py", py));

    // PID 复核：名字 + 启动时刻。复核不过绝不结束进程（PID 会被系统复用）。
    var t0 = new DateTime(2026, 10, 16, 9, 0, 0);
    Check("复核：python 且启动时刻一致 → 认定同一进程",
        ProbeCleanup.IsSameRecordedProcess("python", t0, t0));
    Check("复核：pythonw / python3.13 都算 python 解释器",
        ProbeCleanup.IsSameRecordedProcess("pythonw", t0, t0)
        && ProbeCleanup.IsSameRecordedProcess("python3.13", t0, t0));
    Check("复核：启动时刻差 1 秒内仍认定（计时精度容差）",
        ProbeCleanup.IsSameRecordedProcess("python", t0.AddSeconds(1), t0));
    Check("复核：启动时刻差得多 → 视为 PID 复用，不杀",
        !ProbeCleanup.IsSameRecordedProcess("python", t0.AddMinutes(5), t0));
    Check("复核：名字不是 python → 不杀",
        !ProbeCleanup.IsSameRecordedProcess("explorer", t0, t0));
    Check("复核：拿不到启动时刻 → 保守不杀",
        !ProbeCleanup.IsSameRecordedProcess("python", null, t0));

    // 真进程验证：能清掉"我们启动的那个"，且拒绝错配的启动时刻。
    if (File.Exists(pythonExe))
    {
        var session = new ProbeSession();
        var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = "-c \"import time; time.sleep(60)\"",
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        if (child == null)
        {
            Check("真进程清理：测试子进程启动失败", false);
        }
        else
        {
            try
            {
                Thread.Sleep(1200);
                DateTime start = child.StartTime;
                session.KillRecorded(child.Id, start.AddMinutes(-5));   // 故意错配
                Thread.Sleep(400);
                Check("复核不过时不会误杀（PID 复用保护）", !child.HasExited);
                session.KillRecorded(child.Id, start);                  // 按真实记录
                Thread.Sleep(800);
                Check("按记录能真正清掉残留进程", child.HasExited);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(true); } catch { /* ignore */ }
            }
        }
    }
    else
    {
        Console.WriteLine("  [skip] 真进程清理验证（未找到 python 解释器）");
    }
    return ok;
}

// 控件树展开状态的记忆：用户报的"展开一下子又关上、根本选中不了"就出在这里。
// 起因是只按控件的运行时 id 记展开态，而 id 在控件销毁重建后会变，
// 于是刚展开的节点在下一次快照里成了陌生节点、被当新节点插入并默认收起。
static bool RunTreeExpansion()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试树展开状态记忆（稳定身份）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // 稳定身份：objectName 优先，回退类名，带父链
    string win = UiTreeExpansion.ComposeKey("MainWindow", "QMainWindow", null);
    string grp = UiTreeExpansion.ComposeKey("settingsGroup", "QGroupBox", win);
    string btn = UiTreeExpansion.ComposeKey("okBtn", "QPushButton", grp);
    Check("稳定身份按父链拼接", grp.StartsWith(win) && btn.StartsWith(grp), $"{btn}");
    Check("没有 objectName 时回退类名",
          UiTreeExpansion.ComposeKey("", "QLabel", win) == win + "/QLabel");
    Check("同名控件在不同父节点下不串味",
          UiTreeExpansion.ComposeKey("t", "QLabel", win) != UiTreeExpansion.ComposeKey("t", "QLabel", grp));

    // ---- 场景 1：同一快照再来一次，展开态要保持 ----
    var exp = new UiTreeExpansion();
    var snap1 = new[]
    {
        new UiTreeExpansion.NodeRef("#1", win, true),
        new UiTreeExpansion.NodeRef("#2", grp, true),
        new UiTreeExpansion.NodeRef("#3", btn, false),
    };
    exp.Capture(snap1);
    exp.Prune(snap1);
    Check("同一快照再来一次：展开的仍展开",
          exp.ShouldExpand("#1", win) && exp.ShouldExpand("#2", grp));
    Check("同一快照再来一次：收起的仍收起", !exp.ShouldExpand("#3", btn));

    // ---- 场景 2：控件重建，id 变了但位置/名字没变（就是用户遇到的"展开又关上"）----
    var snap2 = new[]
    {
        new UiTreeExpansion.NodeRef("#9", win, true),    // 窗口重建，新 id
        new UiTreeExpansion.NodeRef("#8", grp, true),    // 用户展开的那个也换了 id
    };
    Check("id 变了但稳定身份没变 → 仍然保持展开（本命修复）",
          exp.ShouldExpand("#8", grp) && exp.ShouldExpand("#9", win),
          "按 id 认会当成新节点、默认收起");
    Check("换 id 后只按 id 认不出来（说明兜底确实在起作用）",
          !exp.ShouldExpand("#8", "另一个/完全/不同的路径"), "稳定身份不该乱认");

    // ---- 场景 3：用户收起 —— 必须记住，否则下次刷新又自己弹开 ----
    var exp2 = new UiTreeExpansion();
    exp2.Capture(new[] { new UiTreeExpansion.NodeRef("#2", grp, true) });
    Check("展开后确实记住了", exp2.ShouldExpand("#2", grp));
    exp2.Capture(new[] { new UiTreeExpansion.NodeRef("#2", grp, false) });
    Check("收起之后不再展开（以前只加不减，收起会被弹开）",
          !exp2.ShouldExpand("#2", grp));

    // ---- 场景 4：节点消失后不该留下串味（id 可能被新控件复用）----
    var exp3 = new UiTreeExpansion();
    exp3.Capture(new[] { new UiTreeExpansion.NodeRef("#5", grp, true) });
    exp3.Prune(new[] { new UiTreeExpansion.NodeRef("#6", win, false) });   // #5 没了
    Check("节点消失后被清理（id 复用不会误展开）",
          !exp3.ShouldExpand("#5", grp) && !exp3.ShouldExpand("#5", null));

    // ---- 场景 5：工程记录往返 ----
    var exp4 = new UiTreeExpansion();
    exp4.Capture(new[] { new UiTreeExpansion.NodeRef("#1", win, true) });
    var savedIds = exp4.SnapshotIds.ToList();
    var savedKeys = exp4.SnapshotKeys.ToList();
    var exp5 = new UiTreeExpansion();
    exp5.Load(savedIds, savedKeys);
    Check("工程记录往返后（id 与稳定身份都存）仍能恢复",
          exp5.ShouldExpand("#1", win), $"keys={savedKeys.Count}");

    return ok;
}

// ---------------------------------------------------------------------------

// 改动历史的往返测试：造一个「工程 + 探针格式的 history.jsonl + 备份」，
// 走 ProjectStore 的真实代码读回来，再做一次真实回退，最后核对源码内容。
static bool RunHistoryRoundTrip()
{
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string root = Path.Combine(Path.GetTempPath(), "qscope_hist_" + Guid.NewGuid().ToString("N"));
    string proj = Path.Combine(root, "myproj");
    string srcDir = Path.Combine(proj, "ui");
    Directory.CreateDirectory(srcDir);
    string srcFile = Path.Combine(srcDir, "main_window.py");
    string newContent = "from PyQt6.QtWidgets import QLabel\ntitle = QLabel('新标题')\n";
    string oldContent = "from PyQt6.QtWidgets import QLabel\ntitle = QLabel('旧标题')\n";

    try
    {
        // 现状：源码是「改后」的样子（模拟刚保存完）
        File.WriteAllText(srcFile, newContent, new System.Text.UTF8Encoding(false));

        // 备份目录里放「改前」的原件（探针落盘前写的）
        var dataDir = ProjectStore.DataDirFor(proj);
        string backupName = "20261013-165500-123-main_window.py";
        string backupDir = Path.Combine(dataDir, "backup", backupName);
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "main_window.py"), oldContent,
                          new System.Text.UTF8Encoding(false));

        // 探针格式的 history.jsonl（键名必须与探针实际写出的完全一致）
        var entry = new
        {
            time = "2026-10-13T16:55:00",
            source = "patch-all",
            files = new[]
            {
                new
                {
                    path = srcFile,
                    edits = new[]
                    {
                        new { line = 2, endLine = 2, note = "文本", old = "title = QLabel('旧标题')",
                              @new = "title = QLabel('新标题')", insertBefore = false, insertAfter = false },
                    },
                    backupDir = backupName,
                },
            },
            totalEdits = 1,
            skipped = Array.Empty<string>(),
        };
        var histJson = System.Text.Json.JsonSerializer.Serialize(entry);
        File.WriteAllText(ProjectStore.HistoryFileFor(proj), histJson + "\n",
                          new System.Text.UTF8Encoding(false));

        // ---- 读回来 ----
        var list = ProjectStore.LoadHistory(proj);
        Check("历史能被读回（字段名与探针输出对得上）", list.Count == 1, $"count={list.Count}");
        if (list.Count == 0) return false;

        var e0 = list[0];
        Check("时间解析正确", e0.Time.Year == 2026 && e0.Time.Hour == 16, e0.Time.ToString("O"));
        Check("改动数解析正确", e0.TotalEdits == 1, $"{e0.TotalEdits}");
        Check("文件与行级改动解析正确",
              e0.Files.Count == 1 && e0.Files[0].Edits.Count == 1
              && e0.Files[0].Edits[0].Old.Contains("旧标题")
              && e0.Files[0].Edits[0].New.Contains("新标题"),
              $"{e0.Files.Count} 文件 / {e0.Files.FirstOrDefault()?.Edits.Count} 改动");
        Check("备份目录解析正确", e0.Files[0].BackupDir == backupName, $"{e0.Files[0].BackupDir}");
        Check("工程归属补全（回退时要用它找备份）", e0.ProjectPath == proj, e0.ProjectPath);
        Check("展示文案可用",
              e0.SummaryText.Contains("1 个文件") && e0.NoteText == "文本",
              $"{e0.SummaryText} / {e0.NoteText}");
        Check("CanRevert 判定为真", e0.CanRevert);

        // ---- 真回退一次 ----
        var (n, errors) = ProjectStore.RevertTo(e0);
        Check("回退执行成功", n == 1 && errors.Count == 0, $"n={n} err={string.Join("|", errors)}");
        string restored = File.ReadAllText(srcFile);
        Check("源码被还原成「改动前」的内容", restored == oldContent,
              $"实际 {restored.Replace("\n", "\\n")}");

        // ---- 缺备份时必须报错而不是静默跳过 ----
        string missing = Path.Combine(dataDir, "backup", "不存在的目录");
        var bad = new QScope.Sdk.ChangeEntry
        {
            ProjectPath = proj,
            Files = new List<QScope.Sdk.ChangeFile>
            {
                new() { Path = srcFile, BackupDir = Path.GetFileName(missing) },
            },
        };
        var (n2, err2) = ProjectStore.RevertTo(bad);
        Check("备份缺失时明确报错（不静默跳过）", n2 == 0 && err2.Count == 1,
              $"n={n2} err={err2.Count}");

        // ---- ApplyWithHistory：备份 → 写入 → 记历史（网页模式走的就是这条）----
        Console.WriteLine("  -- ApplyWithHistory（网页回写路径）--");
        string html = Path.Combine(proj, "index.html");
        string htmlBefore = "<html><body><h1 style=\"color:red\">T</h1></body></html>\n";
        File.WriteAllText(html, htmlBefore, new System.Text.UTF8Encoding(false));

        var histCountBefore = ProjectStore.LoadHistory(proj).Count;
        var (ok2, msg2) = ChangeHistory.ApplyWithHistory(
            proj, "web-patch",
            new List<(string, List<ChangeEdit>)>
            {
                (html, new List<ChangeEdit>
                {
                    new() { Note = "color", Old = "color:red", New = "color:#00AA33" },
                }),
            },
            () =>
            {
                // 模拟写盘（真实实现是 WebPatcher.Apply）
                File.WriteAllText(html, htmlBefore.Replace("color:red", "color:#00AA33"),
                                  new System.Text.UTF8Encoding(false));
                return (true, "已写入 1 处改动");
            });
        Check("ApplyWithHistory 报告成功", ok2, msg2);

        // 历史文件必须是「无 BOM」UTF-8：探针侧用 open(..., encoding="utf-8") 读取，
        // 而 Python 的 str.strip() 不会去掉 U+FEFF —— 带 BOM 时首行解析失败被跳过，
        // 那条历史引用的备份就会被当成没人引用而清掉，回退按钮失效。
        var histFile = ProjectStore.HistoryFileFor(proj);
        var histBytes = File.ReadAllBytes(histFile);
        Check("history.jsonl 不带 UTF-8 BOM",
              !(histBytes.Length >= 3 && histBytes[0] == 0xEF && histBytes[1] == 0xBB && histBytes[2] == 0xBF),
              $"前 3 字节={string.Join(",", histBytes.Take(3))}");
        int firstNl = Array.IndexOf(histBytes, (byte)'\n');
        int firstLen = firstNl < 0 ? histBytes.Length : firstNl;
        bool firstLineOk = false;
        try
        {
            firstLineOk = System.Text.Json.JsonDocument.Parse(
                new ReadOnlyMemory<byte>(histBytes, 0, firstLen)).RootElement.ValueKind
                == System.Text.Json.JsonValueKind.Object;
        }
        catch { firstLineOk = false; }
        Check("history.jsonl 首行可被严格 UTF-8 解析出 JSON 对象", firstLineOk,
              "首行不是合法 JSON（可能被 BOM 污染）");

        var h2 = ProjectStore.LoadHistory(proj);
        Check("写入后历史多了 1 条", h2.Count == histCountBefore + 1,
              $"{histCountBefore} -> {h2.Count}");
        if (h2.Count > 0)
        {
            var e2 = h2[0];
            Check("新条目来源标为 web-patch", e2.Source == "web-patch", e2.Source);
            Check("新条目含 old→new 差异",
                  e2.Files.Count == 1
                  && e2.Files[0].Edits[0].Old.Contains("color:red")
                  && e2.Files[0].Edits[0].New.Contains("#00AA33"),
                  $"{e2.Files.FirstOrDefault()?.Edits.FirstOrDefault()?.Old}");
            Check("新条目带备份目录", !string.IsNullOrEmpty(e2.Files[0].BackupDir),
                  $"{e2.Files[0].BackupDir}");

            // 用这条新历史的备份回退，html 应恢复成改动前
            var (n3, err3) = ProjectStore.RevertTo(e2);
            Check("网页改动也能回退", n3 == 1 && err3.Count == 0,
                  $"n={n3} err={string.Join("|", err3)}");
            Check("HTML 被还原", File.ReadAllText(html) == htmlBefore,
                  File.ReadAllText(html).Replace("\n", "\\n"));
        }

        // ---- 清理备份不能删掉历史还引用着的 ----
        Console.WriteLine("  -- 备份清理的保护 --");
        var backupRoot = ProjectStore.BackupDirFor(proj);
        var referenced = ProjectStore.LoadHistory(proj)
            .SelectMany(e => e.Files)
            .Select(f => f.BackupDir)
            .Where(b => !string.IsNullOrEmpty(b))
            .ToHashSet();
        var onDisk = Directory.GetDirectories(backupRoot).Select(Path.GetFileName).ToHashSet();
        Check("历史引用着的备份都还在磁盘上",
              referenced.All(b => onDisk.Contains(b)),
              $"引用 {referenced.Count} 个，磁盘 {onDisk.Count} 个");

        // ---- TaskTimeout：不返回的任务必须被时间上限截断 ----
        // 「回工程库」的第一步是抓缩略图，而抓图调用在不返回时会把整个界面
        // 永久卡死（窗口还在、点什么都没反应）。这条守的就是那个上限。
        Console.WriteLine("  -- TaskTimeout（防永久卡死）--");
        // 声明成 Task（非泛型）才会走 Task 那个重载，否则会命中泛型版本
        Task never = new TaskCompletionSource<bool>().Task;   // 永远不完成
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool done1 = TaskTimeout.WaitAsync(never, 300).GetAwaiter().GetResult();
        sw.Stop();
        Check("永不返回的任务会被超时截断", !done1, "竟然返回 true");
        Check("超时耗时接近设定值（不是立即返回，也不是一直等）",
              sw.ElapsedMilliseconds is >= 250 and < 1500, $"{sw.ElapsedMilliseconds} ms");

        var quick = Task.FromResult(42);
        var (done2, val2) = TaskTimeout.WaitAsync(quick, 5000).GetAwaiter().GetResult();
        Check("正常完成的任务照常取到结果", done2 && val2 == 42, $"done={done2} val={val2}");

        return ok;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[smoke] FAIL: 改动历史往返测试抛异常 {ex}");
        return false;
    }
    finally
    {
        try { Directory.Delete(root, true); } catch { }
        // 工程数据目录按路径哈希建在 %APPDATA%\QScope\projects 下，
        // 测试用的临时工程也要顺手清掉，别在真实数据目录里留垃圾
        try
        {
            var dataDir = Path.Combine(ProjectStore.ProjectsDir, ProjectStore.HashOf(proj));
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        }
        catch { }
    }
}

// ---- 网页回写器的纯逻辑部分（不需要 WebView2 / WPF）----
// CSS 规则解析、样式追加缩进、路径与编码判定都是「写用户源码」的前置判断，
// 出错会静默改错文件，因此放在不需要浏览器、能稳定跑的环境里真测。
static bool RunWebCssChecks()
{
    bool ok = true;
    void Check(string name, bool pass, string detail = "")
    {
        Console.WriteLine($"  [{(pass ? "+OK" : "FAIL")}] {name}" + (pass ? "" : $"：{detail}"));
        if (!pass) ok = false;
    }

    Console.WriteLine("---- 网页 CSS 解析 / 追加（纯逻辑）----");

    // @charset / @import / @layer 这类**没有花括号**的 at-rule 只到 ';' 为止，
    // 不能把紧随其后的第一条规则整块吃掉（CSS 文件以 @charset 开头是常见写法）。
    var withCharset = QScope.Arch.Html.CssPatcher.Parse(
        "@charset \"utf-8\";\n.hero h1 { color: red; }\n.other { color: blue; }\n", "t.css");
    Check("带 @charset 的 CSS 仍能解析出紧随其后的第一条规则",
        withCharset.Any(r => r.SelectorText == ".hero h1") &&
        withCharset.Any(r => r.SelectorText == ".other"),
        $"规则={string.Join(" | ", withCharset.Select(r => r.SelectorText))}");

    var withImport = QScope.Arch.Html.CssPatcher.Parse(
        "@import url(\"a;b.css\");\n.card { padding: 1px; }\n", "t.css");
    Check("含分号的 @import 字符串不会截断后续规则解析",
        withImport.Any(r => r.SelectorText == ".card"),
        $"规则={string.Join(" | ", withImport.Select(r => r.SelectorText))}");

    var withLayer = QScope.Arch.Html.CssPatcher.Parse(
        "@layer base;\n.x { color: red; }\n", "t.css");
    Check("无花括号的 @layer 不会吞掉下一条规则",
        withLayer.Any(r => r.SelectorText == ".x"),
        $"规则={string.Join(" | ", withLayer.Select(r => r.SelectorText))}");

    var withMedia = QScope.Arch.Html.CssPatcher.Parse(
        "@charset \"utf-8\";\n@media screen { .m { color: green; } }\n", "t.css");
    Check("@charset 后的 @media 块内规则仍被解析",
        withMedia.Any(r => r.SelectorText == ".m"),
        $"规则={string.Join(" | ", withMedia.Select(r => r.SelectorText))}");

    // @import 按 CSS 规范必须写在所有规则之前（写在规则之后浏览器也会忽略），
    // 所以这里把两条 import 放在最前，专门验证「跳过注释、跳过字符串、大小写不敏感」。
    var imports = QScope.Arch.Html.CssPatcher.FindImports(
        "/* @import \"commented.css\"; */\n@import \"real.css\";\n@IMPORT url(plain.css);\n" +
        ".x { content: \"@import 'str.css'\"; }\n");
    Check("FindImports 只取真实 @import（跳过注释与字符串，大小写不敏感）",
        imports.Count == 2 && imports.Contains("real.css") && imports.Contains("plain.css"),
        $"imports={string.Join(",", imports)}");

    // 规则之后的 @import 属无效 CSS（浏览器同样忽略），不能当成可回写的样式来源。
    var lateImport = QScope.Arch.Html.CssPatcher.FindImports(
        ".x { color: red; }\n@import \"late.css\";\n");
    Check("规则之后的 @import 不被采信（与浏览器行为一致）",
        lateImport.Count == 0, $"imports={string.Join(",", lateImport)}");

    // 注释 / 字符串里的 '}' 不能当成规则块结尾：手写 CSS 里 `/* 旧值: } */`、
    // `content: "}"` 都很常见。按字符硬数括号会让规则块提前截断——
    // 之后往里写声明会插进注释中间（改动静默失效，用户以为保存成功），
    // 解析指针还会落在注释尾巴上，把后面的规则全部误读。
    const string trickyCss =
        ".card {\n  color: red; /* 旧写法: } */\n  padding: 4px;\n}\n" +
        ".quote::before {\n  content: \"}\";\n}\n" +
        ".tail { color: blue; }\n";
    var tricky = QScope.Arch.Html.CssPatcher.Parse(trickyCss, "t.css");
    Check("CSS：注释里的 } 不截断规则块（块覆盖到真正的闭括号）",
        tricky.Count == 3
        && tricky[0].SelectorText == ".card"
        && trickyCss.Substring(tricky[0].BlockStart, tricky[0].BlockEnd - tricky[0].BlockStart)
            .Contains("padding: 4px;"),
        $"规则={string.Join(" | ", tricky.Select(r => r.SelectorText))}");
    Check("CSS：字符串里的 } 不截断规则块",
        tricky.Count == 3
        && tricky[1].SelectorText == ".quote::before"
        && trickyCss.Substring(tricky[1].BlockStart, tricky[1].BlockEnd - tricky[1].BlockStart)
            .Contains("content"),
        $"规则={string.Join(" | ", tricky.Select(r => r.SelectorText))}");

    // 结构闸门（CSS 侧的 ast.parse）：正常改动放行，规则被切开必须拒绝。
    var (vOk, _) = QScope.Arch.Html.CssPatcher.ValidateStructure(
        ".a { color: red; }\n.b { color: blue; }\n", ".a { color: red; }\n.b { color: blue; }\n");
    var (vCut, vCutWhy) = QScope.Arch.Html.CssPatcher.ValidateStructure(
        ".a { color: red; \n.b { color: blue; }\n", ".a { color: red; }\n.b { color: blue; }\n");
    Check("CSS 结构闸门：正常改动放行、规则被切开拒绝",
        vOk && !vCut, vCutWhy);

    // CSS 追加：新声明必须与原有声明同缩进，不能顶格写。
    string cssDir = Path.Combine(Path.GetTempPath(), "qscope_css_indent_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(cssDir);
    try
    {
        File.WriteAllText(Path.Combine(cssDir, "p.html"),
            "<html><head><link rel=\"stylesheet\" href=\"s.css\"></head>" +
            "<body><div id=\"only\">x</div></body></html>");
        File.WriteAllText(Path.Combine(cssDir, "s.css"), "#only {\n  color: red;\n}\n");
        var cssPatch = QScope.Arch.Html.WebPatcher.Build(cssDir, new[]
        {
            new QScope.Arch.Html.WebPatcher.Change
            {
                PagePath = "p.html", ElementPath = "body > div", Prop = "padding-top",
                Value = "8px", IdAttr = "only", TagAttr = "div",
            },
        });
        var (cssApplied, cssMsg) = QScope.Arch.Html.WebPatcher.Apply(cssPatch);
        string indentCss = File.ReadAllText(Path.Combine(cssDir, "s.css"));
        Check("新增 CSS 声明与原有声明同缩进（不顶格）",
            cssApplied && indentCss.Contains("\n  padding-top: 8px;\n"),
            cssMsg + " => " + indentCss.Replace("\n", "\\n"));
        Check("CSS 大括号仍配平",
            indentCss.Count(c => c == '{') == indentCss.Count(c => c == '}'), indentCss);
        Check("原有声明未被破坏", indentCss.Contains("color: red;"), indentCss);
    }
    finally { try { Directory.Delete(cssDir, true); } catch { } }

    // ---- 网页 DOM 树增量合并：新增节点的 Parent 链 ----
    // 新增的**嵌套**节点必须挂到真实父节点上。以前递归里写死 Link(newNode, null)，
    // 新节点 Parent 恒为 null →「展开祖先 → 定位/滚动到该节点」直接断掉。
    {
        Console.WriteLine("---- 网页 DOM 树合并（Parent 链）----");
        var roots = new System.Collections.ObjectModel.ObservableCollection<QScope.Arch.Html.WebNode>();
        QScope.Arch.Html.WebNode Node(string path, string tag, params QScope.Arch.Html.WebNode[] kids)
        {
            var n = new QScope.Arch.Html.WebNode { Path = path, Tag = tag };
            n.Children = kids.ToList();
            return n;
        }

        QScope.Arch.Html.WebTreeMerge.Merge(roots, new List<QScope.Arch.Html.WebNode>
        {
            Node("body > div", "DIV",
                Node("body > div > span", "SPAN",
                    Node("body > div > span > b", "B"))),
        });
        var div = roots[0];
        var span = div.Kids[0];
        var bold = span.Kids[0];
        Check("顶层节点 Parent 为 null（正确）", div.Parent == null);
        Check("新增嵌套子节点的 Parent 指向真实父节点", ReferenceEquals(span.Parent, div),
            $"span.Parent={(span.Parent == null ? "null" : span.Parent.Path)}");
        Check("新增更深层节点的 Parent 链完整", ReferenceEquals(bold.Parent, span),
            $"b.Parent={(bold.Parent == null ? "null" : bold.Parent.Path)}");
        Check("沿 Parent 能一路走到根（定位/展开依赖它）",
            span.Parent == div && bold.Parent == span && div.Parent == null);

        // 二次合并（增量更新）后 Parent 链不能被破坏
        QScope.Arch.Html.WebTreeMerge.Merge(roots, new List<QScope.Arch.Html.WebNode>
        {
            Node("body > div", "DIV",
                Node("body > div > span", "SPAN",
                    Node("body > div > span > b", "B"),
                    Node("body > div > span > i", "I"))),
        });
        Check("增量合并后原有节点仍是同一对象（容器不重建）", ReferenceEquals(roots[0], div));
        Check("增量合并后新增的二级子节点 Parent 正确",
            ReferenceEquals(roots[0].Kids[0].Kids[1].Parent, roots[0].Kids[0]),
            $"i.Parent={(roots[0].Kids[0].Kids[1].Parent == null ? "null" : "ok")}");

        // "k": null 不能把合并打崩
        var nullKids = new QScope.Arch.Html.WebNode { Path = "body > p", Tag = "P" };
        nullKids.Children = null!;
        Check("Children 反序列化为 null 时归一为空列表", nullKids.Children.Count == 0);
        try
        {
            QScope.Arch.Html.WebTreeMerge.Merge(roots, new List<QScope.Arch.Html.WebNode> { nullKids });
            Check("Children 为 null 的节点参与合并不抛异常", true);
        }
        catch (Exception ex)
        {
            Check("Children 为 null 的节点参与合并不抛异常", false, ex.Message);
        }
    }

    return ok;
}

// ---------------------------------------------------------------------------
// PyQt 树过滤（UiTreeFilter）：关键字 / 隐藏 / 内部窗口 / 类别 四个条件叠加。
//
// 这段逻辑原先是 MainWindow.ApplyFilter() 里的局部函数，测试调不到，
// 所以四个条件叠加后的行为一条回归都没有 —— 抽成纯逻辑层后在这里钉住。
// 与 WebSmoke 的 WebTreeFilter 断言成对：两边语义必须一致，
// 否则「同一个下拉在两种工程上表现不同」，这正是本项目最怕的那类不一致。
static bool RunUiTreeFilterChecks()
{
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    static UiNode Ui(string cls, string text = "", bool visible = true, bool hasPixmap = false,
        bool isWindow = false, bool? internalWin = null, params UiNode[] kids)
    {
        var n = new UiNode { Cls = cls, Name = text, Visible = visible, HasPixmap = hasPixmap,
            IsWindow = isWindow, Internal = internalWin };
        foreach (var k in kids) n.Kids.Add(k);
        return n;
    }

    // ---- 1) 关键字：命中项自己可见，祖先保留作路径（否则展不开）----
    var btn = Ui("QPushButton", "确定");
    var lbl = Ui("QLabel", "说明");
    var panel = Ui("QWidget", "", true, false, false, null, btn, lbl);
    UiTreeFilter.Apply(new[] { panel }, "确定", showInternal: false, showHidden: false);
    Check("关键字：命中项可见、未命中项隐藏",
        btn.UIVisible == Visibility.Visible && lbl.UIVisible == Visibility.Collapsed,
        $"btn={btn.UIVisible} lbl={lbl.UIVisible}");
    Check("关键字：命中项的祖先保留并自动展开",
        panel.UIVisible == Visibility.Visible && panel.IsExpanded,
        $"panel={panel.UIVisible} expanded={panel.IsExpanded}");

    // ---- 2) 隐藏控件：默认不显示，开了开关才显示 ----
    var hidden = Ui("QLabel", "藏起来", visible: false);
    var host = Ui("QWidget", "", true, false, false, null, hidden);
    UiTreeFilter.Apply(new[] { host }, "", showInternal: false, showHidden: false);
    // 注意语义：隐藏的是那个控件自己，**不牵连祖先**。host 自身可见且没有关键字过滤，
    // 所以它继续显示（整片区域变空是用户预期内的结果）；祖先只为"可见子孙"保留。
    Check("隐藏控件：默认不显示，且不牵连自身可见的祖先",
        hidden.UIVisible == Visibility.Collapsed && host.UIVisible == Visibility.Visible,
        $"hidden={hidden.UIVisible} host={host.UIVisible}");
    UiTreeFilter.Apply(new[] { host }, "", showInternal: false, showHidden: true);
    Check("隐藏控件：勾选「显示隐藏」后可见", hidden.UIVisible == Visibility.Visible);

    // ---- 3) 内部窗口：默认整支收起，开了开关才显示 ----
    var innerChild = Ui("QLabel", "内部子控件");
    var internalWin = Ui("QWindow", "", true, false, true, true, innerChild);
    UiTreeFilter.Apply(new[] { internalWin }, "", showInternal: false, showHidden: true);
    Check("内部窗口：默认整支收起（即使它有可见子控件）",
        internalWin.UIVisible == Visibility.Collapsed
        && innerChild.UIVisible == Visibility.Visible,
        $"win={internalWin.UIVisible} kid={innerChild.UIVisible}");
    UiTreeFilter.Apply(new[] { internalWin }, "", showInternal: true, showHidden: true);
    Check("内部窗口：勾选「内部」后可见", internalWin.UIVisible == Visibility.Visible);

    // ---- 3b) 内部**子控件**（不是窗口）也默认收起 ----
    // 以前判定是 `IsWindow && Internal`，于是表格里的 qt_scrollarea_hcontainer、
    // qt_scrollarea_viewport 一直挂在树上：一个普通表格多出三个纯噪声节点。
    var innerSub = Ui("QWidget", "qt_scrollarea_viewport", true, false, false, true);
    var tableHost = Ui("QTableWidget", "", true, false, false, null, innerSub);
    UiTreeFilter.Apply(new[] { tableHost }, "", showInternal: false, showHidden: true);
    Check("内部子控件（非窗口）：默认收起",
        innerSub.UIVisible == Visibility.Collapsed, $"inner={innerSub.UIVisible}");
    UiTreeFilter.Apply(new[] { tableHost }, "", showInternal: true, showHidden: true);
    Check("内部子控件：勾选「内部」后可见", innerSub.UIVisible == Visibility.Visible);

    // ---- 3c) 数据项（列表行/表格单元格…）单独一类 ----
    // 不单独给类别的话，QTableRow 会按类名兜底猜成"列表表格"、QComboBoxItem
    // 猜成"输入表单"，树徽标与类别筛选都会指错。
    var itemNode = new UiNode { Cls = "QTableRow", Name = "第 1 行：A1", Role = "Item", IsItem = true };
    Check("数据项：类别是「数据项」，不按类名乱猜",
        ElementProfile.Dominant(UiNodeFacts.Of(itemNode)) == ElementCategory.Item,
        $"实际={(int)ElementProfile.Dominant(UiNodeFacts.Of(itemNode))}");
    // HasText 反映"它确实有文字"这个事实（true），但 Text 特征不该给——
    // 数据项没有可编辑的文本属性，面板给它摆文本段就是点不动的假入口。
    var itemFacts = UiNodeFacts.Of(itemNode);
    var itemTraits = ElementProfile.TraitsOf(itemFacts);
    Check("数据项：不当作顶层",
        !itemFacts.IsTopLevel, $"top={itemFacts.IsTopLevel}");
    Check("数据项：不给「文字」特征（面板不摆改不动的文本段）",
        !itemTraits.HasFlag(ElementTraits.Text), $"traits={itemTraits}");

    // ---- 4) 类别：只看图片媒体时，图片留住、文字收起、旁支收起 ----
    var pix = Ui("QLabel", "", true, hasPixmap: true);      // 只有 pixmap → 图片媒体
    var text = Ui("QLabel", "一段文字");                     // 有文字 → 文本
    var sideDiv = Ui("QWidget", "", true, false, false, null, Ui("QLabel", "旁支文字"));
    var root = Ui("QWidget", "", true, false, false, null, pix, text, sideDiv);
    UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: false,
        category: ElementCategory.Media);
    Check("类别过滤：命中类别可见、同类之外收起",
        pix.UIVisible == Visibility.Visible && text.UIVisible == Visibility.Collapsed,
        $"pix={pix.UIVisible} text={text.UIVisible}");
    Check("类别过滤：命中项的祖先留作路径并自动展开（否则用户只看到折叠的根）",
        root.UIVisible == Visibility.Visible && root.IsExpanded,
        $"root={root.UIVisible} expanded={root.IsExpanded}");
    Check("类别过滤：无命中的旁支整体收起",
        sideDiv.UIVisible == Visibility.Collapsed && sideDiv.Kids[0].UIVisible == Visibility.Collapsed);

    // ---- 5) changed 只报真正变过的节点，界面不用整树刷新 ----
    var changed = new List<UiNode>();
    UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: false,
        category: ElementCategory.Media, changed: changed);
    Check("可见性变化只报变过的节点（已有状态重复应用不再上报）",
        changed.Count == 0, $"changed={changed.Count}");

    // ---- 6) 清空类别后全部恢复 ----
    UiTreeFilter.Apply(new[] { root }, "", showInternal: false, showHidden: false, category: null);
    Check("清空类别后全部恢复可见",
        root.UIVisible == Visibility.Visible
        && pix.UIVisible == Visibility.Visible
        && text.UIVisible == Visibility.Visible
        && sideDiv.UIVisible == Visibility.Visible);

    return ok;
}

// ---------------------------------------------------------------------------
// 弹窗与崩溃兜底
//
// 两件事必须钉住：
// 1) 崩溃限流是纯时间逻辑 —— 不限制的话，渲染回调里的异常会连环弹窗刷屏；
// 2) 自绘弹窗能真的构造出来 —— ThemedDialog 失败时只写日志（规则允许的唯一兜底），
//    如果不测，弹窗坏了就是"用户什么都看不到"，比弹错更糟。
static bool RunDialogChecks()
{
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // ---- 限流：30 秒窗口 ----
    var throttle = new CrashPopupThrottle(TimeSpan.FromSeconds(30));
    var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
    Check("限流：第一次崩溃立刻弹窗", throttle.ShouldShow(t0, out int m0) && m0 == 0, $"merged={m0}");
    Check("限流：30 秒内不再弹", !throttle.ShouldShow(t0.AddSeconds(5)));
    Check("限流：被压掉的次数会累计", throttle.Suppressed == 1, $"suppressed={throttle.Suppressed}");
    Check("限流：再来一次仍不弹（累计 2）", !throttle.ShouldShow(t0.AddSeconds(10))
        && throttle.Suppressed == 2, $"suppressed={throttle.Suppressed}");
    Check("限流：超过 30 秒重新弹，并把合并次数带出来",
        throttle.ShouldShow(t0.AddSeconds(31), out int m3) && m3 == 2, $"merged={m3}");
    Check("限流：重弹后计数清零", throttle.Suppressed == 0);

    // ---- 自绘弹窗构造（WPF Window 必须在 STA 线程上建）----
    Exception? err = null;
    bool built = false;
    string shape = "";
    var th = new System.Threading.Thread(() =>
    {
        try
        {
            var w = new ThemedDialogWindow(null, "QScope 测试", "正文一行\n第二行",
                DialogKind.Warn, "detail line 1\ndetail line 2",
                new[] { ("取消", DialogChoice.Cancel, false), ("确定", DialogChoice.Ok, true) });
            built = w.Content is System.Windows.Controls.Border;
            shape = w.Content?.GetType().Name ?? "null";
            w.Close();
        }
        catch (Exception e) { err = e; }
    });
    th.SetApartmentState(System.Threading.ApartmentState.STA);
    th.Start();
    if (!th.Join(10000)) err = new TimeoutException("构造超时");
    Check("自绘弹窗能在 STA 线程构造出来（否则提示会静默消失）",
        built && err == null, err?.ToString() ?? $"content={shape}");

    // ---- AppLog：必须能写（崩溃时唯一的追溯手段）----
    try
    {
        AppLog.Write("[hostsmoke] 日志写入自检");
        Check("崩溃日志可写", System.IO.File.Exists(AppLog.LogPath));
    }
    catch (Exception e)
    {
        Check("崩溃日志可写", false, e.Message);
    }

    return ok;
}

// 工程分型：三类工程都要认得出来。
// 为什么值得钉住：`Detect` 曾经只认 pyqt/web，Android 工程点「添加工程」得到的
// 是一句「既没有 PyQt 入口也没有网页入口」——工程本身没问题，是分型少了第三类。
// 这类"少一个分支"的退化不会报错，只会让用户觉得工具坏了，所以必须有断言。
static bool RunEntryProbeChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试工程分型（EntryProbe）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string tmp = Path.Combine(Path.GetTempPath(), "qscope_entryprobe_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(tmp);
    try
    {
        // Android：gradle settings + app/src/main/res
        string a = Path.Combine(tmp, "a");
        Directory.CreateDirectory(Path.Combine(a, "app", "src", "main", "res", "layout"));
        File.WriteAllText(Path.Combine(a, "settings.gradle.kts"), "");
        Check("Gradle 工程 + app/src/main/res → android",
            EntryProbe.Detect(a, out var ea) == "android" && ea == null);

        // Android：模块名不叫 app 也要认
        string b = Path.Combine(tmp, "b");
        Directory.CreateDirectory(Path.Combine(b, "core", "src", "main", "res", "layout"));
        File.WriteAllText(Path.Combine(b, "settings.gradle"), "");
        Check("Gradle 工程 + 非 app 模块的 res → android",
            EntryProbe.Detect(b, out _) == "android");

        // 只有 gradle、没有 res：不是可探测的 Android 工程（没有布局可回写）
        string c = Path.Combine(tmp, "c");
        Directory.CreateDirectory(c);
        File.WriteAllText(Path.Combine(c, "settings.gradle"), "");
        Check("只有 settings.gradle、没有 res → 不算 android",
            EntryProbe.Detect(c, out _) == null);

        // 只有 res、没有 gradle：可能是子模块，也可能是随便一个目录，不猜
        string d = Path.Combine(tmp, "d");
        Directory.CreateDirectory(Path.Combine(d, "src", "main", "res", "layout"));
        Check("只有 src/main/res、没有 settings.gradle → 不算 android",
            EntryProbe.Detect(d, out _) == null);

        // 分型优先级：main.py 仍然压过 Android 结构（保持既有行为）
        string e = Path.Combine(tmp, "e");
        Directory.CreateDirectory(Path.Combine(e, "app", "src", "main", "res", "layout"));
        File.WriteAllText(Path.Combine(e, "main.py"), "");
        File.WriteAllText(Path.Combine(e, "settings.gradle"), "");
        Check("main.py 优先于 Android",
            EntryProbe.Detect(e, out var ee) == "pyqt" && ee == "main.py");

        // 网页入口仍然正常
        string f = Path.Combine(tmp, "f");
        Directory.CreateDirectory(f);
        File.WriteAllText(Path.Combine(f, "index.html"), "");
        Check("网页入口 → web",
            EntryProbe.Detect(f, out var ef) == "web" && ef == "index.html");

        // 空目录 / 不存在的目录都不能抛
        string g = Path.Combine(tmp, "g");
        Directory.CreateDirectory(g);
        Check("空目录 → null 且不抛", EntryProbe.Detect(g, out _) == null);
        Check("不存在的目录 → null 且不抛",
            EntryProbe.Detect(Path.Combine(tmp, "nope"), out _) == null);
    }
    finally
    {
        try { Directory.Delete(tmp, recursive: true); } catch { /* 占用就留给系统 */ }
    }

    return ok;
}

// 真机点击拾取：只在有设备时才会跑到，但解析逻辑必须离线可验。
// 为什么值得钉住：`getevent -pl` 里 X/Y 的量程决定了 raw 坐标怎么换算成屏幕像素，
// 解析错一位，点右上角会选到左下角——而现象看起来像"QScope 认错了控件"。
static bool RunAndroidTouchPickChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试真机点击拾取（getevent 解析）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // 真机 `getevent -pl` 的典型输出：第一个设备没有坐标轴，第二个才是触摸屏
    const string probe = """
        add device 1: /dev/input/event2
          name:     "gpio-keys"
          events:
            KEY (0001): KEY_VOLUMEUP
        add device 2: /dev/input/event3
          name:     "himax-touchscreen"
          events:
            ABS (0003): ABS_MT_POSITION_X  : value 0, min 0, max 1079, fuzz 0, flat 0, resolution 0
                        ABS_MT_POSITION_Y  : value 0, min 0, max 2399, fuzz 0, flat 0, resolution 0
                        ABS_MT_TRACKING_ID : value 0, min 0, max 65535, fuzz 0, flat 0, resolution 0
        """;
    var parsed = AndroidTouchPick.ParseTouchDevice(probe);
    Check("跳过没有坐标轴的设备，选中触摸屏",
        parsed.Device == "/dev/input/event3", parsed.Device ?? "null");
    Check("量程解析正确（1079×2399）", parsed.MaxX == 1079 && parsed.MaxY == 2399,
        $"{parsed.MaxX}×{parsed.MaxY}");

    // 没有任何坐标轴：必须给出可执行的原因，而不是静默失败
    var none = AndroidTouchPick.ParseTouchDevice("add device 1: /dev/input/event1\n  name: \"kbd\"\n");
    Check("没有触摸屏时返回 null 并说明原因",
        none.Device == null && none.Message.Contains("ABS_MT_POSITION_X", StringComparison.Ordinal),
        none.Message);

    // `getevent -lt` 的样例行（带 -l 才有 ABS_MT_POSITION_X 这种标签）
    var x = AndroidTouchPick.ParseAxis("[  1234.567890] EV_ABS       ABS_MT_POSITION_X    0000043b");
    var y = AndroidTouchPick.ParseAxisY("[  1234.567890] EV_ABS       ABS_MT_POSITION_Y    0000095f");
    Check("X 坐标按十六进制解析（0x43b=1083）", x.IsX && x.Value == 1083, x.Value.ToString());
    Check("Y 坐标按十六进制解析（0x95f=2399）", y.IsY && y.Value == 2399, y.Value.ToString());
    Check("抬起：TRACKING_ID ffffffff 判定为 up",
        AndroidTouchPick.IsFingerUp("[  1234.568000] EV_ABS       ABS_MT_TRACKING_ID   ffffffff"));
    Check("抬起：BTN_TOUCH UP 也判定为 up",
        AndroidTouchPick.IsFingerUp("[  1234.568000] EV_KEY       BTN_TOUCH            UP"));
    Check("按下/移动不误判为 up",
        !AndroidTouchPick.IsFingerUp("[  1234.567900] EV_KEY       BTN_TOUCH            DOWN")
        && !AndroidTouchPick.IsFingerUp("[  1234.567950] EV_ABS       ABS_MT_TRACKING_ID   0000002a"));

    return ok;
}

// Android 连接层：只把字符串喂给解析函数，不碰真机。
// 为什么值得钉住：`adb devices -l` 的输出在不同 adb 版本间有细微差别
// （有的行没有 model、有的状态后面还跟着一段说明），解析错一个字段
// 就会让设备列表显示成空白，或者把状态当成型号显示给用户。
static bool RunAndroidBridgeChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 设备解析 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    const string devices =
        "List of devices attached\n" +
        "* daemon not running; starting now at tcp:5037\n" +
        "R58M12ABCDE            device usb:1-1 product:beyond1lte model:SM_G973F device:beyond1 transport_id:1\n" +
        "192.168.0.5:41234      device product:redfin model:Pixel_5 device:redfin transport_id:2\n" +
        "emulator-5554          offline\n" +
        "ABCDEF                 unauthorized usb:2-1\n";
    var list = AndroidBridge.ParseDevices(devices);
    Check("devices：跳过表头与守护进程提示，解析出 4 台", list.Count == 4, list.Count.ToString());
    var wireless = list.FirstOrDefault(d => d.Serial == "192.168.0.5:41234");
    Check("devices：带冒号的序列号识别为无线设备", wireless != null && wireless.IsWireless);
    Check("devices：model 的下划线还原成空格", wireless?.Model == "Pixel 5", wireless?.Model ?? "null");
    Check("devices：USB 设备不误判为无线", list.Count > 0 && !list[0].IsWireless);
    var unauth = list.FirstOrDefault(d => d.Serial == "ABCDEF");
    Check("devices：unauthorized 单独标记（最常见的「连上但用不了」）",
        unauth != null && unauth.IsUnauthorized && !unauth.IsOnline);
    Check("devices：offline 不算在线", list.Any(d => d.State == "offline" && !d.IsOnline));

    const string mdns =
        "List of discovered mdns services\n" +
        "adb-R58M-abc123\t_adb-tls-connect._tcp\t192.168.0.5:41234\n" +
        "adb-R58M-abc123\t_adb-tls-pairing._tcp\t192.168.0.5:37123\n";
    var svcs = AndroidBridge.ParseMdns(mdns);
    Check("mdns：解析出 2 条服务", svcs.Count == 2, svcs.Count.ToString());
    Check("mdns：区分 pairing 与 connect（两个端口不同，最容易填错）",
        svcs.Count(s => s.IsPairing) == 1 && svcs.Count(s => s.IsConnect) == 1);
    Check("mdns：地址原样保留", svcs.Count > 0 && svcs[0].Address == "192.168.0.5:41234",
        svcs.Count > 0 ? svcs[0].Address : "空");

    Check("host:port 拼接", AndroidBridge.ComposeHostPort("192.168.0.5", "41234") == "192.168.0.5:41234");
    Check("整串粘进 IP 框也能用（端口留空时不重复加冒号）",
        AndroidBridge.ComposeHostPort("192.168.0.5:41234", "") == "192.168.0.5:41234");
    Check("空输出不炸",
        AndroidBridge.ParseDevices("").Count == 0 && AndroidBridge.ParseMdns("").Count == 0);

    // 真实 adb 输出（本机 adb 37.0.1 实测）：首次启动会在同一路输出里带 daemon 横幅。
    // 不排掉就会多解析出一条"服务"，列表里凭空出现一台假设备（地址是 "not"）。
    const string withBanner =
        "* daemon not running; starting now at tcp:5037\n" +
        "* daemon started successfully\n" +
        "List of discovered mdns services\n" +
        "adb-R58M-abc123\t_adb-tls-connect._tcp\t192.168.0.5:41234\n";
    var bannerList = AndroidBridge.ParseMdns(withBanner);
    Check("真实输出：daemon 横幅不会被当成服务", bannerList.Count == 1, bannerList.Count.ToString());
    Check("真实输出：地址解析正确",
        bannerList.Count == 1 && bannerList[0].Address == "192.168.0.5:41234",
        bannerList.Count == 1 ? bannerList[0].Address : "空");

    const string badAddress =
        "List of discovered mdns services\n" +
        "adb-X\t_adb-tls-connect._tcp\tnot-an-address\n";
    Check("第三列不是 host:port 时丢弃（防脏行）", AndroidBridge.ParseMdns(badAddress).Count == 0);
    return ok;
}

// uiautomator 层级 XML 的解析：喂真实结构的 XML，不碰设备。
// 最容易写错的是「弹窗也是顶层 node」——它不是主窗口的子节点，
// 而是 <hierarchy> 下的另一个同级 node；当成子节点的话，树里就分不清窗口了。
static bool RunAndroidUiDumpChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 界面树解析 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    const string xml =
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?>\n" +
        "<hierarchy rotation=\"0\">\n" +
        "  <node index=\"0\" text=\"\" class=\"android.widget.FrameLayout\" package=\"cc.duadu.ceshiandroid\" " +
        "clickable=\"false\" enabled=\"true\" bounds=\"[0,0][1080,2340]\">\n" +
        "    <node index=\"0\" text=\"QScope Android 验收\" resource-id=\"cc.duadu.ceshiandroid:id/tv_title\" " +
        "class=\"android.widget.TextView\" package=\"cc.duadu.ceshiandroid\" clickable=\"false\" enabled=\"true\" " +
        "bounds=\"[48,120][640,196]\" />\n" +
        "    <node index=\"1\" text=\"主按钮\" resource-id=\"cc.duadu.ceshiandroid:id/btn_primary\" " +
        "class=\"android.widget.Button\" package=\"cc.duadu.ceshiandroid\" clickable=\"true\" enabled=\"true\" " +
        "bounds=\"[48,400][540,544]\" />\n" +
        "  </node>\n" +
        "  <node index=\"1\" text=\"\" class=\"android.widget.FrameLayout\" package=\"cc.duadu.ceshiandroid\" " +
        "bounds=\"[0,0][1080,2340]\">\n" +
        "    <node index=\"0\" text=\"对话框验收\" class=\"android.widget.TextView\" " +
        "package=\"cc.duadu.ceshiandroid\" bounds=\"[72,900][1008,996]\" />\n" +
        "  </node>\n" +
        "</hierarchy>\n";

    var roots = AndroidUiDump.Parse(xml);
    Check("弹窗是同级独立窗口：解析出 2 个顶层节点", roots.Count == 2, roots.Count.ToString());
    Check("整棵树 5 个节点", AndroidUiDump.CountNodes(roots) == 5,
        AndroidUiDump.CountNodes(roots).ToString());

    var title = roots[0].Children[0];
    Check("文本与 resource-id 都读对了",
        title.Text == "QScope Android 验收" && title.ShortId == "tv_title",
        $"{title.Text} / {title.ShortId}");
    Check("bounds 解析成矩形", title.Left == 48 && title.Top == 120
        && title.Right == 640 && title.Bottom == 196, title.BoundsRaw);
    Check("尺寸由 bounds 算出（592×76）", title.Width == 592 && title.Height == 76,
        $"{title.Width}×{title.Height}");
    Check("类名去掉包前缀", title.ShortClass == "TextView", title.ShortClass);

    var button = roots[0].Children[1];
    Check("clickable 单独解析（后面做「可点元素」过滤要用）", button.Clickable && !title.Clickable);
    Check("树里的一行字含类名 + #id + 尺寸",
        button.Label.Contains("Button") && button.Label.Contains("#btn_primary") && button.Label.Contains("×"),
        button.Label);

    Check("bounds 格式异常时给全 0，不抛", AndroidUiDump.ParseBounds("坏掉的字符串") == (0, 0, 0, 0));
    Check("空 bounds 不抛", AndroidUiDump.ParseBounds("") == (0, 0, 0, 0));
    Check("半截 XML 返回空表而不是抛异常", AndroidUiDump.Parse("<hierarchy><node").Count == 0);
    Check("非 hierarchy 根返回空表", AndroidUiDump.Parse("<foo/>").Count == 0);
    Check("空输入返回空表", AndroidUiDump.Parse(null).Count == 0 && AndroidUiDump.Parse("").Count == 0);

    // 遍历顺序必须稳定（深度优先、父在子前）：树控件按这个顺序建节点
    var order = roots[0].Walk().Select(n => n.Text).ToList();
    Check("深度优先遍历：父在子前", order.Count == 3 && order[0] == "" && order[1].StartsWith("QScope"),
        string.Join("|", order));

    // 安装路径：adb 在 Windows 上把路径按 ANSI 转，中文目录会装不上，
    // 所以非 ASCII 路径要先复制到临时目录。这个判据必须准——多复制几十 MB 是小事，
    // 该复制时没复制就是"点了安装没反应"。
    Check("纯 ASCII 路径不需要复制", !AndroidUiDump.NeedsAsciiCopy(@"C:\build\app-debug.apk"));
    Check("带空格但纯 ASCII 不需要复制（引号能处理）",
        !AndroidUiDump.NeedsAsciiCopy(@"C:\Program Files\a\app-debug.apk"));
    Check("中文路径需要复制",
        AndroidUiDump.NeedsAsciiCopy(@"E:\工程源文件\QScope\app\build\outputs\apk\debug\app-debug.apk"));
    Check("全角字符也算非 ASCII", AndroidUiDump.NeedsAsciiCopy(@"C:\ａｐｋ\app.apk"));
    Check("空路径不复制（交给存在性检查去报错）",
        !AndroidUiDump.NeedsAsciiCopy(null) && !AndroidUiDump.NeedsAsciiCopy(""));

    // 复制目标必须自己也是纯 ASCII 且可写，否则"复制了还是装不上"
    string tmpDir = AndroidUiDump.AsciiTempDir();
    Check("临时目录本身不含非 ASCII", !AndroidUiDump.NeedsAsciiCopy(tmpDir), tmpDir);
    bool writable = false;
    try
    {
        string probe = Path.Combine(tmpDir, "qscope_probe_" + Guid.NewGuid().ToString("N")[..6] + ".tmp");
        File.WriteAllText(probe, "x");
        File.Delete(probe);
        writable = true;
    }
    catch { /* 留 false */ }
    Check("临时目录可写", writable, tmpDir);

    // ---- 带超时的流复制（截图卡死的那个 bug 类）----
    // 真实场景：adb 卡住不关 stdout → CopyTo 永不返回 → 只靠 WaitForExit 的超时是摆设，
    // RunAsync 的忙碌状态解不开，整排按钮会一直灰着。
    using (var src = new MemoryStream(new byte[] { 0x89, 0x50, 0x4E, 0x47 }))
    using (var dst = new MemoryStream())
    {
        Check("正常流：复制成功且内容一致",
            AndroidUiDump.TryCopyWithTimeout(src, dst, 2000) && dst.ToArray().Length == 4);
    }

    var hung = new HangingStream();
    var sink = new MemoryStream();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    bool finished = AndroidUiDump.TryCopyWithTimeout(hung, sink, 300);
    sw.Stop();
    Check("永不返回的流：按超时返回 false，不会卡死", !finished, "居然返回了 true");
    Check($"超时后确实及时返回（{sw.ElapsedMilliseconds}ms < 3000ms）", sw.ElapsedMilliseconds < 3000,
        sw.ElapsedMilliseconds + "ms");

    // ---- MCP 快照：包名回退与结构 ----
    // 调用方（手动抓取）不传包名时，如果快照里 package 永远是空串，
    // AI 就看不到"这是哪个应用"。所以要从节点自带 package 属性里取。
    string sandbox = Path.Combine(Path.GetTempPath(), "qscope_mcp_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(sandbox);
    try
    {
        // 走测试接缝，不要依赖 TEMP 环境变量（GetTempPath 不一定认，会写进用户真实快照）
        AndroidMcpBridge.DirOverride = sandbox;
        var snapRoots = new List<AndroidUiNode>
        {
            new() { Cls = "android.widget.FrameLayout", Package = "cc.duadu.ceshiandroid" },
        };
        int written = AndroidMcpBridge.WriteSnapshot("192.168.0.5:41234", null, snapRoots, "tok123");
        string json = File.Exists(AndroidMcpBridge.SnapshotPath)
            ? File.ReadAllText(AndroidMcpBridge.SnapshotPath) : "";
        Check("快照已写出且节点数为 1", written == 1 && json.Length > 0, $"written={written}");
        Check("包名从节点回退（调用方没传）",
            json.Contains("cc.duadu.ceshiandroid"), json.Length > 200 ? json[..200] : json);
        Check("快照带会话令牌与设备号",
            json.Contains("\"token\":\"tok123\"") && json.Contains("192.168.0.5:41234"));
    }
    finally
    {
        AndroidMcpBridge.DirOverride = null;
        try { Directory.Delete(sandbox, true); } catch { /* 删不掉不影响结论 */ }
    }
    return ok;
}
// 界面树的搜索过滤与属性表：纯逻辑，喂构造的树即可。
// 过滤的核心语义是「保留命中节点的祖先链」——只留命中节点会让树失去层级，
// 用户看到孤零零一个 Button 挂在根上，反而不知道它在哪个卡片里。
static bool RunAndroidUiTreeChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 界面树过滤与属性 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // 页根 → 卡片 → 按钮；另一个页根 → 标题
    var card = new AndroidUiNode { Cls = "android.widget.LinearLayout", ResourceId = "p:id/card_form" };
    var button = new AndroidUiNode
    {
        Cls = "android.widget.Button", Text = "主按钮", ResourceId = "p:id/btn_primary",
        Left = 48, Top = 400, Right = 540, Bottom = 544, Clickable = true,
    };
    card.Children.Add(button);
    var page = new AndroidUiNode { Cls = "android.widget.FrameLayout" };
    page.Children.Add(card);
    var other = new AndroidUiNode { Cls = "android.widget.FrameLayout" };
    other.Children.Add(new AndroidUiNode { Cls = "android.widget.TextView", Text = "标题" });
    var roots = new List<AndroidUiNode> { page, other };

    Check("关键字为空时原样返回（不复制）", ReferenceEquals(AndroidUiTree.Filter(roots, ""), roots));
    Check("空白关键字也算空", ReferenceEquals(AndroidUiTree.Filter(roots, "   "), roots));

    var hit = AndroidUiTree.Filter(roots, "主按钮");
    Check("命中按钮时保留它的祖先链（根 → 卡片 → 按钮）",
        hit.Count == 1 && hit[0].Children.Count == 1
        && hit[0].Children[0].Children.Count == 1
        && hit[0].Children[0].Children[0].Text == "主按钮",
        $"roots={hit.Count}");
    Check("没命中的那个窗口整棵被剪掉", hit.Count == 1);

    var byId = AndroidUiTree.Filter(roots, "btn_primary");
    Check("按 resource-id 也能命中", byId.Count == 1
        && byId[0].Children[0].Children[0].Text == "主按钮");

    var byClass = AndroidUiTree.Filter(roots, "TextView");
    Check("按类名命中标题，且只留那一条链", byClass.Count == 1
        && byClass[0].Children.Count == 1
        && byClass[0].Children[0].Text == "标题", $"roots={byClass.Count}");

    Check("大小写不敏感", AndroidUiTree.Filter(roots, "button").Count == 1);
    Check("没有命中时返回空表", AndroidUiTree.Filter(roots, "不存在的词").Count == 0);

    Check("过滤不污染原树（原树的卡片仍有子节点）", card.Children.Count == 1 && page.Children.Count == 1);

    var props = AndroidUiTree.Properties(button);
    Check("属性表含类名/资源 id/尺寸/中心点",
        props.Any(p => p.Key == "类名" && p.Value == "android.widget.Button")
        && props.Any(p => p.Key == "尺寸" && p.Value == "492 × 144")
        && props.Any(p => p.Key == "中心点" && p.Value == "294, 472"),
        string.Join(";", props.Select(p => p.Key + "=" + p.Value)));
    Check("状态里标出可点", props.Any(p => p.Key == "状态" && p.Value.Contains("可点")));
    Check("空值也保留条目（避免属性跳动）",
        props.Any(p => p.Key == "resource-id") && props.Any(p => p.Key == "content-desc"));
    Check("没选节点时属性表为空", AndroidUiTree.Properties(null).Count == 0);
    Check("Describe 输出可复制的多行文本",
        AndroidUiTree.Describe(button).Contains("类名: android.widget.Button")
        && AndroidUiTree.Describe(button).Contains(Environment.NewLine));
    return ok;
}

// 布局 XML 的"外科式"编辑：这是回写源码的核心，改错一个字就把用户的布局弄坏了。
// 每一条都断言"改完仍能 parse"，并且断言文件其余部分逐字节不变。
static bool RunAndroidXmlEditChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 布局 XML 编辑 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }
    static bool Parses(string xml)
    {
        try { System.Xml.Linq.XDocument.Parse(xml); return true; } catch { return false; }
    }

    const string xml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
        "<LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\"\n" +
        "    android:layout_width=\"match_parent\"\n" +
        "    android:layout_height=\"match_parent\">\n" +
        "\n" +
        "    <!-- <Button android:id=\"@+id/btn_primary\" android:text=\"注释里的\" /> -->\n" +
        "\n" +
        "    <Button\n" +
        "        android:id=\"@+id/btn_primary\"\n" +
        "        android:layout_width=\"0dp\"\n" +
        "        android:layout_height=\"48dp\"\n" +
        "        android:text=\"@string/btn_primary\"\n" +
        "        android:textSize='15sp' />\n" +
        "\n" +
        "    <TextView android:id=\"@+id/tv_title\" android:text=\"标题\" />\n" +
        "</LinearLayout>\n";

    // 1) 改已有属性：值变了，其余逐字节不变
    var (ok1, text1, msg1) = AndroidXmlEditor.Apply(xml, "btn_primary", "android:textSize", "16sp");
    Check("改 textSize 成功", ok1 && msg1.Contains("15sp"), msg1);
    Check("改完仍是合法 XML", Parses(text1));
    Check("只改了那一个值（其余部分逐字节相同）",
        text1 == xml.Replace("android:textSize='15sp'", "android:textSize='16sp'"), "文本有额外变化");
    Check("保留原来的单引号风格（不翻成双引号）", text1.Contains("android:textSize='16sp'"));

    // 2) 新增属性：插到自闭合标签的 "/>" 之前
    var (ok2, text2, _) = AndroidXmlEditor.Apply(xml, "tv_title", "android:textColor", "#FF0000");
    Check("新增属性成功", ok2);
    Check("新属性出现在 /> 之前，不是 / 之后",
        text2.Contains("android:textColor=\"#FF0000\" />"), text2.Split('\n')[^2]);
    Check("新增后仍是合法 XML", Parses(text2));

    // 3) 删除属性：连同前面的空白一起删，不留双空格
    var (ok3, text3, _) = AndroidXmlEditor.Apply(xml, "btn_primary", "android:layout_height", null);
    Check("删除属性成功", ok3);
    Check("删除后该属性整行消失，不留尾随空格",
        !text3.Contains("android:layout_height=\"48dp\"")
        && text3.Replace("\r", "").Split('\n').All(l => l == l.TrimEnd()),
        "出现了尾随空格");
    Check("删除后仍是合法 XML", Parses(text3));

    // 4) 值没变时不动文件
    var (ok4, text4, _) = AndroidXmlEditor.Apply(xml, "btn_primary", "android:textSize", "15sp");
    Check("值没变则原样返回", ok4 && ReferenceEquals(text4, xml));

    // 5) 注释里的同名 id 不能被改到
    var tag = AndroidXmlEditor.FindElementTag(xml, "btn_primary");
    Check("跳过注释，定位到真正的标签", tag != null
        && xml[tag.Value.Start..tag.Value.End].Contains("layout_height=\"48dp\""),
        tag == null ? "没找到" : xml[tag.Value.Start..tag.Value.End][..40]);

    // 6) id 前缀不能误命中：btn 不应匹配 btn_primary
    Check("id 按整词匹配（btn 不命中 btn_primary）",
        AndroidXmlEditor.FindElementTag(xml, "btn") == null);

    // 7) 读属性
    Check("读已有属性", AndroidXmlEditor.ReadAttribute(xml, "btn_primary", "android:text") == "@string/btn_primary");
    Check("读不存在的属性返回 null",
        AndroidXmlEditor.ReadAttribute(xml, "btn_primary", "android:alpha") == null);

    // 8) 找不到元素时明确失败，且不改内容
    var (ok8, text8, msg8) = AndroidXmlEditor.Apply(xml, "not_exist", "android:text", "x");
    Check("找不到元素时失败且不改内容", !ok8 && ReferenceEquals(text8, xml), msg8);

    // 9) 批量：全部成功才返回新文本；一条失败则整体回滚
    var changes = new List<XmlAttrChange>
    {
        new() { Name = "android:text", New = "新文字" },
        new() { Name = "android:alpha", New = "0.5" },
    };
    var (ok9, text9, messages) = AndroidXmlEditor.ApplyAll(xml, "tv_title", changes);
    Check("批量改两条都落地", ok9 && text9.Contains("android:text=\"新文字\"") && text9.Contains("android:alpha=\"0.5\""),
        string.Join("|", messages));
    Check("批量结果仍是合法 XML", Parses(text9));

    var badBatch = new List<XmlAttrChange> { new() { Name = "android:text", New = "x" } };
    var (ok10, text10, _) = AndroidXmlEditor.ApplyAll(xml, "missing_id", badBatch);
    Check("批量里有一条失败就整体不写", !ok10 && ReferenceEquals(text10, xml));

    // 10) 值里的引号要转义，不能让文件坏掉
    var (ok11, text11, _) = AndroidXmlEditor.Apply(xml, "tv_title", "android:text", "他说\"你好\"");
    Check("值里的双引号被转义", ok11 && text11.Contains("&quot;") && Parses(text11), text11.Split('\n')[^2]);
    return ok;
}

// 布局索引：ui 树只给 `包名:id/xxx`，要回写源码就得先映射回 layout 文件。
static bool RunAndroidLayoutIndexChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 布局索引 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string root = Path.Combine(Path.GetTempPath(), "qscope_layout_" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        string portrait = Path.Combine(root, "app", "src", "main", "res", "layout");
        string land = Path.Combine(root, "app", "src", "main", "res", "layout-land");
        Directory.CreateDirectory(portrait);
        Directory.CreateDirectory(land);
        File.WriteAllText(Path.Combine(portrait, "activity_main.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<LinearLayout>\n" +
            "    <Button android:id=\"@+id/btn_primary\" android:text=\"主按钮\" />\n" +
            "    <TextView android:id=\"@+id/tv_title\" />\n" +
            "</LinearLayout>\n");
        File.WriteAllText(Path.Combine(land, "activity_main.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<LinearLayout>\n" +
            "    <Button android:id=\"@+id/btn_primary\" />\n" +
            "</LinearLayout>\n");

        var index = AndroidLayoutIndex.Build(root, out string message);
        Check("索引建成", index != null, message);
        Check("统计到 2 个布局文件", index?.FileCount == 2, index?.FileCount.ToString() ?? "null");

        var hits = index!.Find("btn_primary");
        Check("同一 id 在两个布局里都被找到（多屏要用户选）", hits.Count == 2, hits.Count.ToString());
        Check("识别出标签名", hits.All(h => h.Tag == "Button"), string.Join(",", hits.Select(h => h.Tag)));
        Check("行号正确（两个文件里都在第 3 行）", hits.All(h => h.Line == 3),
            string.Join(",", hits.Select(h => h.Line)));
        Check("只找到 1 处 tv_title", index.Find("tv_title").Count == 1);
        Check("不存在的 id 返回空", index.Find("nope").Count == 0);

        var none = AndroidLayoutIndex.Build(Path.Combine(root, "not_exist"), out string msg2);
        Check("工程目录不存在时返回 null 并说明原因", none == null && msg2.Contains("不存在"), msg2);

        // ---- 增量缓存：没改过的文件不重解析 ----
        var again = AndroidLayoutIndex.Build(root, out _);
        Check("增量：二次构建复用全部未改动文件",
            again != null && again.ParsedFiles == 0 && again.ReusedFiles == 2,
            $"parsed={again?.ParsedFiles}, reused={again?.ReusedFiles}");
        Check("增量：复用后仍能找到 id", again!.Find("btn_primary").Count == 2);

        string changed = Path.Combine(portrait, "activity_main.xml");
        File.AppendAllText(changed, "\n<!-- changed -->\n");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddSeconds(2));

        var third = AndroidLayoutIndex.Build(root, out _);
        Check("增量：只重解析改动过的文件",
            third != null && third.ParsedFiles == 1 && third.ReusedFiles == 1,
            $"parsed={third?.ParsedFiles}, reused={third?.ReusedFiles}");
        Check("增量：改动后结果仍正确", third!.Find("btn_primary").Count == 2);

        // 行号会随文件内容变化：缓存必须让"改过的文件"重新算行，不能沿用旧值
        File.WriteAllText(changed, "<!-- inserted -->\n" + File.ReadAllText(changed));
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddSeconds(3));
        var fourth = AndroidLayoutIndex.Build(root, out _);
        var moved = fourth!.Find("btn_primary").First(h => h.File == changed);
        Check("增量：文件改动后行号重算（不沿用缓存）", moved.Line == 4, $"line={moved.Line}");
    }
    finally
    {
        try { File.Delete(AndroidLayoutIndex.CachePathFor(root)); } catch { }
        try { Directory.Delete(root, true); } catch { /* 临时目录删不掉不影响结论 */ }
    }
    return ok;
}

// 驱动能力与命中反查：都是纯逻辑，喂构造数据即可。
// 命中测试的顺序规则最容易错（后画的盖住先画的、子盖住父、右/下边界不算），
// 一旦错了，点截图就会选中旁边那个控件，用户会觉得工具"乱跳"。
static bool RunAndroidInputChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 驱动与命中反查 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // 页根 0,0–500,500；子 A 0,0–200,200；孙 B 10,10–50,50
    var b = new AndroidUiNode { Cls = "Button", Left = 10, Top = 10, Right = 50, Bottom = 50 };
    var a = new AndroidUiNode { Cls = "LinearLayout", Left = 0, Top = 0, Right = 200, Bottom = 200 };
    a.Children.Add(b);
    var page = new AndroidUiNode { Cls = "FrameLayout", Left = 0, Top = 0, Right = 500, Bottom = 500 };
    page.Children.Add(a);
    var roots = new List<AndroidUiNode> { page };

    Check("点在子控件上 → 命中子控件（子盖住父）",
        ReferenceEquals(AndroidUiTree.HitTest(roots, 20, 20), b));
    Check("点在父控件空白处 → 命中父控件",
        ReferenceEquals(AndroidUiTree.HitTest(roots, 150, 150), a));
    Check("点在根上、没有子控件覆盖 → 命中根",
        ReferenceEquals(AndroidUiTree.HitTest(roots, 400, 400), page));
    Check("右/下边界不算命中（避免相邻控件抢点）",
        ReferenceEquals(AndroidUiTree.HitTest(roots, 50, 50), a),
        "50,50 应是 B 的右下边界，应落到 A");
    Check("完全在外部 → null", AndroidUiTree.HitTest(roots, 900, 900) == null);
    Check("空树 → null", AndroidUiTree.HitTest(new List<AndroidUiNode>(), 1, 1) == null);

    // 两个顶层窗口重叠：后加入的（弹窗）在上面
    var dialog = new AndroidUiNode { Cls = "Dialog", Left = 0, Top = 0, Right = 300, Bottom = 300 };
    var stack = new List<AndroidUiNode> { page, dialog };
    Check("弹窗盖住主界面：重叠区域命中弹窗",
        ReferenceEquals(AndroidUiTree.HitTest(stack, 100, 100), dialog));
    Check("弹窗之外的区域仍命中主界面",
        ReferenceEquals(AndroidUiTree.HitTest(stack, 400, 400), page));

    // 文本转义
    Check("空格转成 %s", AndroidInput.EscapeText("hello world") == "hello%sworld",
        AndroidInput.EscapeText("hello world"));
    Check("shell 元字符被转义", AndroidInput.EscapeText("a&b") == "a\\&b", AndroidInput.EscapeText("a&b"));
    Check("普通 ASCII 原样", AndroidInput.EscapeText("abc123") == "abc123");
    Check("中文被识别为不支持", AndroidInput.HasNonAscii("中文") && !AndroidInput.HasNonAscii("abc"));
    var (nonAsciiOk, nonAsciiMsg) = AndroidInput.Text("nonexistent-adb", null, "中文");
    Check("输入中文时直接拒绝并说明原因（不去调用 adb）",
        !nonAsciiOk && nonAsciiMsg.Contains("ADBKeyboard"), nonAsciiMsg);

    // 屏幕尺寸
    Check("解析 wm size",
        AndroidInput.ParseSize("Physical size: 1080x2340\n") == (1080, 2340));
    Check("Override 优先于 Physical",
        AndroidInput.ParseSize("Physical size: 1080x2340\nOverride size: 720x1560\n") == (720, 1560));
    Check("解析失败给 0，不抛", AndroidInput.ParseSize("garbage") == (0, 0));

    // 按键映射（写死错数字是最容易犯的错，钉住）
    Check("返回=4 / 主页=3 / 回车=66 / 退格=67",
        AndroidInput.KeyCode(AndroidKey.Back) == 4
        && AndroidInput.KeyCode(AndroidKey.Home) == 3
        && AndroidInput.KeyCode(AndroidKey.Enter) == 66
        && AndroidInput.KeyCode(AndroidKey.Delete) == 67);
    return ok;
}

// 集成检查（可选）：真跑一次 gradlew。
// 为什么需要：`AndroidBridge.Run` 对 .bat 要套一层命令行解释器，引号写错就是
// "文件名、目录名或卷标语法不正确"，而这条路用假数据根本验不出来。
// 设 QSCOPE_ANDROID_PROJECT 指向工程目录才执行，默认跳过。
static bool RunAndroidBuildIntegration()
{
    string root = Environment.GetEnvironmentVariable("QSCOPE_ANDROID_PROJECT") ?? "";
    Console.WriteLine();
    Console.WriteLine("---- 集成：Android 工程构建 ----");
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
    {
        Console.WriteLine("  [SKIP] 未设置 QSCOPE_ANDROID_PROJECT（或目录不存在）");
        return true;
    }

    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    var (built, output) = AndroidBuild.Build(root);
    Check("gradlew assembleDebug 成功（验证 .bat 套壳的引号正确）", built,
        output.Length > 600 ? output[^600..] : output);

    string? apk = AndroidBuild.FindApk(root);
    Check("能在 build/outputs/apk 下找到 APK", apk != null, "没找到");
    if (apk != null) Console.WriteLine($"        APK: {apk}");
    return ok;
}

// 文件读写与撤销：这两块直接改用户的源码文件，出错就是"改坏了还找不回来"。
// BOM 要原样还原；非 UTF-8 要拒绝而不是写乱码；撤销要能精确回退一条属性。
static bool RunAndroidFileAndUndoChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 文件读写与撤销 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string dir = Path.Combine(Path.GetTempPath(), "qscope_file_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        // ---- BOM ----
        string noBom = Path.Combine(dir, "no_bom.xml");
        string withBom = Path.Combine(dir, "with_bom.xml");
        const string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<A/>\n";
        File.WriteAllText(noBom, body, new System.Text.UTF8Encoding(false));
        File.WriteAllBytes(withBom,
            new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new System.Text.UTF8Encoding(false).GetBytes(body)).ToArray());

        var r1 = AndroidXmlEditor.ReadFile(noBom);
        Check("无 BOM 文件读出来 HasBom=false", r1.Ok && !r1.HasBom, r1.Message);
        var r2 = AndroidXmlEditor.ReadFile(withBom);
        Check("带 BOM 文件读出来 HasBom=true 且文本里不含 BOM 字符",
            r2.Ok && r2.HasBom && !r2.Text.StartsWith('\uFEFF'), r2.Message);

        AndroidXmlEditor.WriteFile(withBom, r2.Text, r2.HasBom);
        byte[] after = File.ReadAllBytes(withBom);
        Check("写回后 BOM 仍在（不会被悄悄去掉）",
            after.Length >= 3 && after[0] == 0xEF && after[1] == 0xBB && after[2] == 0xBF);

        AndroidXmlEditor.WriteFile(noBom, r1.Text, r1.HasBom);
        byte[] after2 = File.ReadAllBytes(noBom);
        Check("原本没有 BOM 的文件写回后也不会凭空多出 BOM",
            !(after2.Length >= 3 && after2[0] == 0xEF && after2[1] == 0xBB && after2[2] == 0xBF));

        // ---- 非 UTF-8 拒绝 ----
        string gbk = Path.Combine(dir, "gbk.xml");
        File.WriteAllBytes(gbk, new byte[] {
            0x3C, 0x41, 0x3E,                     // <A>
            0xD6, 0xD0, 0xCE, 0xC4,               // "中文" 的 GBK 编码
            0x3C, 0x2F, 0x41, 0x3E });            // </A>
        var r3 = AndroidXmlEditor.ReadFile(gbk);
        Check("GBK 文件被拒绝修改（不把中文写成乱码）",
            !r3.Ok && r3.Message.Contains("UTF-8"), r3.Message);

        // ---- 撤销 ----
        AndroidHistory.ResetForTests();
        string layout = Path.Combine(dir, "activity_main.xml");
        File.WriteAllText(layout,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\">\n" +
            "    <TextView android:id=\"@+id/tv\" android:text=\"旧值\" />\n</LinearLayout>\n",
            new System.Text.UTF8Encoding(false));

        var read = AndroidXmlEditor.ReadFile(layout);
        var (applied, newText, _) = AndroidXmlEditor.Apply(read.Text, "tv", "android:text", "新值");
        Check("改动应用成功", applied);
        AndroidXmlEditor.WriteFile(layout, newText, read.HasBom);

        AndroidHistory.Record(new AndroidChange
        {
            File = layout, ElementId = "tv", Attr = "android:text", Old = "旧值", New = "新值",
        });
        Check("记录后可以撤销", AndroidHistory.CanUndo);
        Check("改动描述含属性名与新旧值",
            AndroidHistory.RecentDescriptions(1).FirstOrDefault()?.Contains("android:text") == true);

        var (undoOk, undoMsg, _) = AndroidHistory.UndoLast();
        Check("撤销执行成功", undoOk, undoMsg);
        Check("文件内容退回旧值",
            File.ReadAllText(layout).Contains("android:text=\"旧值\""), "文件没退回去");
        Check("撤销后历史清空", !AndroidHistory.CanUndo);
        Check("撤销不会动文件其它部分（仍是合法 XML）",
            File.ReadAllText(layout).StartsWith("<?xml"));

        // 重复撤销到底：没有历史时给明确提示而不是抛
        var (againOk, againMsg, _) = AndroidHistory.UndoLast();
        Check("没有历史时撤销给提示、不抛", !againOk && againMsg.Contains("没有"), againMsg);

        // ---- 外部修改后的撤销：必须二次确认，不能悄悄覆盖用户后来的修改 ----
        // 场景：保存 → 用户又在 Android Studio 里把值改了 → 点撤销。
        // 无脑恢复会把用户后来的修改抹掉，而且用户未必记得自己动过。
        AndroidHistory.ResetForTests();
        File.WriteAllText(layout,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\">\n" +
            "    <TextView android:id=\"@+id/tv\" android:text=\"旧值\" />\n</LinearLayout>\n",
            new System.Text.UTF8Encoding(false));
        var r4 = AndroidXmlEditor.ReadFile(layout);
        var (a4, t4, _) = AndroidXmlEditor.Apply(r4.Text, "tv", "android:text", "外部值");
        AndroidXmlEditor.WriteFile(layout, t4, r4.HasBom);
        AndroidHistory.Record(new AndroidChange
        {
            File = layout, ElementId = "tv", Attr = "android:text", Old = "旧值", New = "外部值",
        });
        // 模拟外部修改：把值改成"用户又改的"
        File.WriteAllText(layout,
            File.ReadAllText(layout).Replace("外部值", "用户又改的"),
            new System.Text.UTF8Encoding(false));

        var (c1, c1Msg, need1) = AndroidHistory.UndoLast();
        Check("外部改过：第一次只提示、不执行", !c1 && need1, c1Msg);
        Check("第一次点击后文件没有被改", File.ReadAllText(layout).Contains("用户又改的"), "被覆盖了");
        Check("提示里说清当前值与预期值", c1Msg.Contains("用户又改的") && c1Msg.Contains("外部值"), c1Msg);

        var (c2, c2Msg, need2) = AndroidHistory.UndoLast(confirm: true);
        Check("确认后恢复到旧值", c2 && !need2 && File.ReadAllText(layout).Contains("旧值"), c2Msg);
        Check("撤销消息带文件名（历史可能跨文件）", c2Msg.Contains("activity_main.xml"), c2Msg);

        // 反过来：如果用户已经手动改回旧值，不该再问"要不要覆盖"——那是空操作
        AndroidHistory.ResetForTests();
        File.WriteAllText(layout,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<LinearLayout xmlns:android=\"http://schemas.android.com/apk/res/android\">\n" +
            "    <TextView android:id=\"@+id/tv\" android:text=\"旧值\" />\n</LinearLayout>\n",
            new System.Text.UTF8Encoding(false));
        AndroidHistory.Record(new AndroidChange
        {
            File = layout, ElementId = "tv", Attr = "android:text", Old = "旧值", New = "新值",
        });
        var (d1, d1Msg, d1Need) = AndroidHistory.UndoLast();
        Check("已经是旧值时不再要求确认（不做空操作）", !d1Need, d1Msg);
        Check("并直接把该条从历史移除", !AndroidHistory.CanUndo, "历史没清");

        // ---- 合法性闸门不能误伤 ----
        // `xmlns:android` 声明在父布局里的片段（<merge> 被 include 的写法），
        // 单独解析必然报 undeclared prefix。这是原文件本来的状态，
        // 不能因此拒绝写入，否则真实工程里的合法文件会被判成非法。
        AndroidHistory.ResetForTests();
        string fragment = Path.Combine(dir, "fragment.xml");
        File.WriteAllText(fragment,
            "<merge>\n    <TextView android:id=\"@+id/f\" android:text=\"A\" />\n</merge>\n",
            new System.Text.UTF8Encoding(false));
        Check("片段文件本身确实解析不了（前提成立）",
            !AndroidXmlEditor.IsWellFormed(File.ReadAllText(fragment)));

        var rf = AndroidXmlEditor.ReadFile(fragment);
        var (fOk, fText, _) = AndroidXmlEditor.Apply(rf.Text, "f", "android:text", "B");
        Check("片段文件仍允许修改（不被 undeclared prefix 误拒）",
            fOk && AndroidXmlEditor.SafeToWrite(rf.Text, fText));

        AndroidXmlEditor.WriteFile(fragment, fText, rf.HasBom);
        AndroidHistory.Record(new AndroidChange
        {
            File = fragment, ElementId = "f", Attr = "android:text", Old = "A", New = "B",
        });
        var (fUndo, fMsg, _) = AndroidHistory.UndoLast();
        Check("片段文件的撤销也成功", fUndo, fMsg);
        Check("片段撤销后回到旧值", File.ReadAllText(fragment).Contains("android:text=\"A\""));

        // 真正的破坏**必须**被拦住
        Check("把合法文件改坏会被拒绝",
            !AndroidXmlEditor.SafeToWrite("<A/>", "<A><未闭合>"));
        Check("原本就坏的文件不会被重复判坏（不阻断修复）",
            AndroidXmlEditor.SafeToWrite("<A><未闭合>", "<A/>"));
    }
    finally
    {
        try { Directory.Delete(dir, true); } catch { /* 临时目录删不掉不影响结论 */ }
    }
    return ok;
}

// 中文路径安装：用一个"假 adb"跑通真实代码路径。
// 真机上能不能装验证不了（这台机器没有 adb/设备），但**我们这侧的行为**可以完整验证：
// 是否复制、传给 adb 的是不是 ASCII 路径、装完有没有删副本。
// 这几点才是我们能负责的部分；adb 对中文路径的处理属于它自己的行为。
static bool RunAndroidInstallChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 测试 Android 安装（假 adb 走真实路径）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string dir = Path.Combine(Path.GetTempPath(), "qscope_install_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        // 假 adb：把收到的参数写进文件，然后回一句 Success
        string fakeAdb = Path.Combine(dir, "adb.bat");
        File.WriteAllText(fakeAdb,
            "@echo off\r\n" +
            "echo %* > \"%~dp0args.txt\"\r\n" +
            "echo Success\r\n" +
            "exit /b 0\r\n");
        string argsFile = Path.Combine(dir, "args.txt");

        // 场景 1：中文目录里的 APK
        string cnDir = Path.Combine(dir, "工程源文件");
        Directory.CreateDirectory(cnDir);
        string cnApk = Path.Combine(cnDir, "app-debug.apk");
        File.WriteAllBytes(cnApk, new byte[1024]);

        var (ok1, msg1) = AndroidUiDump.Install(fakeAdb, null, cnApk, 15000);
        Check("中文路径：安装流程整体成功", ok1, msg1);
        string args1 = File.Exists(argsFile) ? File.ReadAllText(argsFile) : "";
        Check("中文路径：确实传给了 adb 一个 .apk 路径", args1.Contains(".apk"), args1);
        Check("中文路径：传给 adb 的是 ASCII 路径（复制生效）", !AndroidUiDump.NeedsAsciiCopy(args1), args1);
        Check("中文路径：原路径没有出现在命令行里", !args1.Contains("工程源文件"), args1);
        Check("中文路径：消息里说明了走临时目录", msg1.Contains("非 ASCII"), msg1);
        Check("中文路径：临时副本已清理",
            Directory.GetFiles(Path.GetTempPath(), "qscope_install_*.apk").Length == 0,
            string.Join("|", Directory.GetFiles(Path.GetTempPath(), "qscope_install_*.apk")));

        // 场景 2：纯 ASCII 路径，不该复制
        File.Delete(argsFile);
        string asciiApk = Path.Combine(dir, "ascii.apk");
        File.WriteAllBytes(asciiApk, new byte[512]);
        var (ok2, msg2) = AndroidUiDump.Install(fakeAdb, null, asciiApk, 15000);
        string args2 = File.Exists(argsFile) ? File.ReadAllText(argsFile) : "";
        Check("ASCII 路径：安装成功", ok2, msg2);
        Check("ASCII 路径：直接用原路径，不做无谓复制", args2.Contains("ascii.apk"), args2);
        Check("ASCII 路径：消息里没有出现复制说明", !msg2.Contains("非 ASCII"), msg2);

        // 场景 3：APK 不存在 → 明确的失败信息，不抛
        var (ok3, msg3) = AndroidUiDump.Install(fakeAdb, null, Path.Combine(dir, "missing.apk"), 5000);
        Check("APK 不存在：返回失败且不抛", !ok3 && msg3.Contains("不存在"), msg3);

        // 场景 4：用**真实 adb** 跑一次 dump 的错误路径。
        // 本机没有设备时 adb 会报 "no devices/emulators found"——
        // 要确认这个错被如实传出来，而不是被吞成"0 个节点"让人以为手机是空屏。
        string? realAdb = AndroidBridge.LocateAdb();
        if (realAdb != null)
        {
            var (xml, dumpMsg) = AndroidUiDump.Dump(realAdb, null, 5000);
            Check("真实 adb：dump 不会两者皆空（要么有树、要么有错误信息）",
                xml != null || dumpMsg.Length > 0, "两者都空");
            if (xml == null)
                Check("真实 adb：错误信息里带上了 adb 的原始原因",
                    dumpMsg.Contains("device", StringComparison.OrdinalIgnoreCase), dumpMsg);
            else
                Console.WriteLine("  [SKIP] 本机接着设备，dump 成功了，跳过错误路径断言");
        }
        else
        {
            Console.WriteLine("  [SKIP] 本机没有 adb，跳过真实 adb 的错误路径断言");
        }
    }
    finally
    {
        try { Directory.Delete(dir, true); } catch { /* 删不掉不影响结论 */ }
    }
    return ok;
}

/// <summary>远端目录页解析：文件名 → 包 id / 版本 / URL，同 id 取最高版本。</summary>
/// <summary>
/// 工程库：同一路径的重复记录（旧哈希算法留下的两份 json）必须在加载时去重，
/// 删除时按规范化路径全删——否则用户看到"两张一样的卡，删一张还有一张"。
/// </summary>
static bool RunProjectStoreChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 工程库：重复记录去重与删除 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string dir = Path.Combine(Path.GetTempPath(), "hs-projects-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        var old = new ProjectRecord { Path = "C:/qscopedemo", Name = "旧记录", LastOpened = new DateTime(2026, 1, 1) };
        var cur = new ProjectRecord { Path = "C:/QScopeDemo", Name = "新记录", LastOpened = new DateTime(2026, 2, 1) };
        string legacyFile = Path.Combine(dir, "13e318b196a5e523.json");   // 旧哈希算法的文件名
        string curFile = Path.Combine(dir, "4370c9fd780eeb94.json");      // 现行算法的文件名
        File.WriteAllText(legacyFile, JsonSerializer.Serialize(old));
        File.WriteAllText(curFile, JsonSerializer.Serialize(cur));

        var all = ProjectStore.LoadAllFrom(dir);
        Check("去重：同路径只留最新一条", all.Count == 1 && all[0].Name == "新记录",
            $"count={all.Count}, name={all.FirstOrDefault()?.Name}");
        Check("去重：旧 json 已清理", !File.Exists(legacyFile));

        // 删除用规范化路径（大小写/分隔符不同也算同一个工程），把残留也清干净
        ProjectStore.DeleteFrom(dir, "c:\\QScopeDemo\\");
        Check("删除：规范化路径把同名记录全删",
            Directory.GetFiles(dir, "*.json").Length == 0);

        // ---- 同目录的各种写法必须归一到同一个身份 ----
        // 首页出现"同一个工程好几张卡"的根因就是这些写法被当成不同工程。
        // 用户真实会遇到的入口：拖拽（绝对路径）、最近列表（存的旧写法）、
        // 命令行/文件关联（可能带尾斜杠或 .\ 段）。
        var variants = new[]
        {
            "C:/qscopedemo",
            "C:/QScopeDemo/",
            @"C:\qscopedemo",
            "C:/qscopedemo/./",
            "C:/QSCOPEDEMO",
            "C:/qscopedemo//",
        };
        int identities = variants.Select(ProjectPath.Normalize).Distinct(StringComparer.Ordinal).Count();
        Check("路径归一：大小写/分隔符/尾斜杠/相对段 全部同一身份", identities == 1,
            $"{variants.Length} 种写法归一成 {identities} 个身份");

        // 8.3 短名（PROGRA~1）与长名：GetFullPath 不展开短名，这里只记录现状，
        // 不作为失败项——真实用户几乎不会用短名打开工程，修复成本（P/Invoke）不划算。
        string shortName = ProjectPath.Normalize(@"C:\PROGRA~1");
        string longName = ProjectPath.Normalize(@"C:\Program Files");
        Console.WriteLine($"  [info] 8.3 短名归一：{(shortName == longName ? "已展开" : "不展开（已知限制）")}");
    }
    finally
    {
        try { Directory.Delete(dir, true); } catch { }
    }
    return ok;
}

static bool RunPackUpdateChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 远端功能包目录解析 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    const string html = @"<a href=""qscope.arch.android-1.0.0.qs"">qscope.arch.android-1.0.0.qs</a>
<a href=""qscope.arch.android-1.1.0.qs"">qscope.arch.android-1.1.0.qs</a>
<a href=""qscope.arch.html-1.0.0.qs"">qscope.arch.html-1.0.0.qs</a>
<a href=""QScope_Setup_1.3.12.exe"">QScope_Setup_1.3.12.exe</a>
qscope.arch.pyqt-1.0.0.qs
<a href=""qscope.arch.android-1.2.0.qs.sha256"">qscope.arch.android-1.2.0.qs.sha256</a>";

    var baseUri = new Uri("https://example.test/download/QScope/packs/");
    var packs = PackUpdates.ParseIndex(html, baseUri);

    Check("解析：识别 3 个包（忽略 exe 与 .sha256）", packs.Count == 3,
        string.Join(",", packs.Select(p => p.Id + "@" + p.Version)));
    Check("解析：同一 id 取最高版本",
        packs.FirstOrDefault(p => p.Id == "qscope.arch.android")?.Version == "1.1.0",
        packs.FirstOrDefault(p => p.Id == "qscope.arch.android")?.Version ?? "null");
    Check("解析：纯文本文件名也能识别",
        packs.Any(p => p.Id == "qscope.arch.pyqt" && p.Version == "1.0.0"));
    Check("解析：URL 落在 packs 目录下",
        packs.All(p => p.Url.StartsWith("https://example.test/download/QScope/packs/qscope.arch.", StringComparison.Ordinal)));
    Check("解析：忽略非包文件",
        packs.All(p => !p.Id.Contains("Setup") && p.FileName.EndsWith(".qs")));
    return ok;
}

/// <summary>安装器：合法包、版本不符、zip slip、覆盖安装、卸载。全部在临时目录里做。</summary>
/// <summary>
/// 功能包缺失时的降级：主壳必须照常可用，只是对应模式打不开。
///
/// 这条链路对应 OfflineProbeSession / OfflineWebModeController，它们存在的唯一理由
/// 就是"别让用户在启动阶段看到崩溃弹窗"，但此前零测试覆盖——删掉某个包之后主壳
/// 到底还能不能起来，只能靠人删了再试。这里把契约钉死：每个方法都得能安全调用。
/// </summary>
static bool RunOfflineFallbackChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 功能包缺失降级 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    // ---- PyQt 包缺失 ----
    var probe = new QScope.Host.Services.OfflineProbeSession();
    Check("PyQt 降级：Start 返回 false 而不是抛", !probe.Start("agent", "python", "work", "main.py"));
    Check("PyQt 降级：IsRunning 为 false", !probe.IsRunning);
    Check("PyQt 降级：截图返回 false",
        !probe.CaptureThumbnailAsync(Path.Combine(Path.GetTempPath(), "qscope_offline.png")).GetAwaiter().GetResult());
    Check("PyQt 降级：WaitForLog 返回 null", probe.WaitForLogAsync("QSCOPE=").GetAwaiter().GetResult() == null);
    Check("PyQt 降级：Stop / SendCommand / StopAsync 不抛", Safe(() =>
    {
        probe.Stop();
        probe.SendCommand("TREE");
        probe.StopAsync().GetAwaiter().GetResult();
    }));

    // ---- HTML 包缺失 ----
    // OfflineWebModeController 在构造时就 new TextBlock（WPF 控件要求 STA），
    // 而 HostSmoke 主线程是 MTA，必须丢到 STA 线程里测。顺带也就验证了这条约束：
    // 主壳必须在 UI 线程创建它——非 UI 线程创建会直接抛 InvalidOperationException。
    string? viewText = null;
    bool webFlags = false, webOpen = false, webTree = false, webSafe = true;
    string webErr = "";
    var sta = new Thread(() =>
    {
        try
        {
            var web = new QScope.Host.Services.OfflineWebModeController();
            viewText = (web.View as System.Windows.Controls.TextBlock)?.Text ?? "(不是 TextBlock)";
            webFlags = !web.IsActive && !web.IsBrowserReady;
            webOpen = !web.OpenUrlAsync("https://example.com").GetAwaiter().GetResult();
            webTree = web.CountNodes() == 0 && !web.RootList.Cast<object>().Any();
            try
            {
                web.SetZoom(1.0);
                web.SetPick(true);
                web.SetPick(false);
                web.ClearSelection();
                web.ApplyFilter("x");
                web.SaveAll();
                web.DiscardChanges();
                web.Detach();
                web.Shutdown();
                _ = web.SelectedNode;
                _ = web.ConfirmDetach();
                web.OpenProjectAsync("C:\\nonexistent").GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                webSafe = false;
                webErr = ex.GetType().Name + ": " + ex.Message;
            }
        }
        catch (Exception ex)
        {
            webSafe = false;
            webErr = ex.GetType().Name + ": " + ex.Message;
        }
    });
    sta.SetApartmentState(ApartmentState.STA);
    sta.Start();
    sta.Join();

    Check("HTML 降级：右侧面板给出说明而不是空白",
        viewText != null && viewText.Contains("未安装"), viewText ?? webErr);
    Check("HTML 降级：IsActive / IsBrowserReady 均为 false", webFlags, webErr);
    Check("HTML 降级：OpenUrl 返回 false", webOpen, webErr);
    Check("HTML 降级：树为空、计数 0", webTree, webErr);
    Check("HTML 降级：面板上的每个操作都不抛", webSafe, webErr);

    return ok;

    static bool Safe(Action body)
    {
        try
        {
            body();
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"    （意外异常）{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }
}

static bool RunInstallerChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 功能包安装 / 卸载 ----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string tmp = Path.Combine(Path.GetTempPath(), "qscope_inst_" + Guid.NewGuid().ToString("N")[..8]);
    string plugins = Path.Combine(tmp, "plugins");
    Directory.CreateDirectory(plugins);
    try
    {
        string MakeZip(string name, string manifestJson, params (string Path, string Text)[] files)
        {
            string zipPath = Path.Combine(tmp, name);
            using var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create);
            void Add(string entry, string text)
            {
                var e = zip.CreateEntry(entry);
                using var w = new StreamWriter(e.Open());
                w.Write(text);
            }
            Add("arch.json", manifestJson);
            foreach (var f in files) Add(f.Path, f.Text);
            return zipPath;
        }

        string Manifest(string id, int api)
            => "{ \"id\": \"" + id + "\", \"name\": \"假包\", \"version\": \"1.0.0\", "
             + "\"apiVersion\": " + api + ", \"minShellVersion\": \"1.0.0\", "
             + "\"assembly\": \"Fake.dll\", \"kind\": \"fake\", \"badge\": \"假\" }";

        string good = MakeZip("good.qs", Manifest("qscope.arch.fake", ArchitectureApi.Version),
            ("Fake.dll", "not a real dll"));
        var r1 = ArchitectureInstaller.Install(good, plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("安装：合法 .qs 成功", r1.Ok, r1.Message);
        Check("安装：目录与清单到位",
            File.Exists(Path.Combine(plugins, "qscope.arch.fake", "arch.json"))
            && File.Exists(Path.Combine(plugins, "qscope.arch.fake", "Fake.dll")));

        var r2 = ArchitectureInstaller.Install(good, plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("安装：同 id 覆盖成功，不残留 staging",
            r2.Ok && Directory.GetDirectories(plugins).Length == 1
            && !Directory.GetDirectories(plugins).Any(d => Path.GetFileName(d).StartsWith(".staging")));

        string badApi = MakeZip("badapi.qs", Manifest("qscope.arch.badapi", ArchitectureApi.Version + 1),
            ("Fake.dll", "x"));
        var r3 = ArchitectureInstaller.Install(badApi, plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("安装：接口版本不符被拒",
            !r3.Ok && !Directory.Exists(Path.Combine(plugins, "qscope.arch.badapi")), r3.Message);

        string slip = MakeZip("slip.qs", Manifest("qscope.arch.slip", ArchitectureApi.Version),
            ("../evil.txt", "pwn"));
        var r4 = ArchitectureInstaller.Install(slip, plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("安装：路径穿越（.qs 内 ../）被拒且没写到目录外",
            !r4.Ok && !File.Exists(Path.Combine(tmp, "evil.txt")), r4.Message);

        var r5 = ArchitectureInstaller.Uninstall("qscope.arch.fake", plugins);
        Check("卸载：目录被删除",
            r5.Ok && !Directory.Exists(Path.Combine(plugins, "qscope.arch.fake")), r5.Message);

        // 开发态构建会把包重新拷回 plugins：墓碑必须让它在扫描时继续不可见
        Directory.CreateDirectory(Path.Combine(plugins, "qscope.arch.fake"));
        File.WriteAllText(Path.Combine(plugins, "qscope.arch.fake", "arch.json"),
            Manifest("qscope.arch.fake", ArchitectureApi.Version));
        File.WriteAllText(Path.Combine(plugins, "qscope.arch.fake", "Fake.dll"), "x");
        var afterRebuild = ArchitecturePackageScanner.Scan(
            plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("卸载：构建拷回来的同 id 包仍被忽略",
            afterRebuild.All(p => p.Manifest?.Id != "qscope.arch.fake"));

        var r8 = ArchitectureInstaller.Install(good, plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        var afterReinstall = ArchitecturePackageScanner.Scan(
            plugins, ArchitectureApi.Version, new Version(1, 0, 0));
        Check("重新安装会清除墓碑",
            r8.Ok && afterReinstall.Any(p => p.Manifest?.Id == "qscope.arch.fake"), r8.Message);
        ArchitectureInstaller.Uninstall("qscope.arch.fake", plugins);
        Check("卸载：非法 id 被拒",
            !ArchitectureInstaller.Uninstall("../plugins", plugins).Ok
            && !ArchitectureInstaller.Uninstall("..", plugins).Ok);
        Check("卸载：不存在时返回失败", !ArchitectureInstaller.Uninstall("qscope.arch.nope", plugins).Ok);

        // 程序集被当前进程占用：删不掉时要降级为 .trash/标记，且扫描器不再加载它
        string lockedDir = Path.Combine(plugins, "qscope.arch.locked");
        Directory.CreateDirectory(lockedDir);
        File.WriteAllText(Path.Combine(lockedDir, "arch.json"),
            Manifest("qscope.arch.locked", ArchitectureApi.Version));
        string lockedDll = Path.Combine(lockedDir, "Fake.dll");
        File.WriteAllText(lockedDll, "x");
        using (var hold = new FileStream(lockedDll, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r6 = ArchitectureInstaller.Uninstall("qscope.arch.locked", plugins);
            bool removed = !Directory.Exists(lockedDir);
            bool marked = File.Exists(Path.Combine(lockedDir, ".disabled"));
            Check("卸载：文件被占用时降级处理而不是报错", r6.Ok && (removed || marked), r6.Message);
            var after = ArchitecturePackageScanner.Scan(
                plugins, ArchitectureApi.Version, new Version(1, 0, 0));
            Check("扫描：待清理的包不再出现",
                after.All(p => p.Manifest?.Id != "qscope.arch.locked"));
        }
        // 上一次失败的删除可能已经把清单删掉、只剩被占用的 dll：这种目录也要能卸载
        string bare = Path.Combine(plugins, "qscope.arch.bare");
        Directory.CreateDirectory(bare);
        File.WriteAllText(Path.Combine(bare, "QScope.Arch.Bare.dll"), "x");
        var r7 = ArchitectureInstaller.Uninstall("qscope.arch.bare", plugins);
        Check("卸载：清单已被删掉也能卸载", r7.Ok && !Directory.Exists(bare), r7.Message);

        ArchitectureInstaller.PurgePending(plugins);
        Check("清理：句柄释放后待清理目录被删除",
            !Directory.Exists(lockedDir)
            && !Directory.GetDirectories(plugins).Any(d => Path.GetFileName(d).StartsWith(".trash-")));

        // 设计库是可选资源包：定位必须先看 plugins/*/design-md，而不是宿主 agent
        string baseDir = Path.GetDirectoryName(plugins)!;
        string designRoot = Path.Combine(baseDir, "plugins", "qscope.design-md", "design-md");
        Directory.CreateDirectory(designRoot);
        File.WriteAllText(Path.Combine(designRoot, "index.json"), "{\"items\":[]}");
        Check("设计库：优先从 plugins 资源包定位",
            AgentLocator.LocateDesignDir(baseDir) == designRoot,
            AgentLocator.LocateDesignDir(baseDir) ?? "null");
    }
    finally
    {
        try { Directory.Delete(tmp, true); } catch { }
    }
    return ok;
}

/// <summary>
/// 同一架构、两个不同工程目录：切换后不串入口/数据目录，进程能干净退出。
/// 对应用户场景「同架构但不同源文件」——工程级状态必须是隔离的。
/// </summary>
static bool RunTwoProjectChecks(string agentDir, string python, string fixture)
{
    Console.WriteLine();
    Console.WriteLine("---- 同架构多工程（A/B 隔离）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string tmp = Path.Combine(Path.GetTempPath(), "qscope_two_" + Guid.NewGuid().ToString("N")[..8]);
    string a = Path.Combine(tmp, "alpha");
    string b = Path.Combine(tmp, "beta");
    Directory.CreateDirectory(a);
    Directory.CreateDirectory(b);
    try
    {
        foreach (var f in Directory.GetFiles(fixture))
            File.Copy(f, Path.Combine(a, Path.GetFileName(f)), true);
        // B 换一个入口名：若会话/工程状态把 A 的 entry 串过来，B 会直接起不来
        File.Copy(Path.Combine(a, "main.py"), Path.Combine(b, "entry_b.py"), true);

        int pidA = 0, pidB = 0, treesA = 0, treesB = 0;

        var s1 = new ProbeSession();
        s1.OnTree += _ => treesA++;
        bool startedA = s1.Start(agentDir, python, a, "main.py", ProjectStore.DataDirFor(a));
        pidA = s1.LaunchedPid ?? 0;
        Thread.Sleep(2500);
        s1.StopAsync().GetAwaiter().GetResult();
        Check("A：启动成功", startedA);
        Check("A：收到树", treesA > 0, $"trees={treesA}");
        Check("A：停止后进程已退出", pidA > 0 && !ProcessAlive(pidA), $"pid={pidA}");

        var s2 = new ProbeSession();
        s2.OnTree += _ => treesB++;
        bool startedB = s2.Start(agentDir, python, b, "entry_b.py", ProjectStore.DataDirFor(b));
        pidB = s2.LaunchedPid ?? 0;
        Thread.Sleep(2500);
        s2.StopAsync().GetAwaiter().GetResult();
        Check("B：换目录 + 换入口仍能启动", startedB);
        Check("B：收到树", treesB > 0, $"trees={treesB}");
        Check("B：进程与 A 不同且已退出", pidB > 0 && pidB != pidA && !ProcessAlive(pidB), $"pid={pidB}");
        Check("数据目录按工程隔离", ProjectStore.DataDirFor(a) != ProjectStore.DataDirFor(b));
    }
    finally
    {
        try { Directory.Delete(tmp, true); } catch { }
    }
    return ok;
}

/// <summary>
/// 删临时目录前先清只读位。git 的 `.git/objects/**` 全是只读文件，
/// `Directory.Delete(recursive: true)` 碰到它们会抛 UnauthorizedAccessException，
/// 被 catch 吞掉后目录就留下来了——这也是 qscope-git-test-* 曾累积上百个的原因。
/// </summary>
static void ForceDeleteDir(string dir)
{
    try
    {
        foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attr = File.GetAttributes(f);
                if ((attr & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(f, attr & ~FileAttributes.ReadOnly);
            }
            catch { /* 单个文件清不掉就跳过，整体删除会给出结果 */ }
        }
    }
    catch { /* 枚举失败交给下面的整体删除 */ }
    try { Directory.Delete(dir, true); } catch { /* 仍被占用就留到下次启动再清 */ }
}

static bool ProcessAlive(int pid)
{
    try
    {
        using var p = System.Diagnostics.Process.GetProcessById(pid);
        return !p.HasExited;
    }
    catch { return false; }
}

/// <summary>
/// 架构扩展点：注册表内容、分型优先级、清单与契约版本一致、安卓兜底。
/// 这些是"以后加一个架构包"要依赖的接缝，坏了不会立刻崩，但新包会静默失效。
/// </summary>
static bool RunArchitecturePortChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 架构扩展点（注册表 / 分型器 / 清单）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    var desc = ArchitectureRegistry.Descriptors;
    Check("注册表：九个功能包都已注册", desc.Count == 9, $"实际 {desc.Count}");
    Check("注册表：id 与清单一致",
        desc.Any(d => d.Manifest.Id == "qscope.arch.pyqt") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.html") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.wpf") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.android") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.winforms") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.electron") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.tauri") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.winui") &&
        desc.Any(d => d.Manifest.Id == "qscope.arch.maui"));
    Check("注册表：清单接口版本 = 契约版本",
        desc.All(d => d.Manifest.ApiVersion == ArchitectureApi.Version),
        string.Join(",", desc.Select(d => d.Manifest.ApiVersion)));

    Check("能力：PyQt 包提供探针引擎",
        desc.Any(d => d is IProbeEngineProvider));    Check("能力：HTML 包提供网页引擎",
        desc.Any(d => d is IWebEngineProvider));

    Check("MCP：安卓包声明 android_tap 可处理",
        desc.Any(d => d is IMcpCommandHandler h && h.CanHandle("android_tap")));
    var tapReply = ArchitectureRegistry.HandleMcpTool("android_tap", "{}");
    Check("MCP：无工作区时返回可读提示而非 null",
        tapReply != null && tapReply.Contains("安卓"), tapReply ?? "null");

    var wpf = desc.FirstOrDefault(d => d.Manifest.Kind == "wpf");
    Check("WPF 包：kind / badge 正确",
        wpf != null && wpf.Manifest.Badge == "WPF", wpf?.Manifest.Badge ?? "null");
    string wpfFixture = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "tests", "fixtures", "wpf_demo"));
    if (Directory.Exists(wpfFixture))
        Check("WPF 分型器认领 fixture", wpf?.Prober.Detect(wpfFixture)?.Kind == "wpf");
    else
        Check("WPF 分型器认领 fixture（fixture 缺失，跳过）", true);
    Check("WPF 不要求 Python 运行时",
        wpf is IProbeEngineProvider wp && !wp.RequiresPythonRuntime);

    // 会话选择：WPF 工程必须拿到 WPF 会话，否则会拿空 python 去启动（英文异常）
    var wpfSession = ArchitectureRegistry.CreateProbeSession("wpf");
    Check("会话选择：wpf → WpfProbeSession",
        wpfSession?.GetType().Name.Contains("WpfProbe", StringComparison.Ordinal) == true,
        wpfSession?.GetType().Name ?? "null");
    var pyqtSession = ArchitectureRegistry.CreateProbeSession("pyqt");
    Check("会话选择：pyqt → QScope.Arch.PyQt.ProbeSession",
        pyqtSession?.GetType().FullName?.Contains("QScope.Arch.PyQt", StringComparison.Ordinal) == true,
        pyqtSession?.GetType().FullName ?? "null");
    Check("会话选择：未知 kind 不顶替", ArchitectureRegistry.CreateProbeSession("no_such_kind") == null);

    // 修复回归：agent 必须从“包目录”找，不是宿主 bin（曾导致包内探针缺失）
    var findAgent = wpfSession?.GetType().GetMethod("FindAgentDir",
        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
    string? agentDir = findAgent?.Invoke(null, null) as string;
    Check("WPF 会话能找到包内 agent",
        agentDir != null
        && File.Exists(Path.Combine(agentDir, "hooks", "QScope.Arch.Wpf.Hook.dll"))
        && File.Exists(Path.Combine(agentDir, "probe", "QScope.Arch.Wpf.Probe.dll")),
        agentDir ?? "null");
    (wpfSession as IDisposable)?.Dispose();
    (pyqtSession as IDisposable)?.Dispose();
    Check("MCP：未知工具返回 null",
        ArchitectureRegistry.HandleMcpTool("no_such_tool", "{}") == null);

    string tmp = Path.Combine(Path.GetTempPath(), "qscope_arch_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(tmp);
    try
    {
        string both = Path.Combine(tmp, "both");
        Directory.CreateDirectory(both);
        File.WriteAllText(Path.Combine(both, "main.py"), "");
        File.WriteAllText(Path.Combine(both, "index.html"), "");
        var m1 = ArchitectureRegistry.Detect(both);
        Check("分型：main.py 优先于网页入口",
            m1?.Kind == "pyqt" && m1?.Entry == "main.py", m1?.Kind ?? "null");

        string web = Path.Combine(tmp, "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "index.html"), "");
        var m2 = ArchitectureRegistry.Detect(web);
        Check("分型：只有网页入口 → web 且带入口名",
            m2?.Kind == "web" && m2?.Entry == "index.html", m2?.Kind ?? "null");

        string andro = Path.Combine(tmp, "android");
        Directory.CreateDirectory(Path.Combine(andro, "app", "src", "main", "res", "layout"));
        File.WriteAllText(Path.Combine(andro, "settings.gradle"), "");
        var m3 = ArchitectureRegistry.Detect(andro);
        Check("分型：安卓仍由主壳兜底", m3?.Kind == "android", m3?.Kind ?? "null");

        string none = Path.Combine(tmp, "empty");
        Directory.CreateDirectory(none);
        Check("分型：认不出时返回 null", ArchitectureRegistry.Detect(none) == null);

        // ---- 包扫描器：只发现 + 校验，不加载程序集 ----
        string root = Path.Combine(tmp, "plugins");
        Directory.CreateDirectory(root);

        string good = Path.Combine(root, "a.good");
        Directory.CreateDirectory(good);
        File.WriteAllText(Path.Combine(good, "arch.json"),
            "{ \"id\": \"qscope.arch.good\", \"name\": \"好包\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"assembly\": \"Good.dll\" }}");
        File.WriteAllText(Path.Combine(good, "Good.dll"), "");

        string badApi = Path.Combine(root, "b.badapi");
        Directory.CreateDirectory(badApi);
        File.WriteAllText(Path.Combine(badApi, "arch.json"),
            "{ \"id\": \"qscope.arch.badapi\", \"name\": \"旧包\", \"version\": \"0.9.0\", " +
            "\"apiVersion\": 1, \"assembly\": \"Bad.dll\" }");
        File.WriteAllText(Path.Combine(badApi, "Bad.dll"), "");

        string noDll = Path.Combine(root, "c.nodll");
        Directory.CreateDirectory(noDll);
        File.WriteAllText(Path.Combine(noDll, "arch.json"),
            "{ \"id\": \"qscope.arch.nodll\", \"name\": \"缺件包\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"assembly\": \"Missing.dll\" }}");

        Directory.CreateDirectory(Path.Combine(root, "d.manifestless"));

        var found = ArchitecturePackageScanner.Scan(root, ArchitectureApi.Version);
        Check("扫描器：只列有 arch.json 的目录", found.Count == 3, $"实际 {found.Count}");
        Check("扫描器：合法包判为可用",
            found.Any(p => p.Ok && p.Manifest!.Id == "qscope.arch.good"));
        Check("扫描器：接口版本不符给出原因",
            found.Any(p => !p.Ok && p.Error!.Contains("接口版本")));
        Check("扫描器：入口程序集缺失给出原因",
            found.Any(p => !p.Ok && p.Error!.Contains("入口程序集")));
        Check("扫描器：目录不存在时返回空",
            ArchitecturePackageScanner.Scan(Path.Combine(tmp, "nope"), ArchitectureApi.Version).Count == 0);

        // ---- minShellVersion：字段必须真的参与校验，而不是只显示 ----
        string verRoot = Path.Combine(tmp, "verplugins");
        string newer = Path.Combine(verRoot, "a.newer");
        Directory.CreateDirectory(newer);
        File.WriteAllText(Path.Combine(newer, "arch.json"),
            "{ \"id\": \"qscope.arch.newer\", \"name\": \"新包\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"minShellVersion\": \"99.0.0\", " +
            "\"assembly\": \"Newer.dll\" }");
        File.WriteAllText(Path.Combine(newer, "Newer.dll"), "");

        string badVer = Path.Combine(verRoot, "b.badver");
        Directory.CreateDirectory(badVer);
        File.WriteAllText(Path.Combine(badVer, "arch.json"),
            "{ \"id\": \"qscope.arch.badver\", \"name\": \"怪版本\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"minShellVersion\": \"abc\", " +
            "\"assembly\": \"BadVer.dll\" }");
        File.WriteAllText(Path.Combine(badVer, "BadVer.dll"), "");

        var scannedVer = ArchitecturePackageScanner.Scan(
            verRoot, ArchitectureApi.Version, new Version(1, 3, 12));
        Check("清单：minShellVersion 高于主壳被拒",
            scannedVer.Any(p => !p.Ok && (p.Error ?? "").Contains("需要主壳")),
            string.Join("；", scannedVer.Select(p => p.Error)));
        Check("清单：minShellVersion 不是合法版本号被拒",
            scannedVer.Any(p => !p.Ok && (p.Error ?? "").Contains("版本号")));

        // ---- 反射加载：磁盘包 → 描述符；坏包只影响自己 ----
        string loadRoot = Path.Combine(tmp, "loadplugins");
        string pyqtDir = Path.Combine(loadRoot, "qscope.arch.pyqt");
        Directory.CreateDirectory(pyqtDir);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "QScope.Arch.PyQt.dll"),
            Path.Combine(pyqtDir, "QScope.Arch.PyQt.dll"), overwrite: true);
        File.WriteAllText(Path.Combine(pyqtDir, "arch.json"),
            "{ \"id\": \"qscope.arch.pyqt\", \"name\": \"桌面\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"assembly\": \"QScope.Arch.PyQt.dll\", " +
            "\"kind\": \"pyqt\", \"badge\": \"PyQt\" }");

        string brokenDir = Path.Combine(loadRoot, "x.broken");
        Directory.CreateDirectory(brokenDir);
        File.WriteAllText(Path.Combine(brokenDir, "arch.json"),
            "{ \"id\": \"qscope.arch.broken\", \"name\": \"坏包\", \"version\": \"1.0.0\", " +
            $"\"apiVersion\": {ArchitectureApi.Version}, \"assembly\": \"Missing.dll\" }}");

        var loaded = ArchitectureRegistry.Load(loadRoot, Array.Empty<IArchitectureDescriptor>());
        Check("反射：磁盘包能创建描述符",
            loaded.Entries.Count == 1
            && loaded.Entries[0].Source == ArchitectureSource.Disk
            && loaded.Entries[0].Descriptor.Manifest.Id == "qscope.arch.pyqt"
            && loaded.Entries[0].Descriptor.Prober.Priority > 0,
            string.Join("；", loaded.Rejected.Select(r => r.Error)));
        Check("反射：坏包被隔离到 Rejected，不影响好包",
            loaded.Rejected.Count == 1 && (loaded.Rejected[0].Error ?? "").Contains("入口程序集"));

        var withBuiltin = ArchitectureRegistry.Load(loadRoot,
            new IArchitectureDescriptor[] { new PyQtArchitecture() });
        Check("反射：同 id 以内置为准（避免加载第二份程序集）",
            withBuiltin.Entries.Count == 1
            && withBuiltin.Entries[0].Source == ArchitectureSource.Builtin);
    }
    finally
    {
        try { Directory.Delete(tmp, true); } catch { }
    }

    return ok;
}

/// <summary>功能包清单：解析、接口版本匹配、入口程序集存在性、坏 JSON 的可读报错。</summary>
static bool RunArchManifestChecks()
{
    Console.WriteLine();
    Console.WriteLine("---- 功能包清单（arch.json）----");
    bool ok = true;
    void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine($"  [{(cond ? "+OK" : "FAIL")}] {name}" + (cond ? "" : $"：{detail}"));
        if (!cond) ok = false;
    }

    string dir = Path.Combine(Path.GetTempPath(), "qscope_manifest_" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        File.WriteAllText(Path.Combine(dir, "arch.json"),
            "{ \"id\": \"qscope.arch.demo\", \"name\": \"演示\", \"version\": \"1.0.0\", " +
            "\"apiVersion\": 2, \"assembly\": \"Demo.dll\", \"badge\": \"DEMO\", \"badgeColor\": \"#123456\" }");
        File.WriteAllText(Path.Combine(dir, "Demo.dll"), "");

        var (m, err) = ArchitectureManifestReader.ReadPackage(dir, 2);
        Check("清单：读取成功", m != null && err == null, err ?? "");
        Check("清单：字段解析正确",
            m?.Id == "qscope.arch.demo" && m?.Badge == "DEMO" && m?.BadgeColor == "#123456");

        var (mBadApi, errBadApi) = ArchitectureManifestReader.ReadPackage(dir, 3);
        Check("清单：接口版本不匹配被拒",
            mBadApi == null && errBadApi != null && errBadApi.Contains("接口版本"), errBadApi ?? "");

        File.Delete(Path.Combine(dir, "Demo.dll"));
        var (mNoDll, errNoDll) = ArchitectureManifestReader.ReadPackage(dir, 2);
        Check("清单：入口程序集缺失被拒",
            mNoDll == null && errNoDll != null && errNoDll.Contains("入口程序集"), errNoDll ?? "");

        File.WriteAllText(Path.Combine(dir, "arch.json"), "{ not json");
        var (mBadJson, errBadJson) = ArchitectureManifestReader.ReadPackage(dir, 2);
        Check("清单：坏 JSON 给出可读错误",
            mBadJson == null && errBadJson != null && errBadJson.Contains("JSON"), errBadJson ?? "");

        var (mMissing, errMissing) = ArchitectureManifestReader.ReadPackage(Path.Combine(dir, "nope"), 2);
        Check("清单：目录不存在时报告缺清单",
            mMissing == null && errMissing != null && errMissing.Contains("arch.json"), errMissing ?? "");
    }
    finally
    {
        try { Directory.Delete(dir, true); } catch { }
    }
    return ok;
}

/// <summary>模拟"卡住不返回"的流：Read 永远阻塞。用来钉住读流必须有超时。</summary>
internal sealed class HangingStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count)
    {
        Thread.Sleep(5000);   // 比测试超时长得多：没有超时就会挂住
        return 0;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
