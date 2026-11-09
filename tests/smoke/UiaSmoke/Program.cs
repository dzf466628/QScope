// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
// UiaSmoke：WinUI 3 / MAUI 共用的进程外 UIA 通道回归。
//
// 默认目标是 demos/winui-app（按仓库约定：新增框架先自己写一个程序再验证）。
// demo 用「独立 dotnet SDK 也能构建」的方式发布（见 demo csproj 顶部说明），
// 本脚本负责调 dotnet publish + 启动 + 断言。若发布失败（例如缺少 makepri），
// 回退到 tests/fixtures/wpf_demo 验证引擎机制，并明确标注目标不是 WinUI。
//
// 断言：启动 → 收树（NameBox/TitleText/Slider 都在）→ SET 文本经 ValuePattern
// 生效 → SET 滑块值经 RangeValuePattern 生效 → 正常停止。
using System.Diagnostics;
using System.IO;
using QScope.Arch.Uia;
using QScope.Sdk;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine((ok ? "  [+OK] " : "  [FAIL] ") + name + (ok || detail == "" ? "" : " — " + detail));
    if (ok) pass++; else fail++;
}

string RepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QScope.sln"))) dir = dir.Parent;
    return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根（QScope.sln）");
}

string root = RepoRoot();
string demoProj = Path.Combine(root, "demos", "winui-app", "QScopeWinUiDemo.csproj");
string demoExe = Path.Combine(root, "demos", "winui-app", "bin", "x64", "Debug",
    "net8.0-windows10.0.19041.0", "win10-x64", "publish", "QScopeWinUiDemo.exe");

string? targetExe = args.Length > 0 ? args[0] : null;
string targetLabel;

if (targetExe == null)
{
    // 发布 WinUI demo（独立 SDK 可构建，见 demo csproj 的注释）
    var psi = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    psi.ArgumentList.Add("publish");
    psi.ArgumentList.Add(demoProj);
    psi.ArgumentList.Add("-c");
    psi.ArgumentList.Add("Debug");
    psi.ArgumentList.Add("-r");
    psi.ArgumentList.Add("win10-x64");
    psi.ArgumentList.Add("--self-contained");
    psi.ArgumentList.Add("true");
    psi.ArgumentList.Add("-p:Platform=x64");
    // 裁掉 MrtCore 挂进 PrepareForRun 的 VS 专属目标（见 demo csproj 注释）
    psi.ArgumentList.Add("-p:PrepareForRunDependsOn=CopyFilesToOutputDirectory");
    using var build = Process.Start(psi);
    string output = build!.StandardOutput.ReadToEnd() + build.StandardError.ReadToEnd();
    build.WaitForExit(300_000);

    if (build.ExitCode == 0 && File.Exists(demoExe))
    {
        targetExe = demoExe;
        targetLabel = "WinUI 3 demo（demos/winui-app）";
    }
    else
    {
        Console.WriteLine("[uia] WinUI demo 发布失败，回退 WPF 夹具验证引擎机制：");
        Console.WriteLine(output.Length > 600 ? "…" + output[^600..] : output);
        targetExe = null;
        targetLabel = "";
    }
}

if (targetExe == null)
{
    var wpfProj = Path.Combine(root, "tests", "fixtures", "wpf_demo", "WpfDemo.csproj");
    var psi = new ProcessStartInfo("dotnet")
    { Arguments = $"build \"{wpfProj}\" -c Debug --nologo -v minimal", UseShellExecute = false, CreateNoWindow = true };
    using var build = Process.Start(psi);
    build!.WaitForExit(180_000);
    if (build.ExitCode != 0)
    {
        Console.WriteLine("UIA_SMOKE FAIL：wpf_demo 构建失败");
        return 2;
    }
    targetExe = FindExe(wpfProj);
    targetLabel = "WPF 夹具（引擎机制验证；WinUI demo 未能发布）";
}
else
{
    targetLabel = "WinUI 3 demo（demos/winui-app）";
}

Console.WriteLine($"[uia] 目标：{targetLabel}");
Console.WriteLine($"[uia] exe：{targetExe}");

var session = new UiaProbeSession();
var treeTcs = new TaskCompletionSource<TreeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
TreeSnapshot? last = null;
session.OnTree += snap => { last = snap; treeTcs.TrySetResult(snap); };
session.OnLog += msg => Console.WriteLine("      " + msg);

var startTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
session.OnStateChanged += running => { if (running) startTcs.TrySetResult(true); };

string workdir = Path.GetDirectoryName(targetExe)!;
var ok = session.Start("", "", workdir, targetExe);
Check("会话启动（拉起目标进程）", ok && startTcs.Task.Wait(20_000) && startTcs.Task.Result, "start=" + ok);

TreeSnapshot? first = null;
try { first = await treeTcs.Task.WaitAsync(TimeSpan.FromSeconds(25)); } catch { }
Check("收到第一棵树", first is { Windows.Count: > 0 }, first == null ? "null" : $"windows={first.Windows?.Count}");
Check("窗口有标题", first is { Windows.Count: > 0 } w && (w.Windows![0].WindowTitle ?? "").Length > 0,
    first is { Windows.Count: > 0 } w2 ? w2.Windows![0].WindowTitle ?? "null" : "无窗口");

UiNode? FindByName(TreeSnapshot? snap, string objectName)
{
    UiNode? Walk(UiNode n)
    {
        if (n.ObjectName == objectName) return n;
        foreach (var c in n.Children ?? new()) { var r = Walk(c); if (r != null) return r; }
        return null;
    }
    foreach (var w in snap?.Windows ?? new()) { var r = Walk(w); if (r != null) return r; }
    return null;
}

bool isWinUi = targetLabel.Contains("WinUI");
string boxName = isWinUi ? "NameBox" : "TxtTitle";

var box = FindByName(first, boxName) ?? FindByName(last, boxName);
Check($"树里有命名文本框（{boxName}）", box != null && box.TextEditable,
    box == null ? "null" : $"{box.ObjectName} editable={box.TextEditable}");

if (box != null)
{
    string newText = "UIA 冒烟改的";
    session.SendCommand($"SET|{box.Id}|text|{newText}");
    // SET 后到树回显之间可能隔着一次 reconcile dump，单等"下一棵树"会拿到
    // 改动前的旧树（实测假红）。轮询 last 直到出现期望值。
    bool textOk = await WaitUntil(() => FindByName(last, box.ObjectName)?.Name == newText, 10);
    Check("SET 文本生效（树回显）", textOk, FindByName(last, box.ObjectName)?.Name ?? "null");
}

if (isWinUi)
{
    // 滑块：RangeValuePattern 数值回写
    var slider = FindByName(first, "VolumeSlider") ?? FindByName(last, "VolumeSlider");
    Check("树里有滑块（VolumeSlider）", slider != null && slider.ValueEditable,
        slider == null ? "null" : $"value={slider.Value}");
    if (slider != null)
    {
        session.SendCommand($"SET|{slider.Id}|value|55");
        bool sliderOk = await WaitUntil(
            () => FindByName(last, "VolumeSlider")?.Value is double v && Math.Abs(v - 55) < 0.5, 10);
        Check("SET 滑块值生效（≈55）", sliderOk, FindByName(last, "VolumeSlider")?.Value.ToString() ?? "null");
    }
}

session.Stop();
Console.WriteLine();
Console.WriteLine(fail == 0
    ? $"UIA_SMOKE PASS（{pass} 项断言，目标：{targetLabel}）"
    : $"UIA_SMOKE FAIL（过 {pass} / 败 {fail}，目标：{targetLabel}）");
return fail == 0 ? 0 : 2;

async Task<bool> WaitUntil(Func<bool> pred, int seconds)
{
    var end = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < end)
    {
        if (pred()) return true;
        await Task.Delay(200);
    }
    return pred();
}

static string? FindExe(string csproj)
{
    var m = System.Text.RegularExpressions.Regex.Match(
        File.ReadAllText(csproj), "<AssemblyName>\\s*([^<\\s]+)\\s*</AssemblyName>");
    string name = m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(csproj);
    string projDir = Path.GetDirectoryName(csproj)!;
    return Directory.GetFiles(Path.Combine(projDir, "bin"), name + ".exe", SearchOption.AllDirectories)
        .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
        .OrderByDescending(File.GetLastWriteTimeUtc)
        .FirstOrDefault();
}
