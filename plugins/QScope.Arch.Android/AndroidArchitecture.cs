// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using QScope.Sdk;

namespace QScope.Arch.Android;

/// <summary>
/// 安卓工程认领：有 Gradle 结构（settings.gradle / app/build.gradle）就算，
/// 不需要入口文件。优先级 10 排在最后——同一个目录里既有 index.html 又有 Gradle
/// 结构时，仍按网页工程算（保持拆包前的行为）。
/// </summary>
public sealed class AndroidProjectProbe : IProjectProbe
{
    public int Priority => 10;

    public ProjectMatch? Detect(string folder)
        => EntryProbe.IsAndroidProject(folder)
            ? new ProjectMatch("android", null, "Android")
            : null;
}

/// <summary>安卓功能包描述符：清单读嵌入的 arch.json，引擎由 <see cref="IAndroidEngineProvider"/> 提供。</summary>
public sealed class AndroidArchitecture : IArchitectureDescriptor, IAndroidEngineProvider, IMcpCommandHandler, ICheckupProvider
{

    public ICheckupProvider Checkup { get; }


    public void ScanStatic(string projectRoot, CheckupIntro intro) => Checkup.ScanStatic(projectRoot, intro);
    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.SectionsFromTree(tree, projectRoot);
    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.Warnings(tree, projectRoot);

    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new AndroidProjectProbe();

    private AndroidWorkspaceFacade? _facade;

    public AndroidArchitecture()
    {
        Checkup = new AndroidCheckup(() => _facade);
    }


    public IAndroidWorkspace CreateAndroidWorkspace(IHostServices host)
        => _facade ??= new AndroidWorkspaceFacade(host);

    // ---- 包自带 MCP 工具：声明在 mcp.json，执行在这里 ----
    public bool CanHandle(string tool) => tool == "android_tap";

    public string Handle(string argsJson)
    {
        if (_facade == null) return "安卓工作区尚未创建：先打开 QScope 主窗口。";

        string? id = null;
        int? x = null, y = null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.String)
                id = idEl.GetString();
            if (root.TryGetProperty("x", out var xEl) && xEl.TryGetInt32(out int xv)) x = xv;
            if (root.TryGetProperty("y", out var yEl) && yEl.TryGetInt32(out int yv)) y = yv;
        }
        catch (System.Text.Json.JsonException) { return "参数不是合法 JSON：" + argsJson; }

        if (!string.IsNullOrWhiteSpace(id))
        {
            var node = _facade.Find(id);
            if (node == null) return $"没找到节点 {id}：先调 get_android_tree 取最新 id。";
            var (ok, message) = _facade.Tap(node);
            return ok ? "ok：" + message : "执行失败：" + message;
        }

        if (x.HasValue && y.HasValue)
        {
            var hit = _facade.HitTest(x.Value, y.Value);
            if (hit == null) return $"坐标 ({x}, {y}) 没有命中任何控件。";
            var (ok, message) = _facade.Tap(hit);
            return ok ? "ok：" + message : "执行失败：" + message;
        }

        return "需要 id（来自 get_android_tree）或 x / y 坐标。";
    }

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(AndroidArchitecture).Assembly, "QScope.Arch.Android.arch.json");
        if (m == null)
            throw new InvalidOperationException("Android 功能包清单加载失败：" + err);
        return m;
    }
}

/// <summary>
/// 门面：把 <see cref="AndroidWorkspace"/>（设备交互）与两个对话框包起来，
/// 主壳只认 <see cref="IAndroidWorkspace"/>，编译期不引用本包。
/// </summary>
public sealed class AndroidWorkspaceFacade : IAndroidWorkspace
{
    private readonly AndroidWorkspace _ws = new();
    private readonly IHostServices _host;

    public AndroidWorkspaceFacade(IHostServices host) => _host = host;

    public string? Adb => _ws.Adb;
    public string? Serial => _ws.Serial;
    public bool IsConnected => _ws.IsConnected;

    public System.Collections.ObjectModel.ObservableCollection<UiNode> RootList => _ws.RootList;
    public int NodeCount => _ws.NodeCount;

    public bool HasLayoutIndex => _ws.LayoutIndex != null;

    public IReadOnlyList<AndroidLayoutMatch> FindLayout(string? elementId)
        => _ws.LayoutIndex?.Find(elementId) ?? Array.Empty<AndroidLayoutMatch>();

    public string Describe(AndroidUiNode node) => AndroidUiTree.Describe(node);

    public void SetProject(string? root) => _ws.SetProject(root);
    public void Detach() => _ws.Detach();
    public bool BuildIndex(out string message) => _ws.BuildIndex(out message);

    public (bool Ok, string Message) Load() => _ws.Load();
    public byte[]? Screenshot() => _ws.Screenshot();
    public UiNode? Find(string? id) => _ws.Find(id);
    public UiNode? HitTest(int x, int y) => _ws.HitTest(x, y);
    public (bool Ok, string Message) Tap(UiNode node) => _ws.Tap(node);
    public (bool Ok, string Message) LongPress(UiNode node) => _ws.LongPress(node);

    private readonly AndroidTouchPick _pick = new();
    private bool _pickWired;

    public (bool Ok, string Message) StartTouchPick(int width, int height,
        Action<int, int> onTapped, Action<string> onStopped)
    {
        if (!_pickWired)
        {
            _pick.Tapped += (x, y) => onTapped(x, y);
            _pick.Stopped += m => onStopped(m);
            _pickWired = true;
        }
        return _pick.Start(_ws.Adb!, _ws.Serial!, width, height);
    }

    public void StopTouchPick() => _pick.Stop();

    public string WriteMcpTree(string? serial, string? package, string token)
    {
        var adb = AndroidBridge.LocateAdb();
        if (adb == null)
            return "执行失败：没找到 adb.exe。请安装 Android SDK，或把 platform-tools 所在目录加进 PATH。";

        var (xml, message) = AndroidUiDump.Dump(adb, serial, 10000);
        if (xml == null) return "执行失败：" + message;

        var roots = AndroidUiDump.Parse(xml);
        int count = AndroidMcpBridge.WriteSnapshot(serial, package, roots, token);
        return count == 0
            ? "抓到了 XML 但解析出 0 个节点：屏幕可能是空的，或这台设备的 ROM 限制了 uiautomator。"
            : $"ok：{count} 个节点（{(string.IsNullOrWhiteSpace(serial) ? "默认设备" : serial)}）。用 get_android_tree 读取。";
    }

    public void ShowConnectDialog(Window? owner) => AndroidConnectDialog.Show(owner, _host, _ws);

    public void ShowPropsDialog(Window? owner, string elementId)
        => AndroidPropsDialog.Show(owner, elementId, _ws.LayoutIndex, _ws.Adb, _ws.Serial);
}
