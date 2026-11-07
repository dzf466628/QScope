// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace QScope.Sdk;

/// <summary>
/// 功能包契约的版本号。主壳与功能包各报一个，加载前比对：
/// 主壳只接受 <see cref="Version"/> 相同的包，避免"接口改了、旧包还在跑"。
/// 改契约就要加这个数字，并同步发新包。
/// </summary>
public static class ArchitectureApi
{
    /// <summary>
    /// v9（2026-11-07）：探针启动参数改为 `ProbeLaunchContext`（不再绑死 pythonExe），
    /// `IProbeEngineProvider.RequiresPythonRuntime` 让非 Python 探针（WPF 等）可跳过解释器校验。
    /// v8 的包在主壳 v9 上不会加载。
    /// </summary>
    public const int Version = 9;
}

/// <summary>功能包里的一份依赖声明。设置页直接按它渲染状态，不写死任何一条。</summary>
public sealed record ArchDependency
{
    public string Id { get; init; } = "";
    /// <summary>
    /// bundled = 随包自带；auto-fetch = 安装时自动获取；project-provided = 由被测工程提供；
    /// shell = 由主壳提供（打包时排除，避免同一份契约被加载两次导致类型身份不一致）；
    /// optional = 只影响某个可选功能。
    /// </summary>
    public string Mode { get; init; } = "bundled";
    public string? Path { get; init; }
    public string? Version { get; init; }
}

/// <summary>
/// 功能包清单（`arch.json`）。远端清单与本地包内清单是同一份结构：
/// 远端用来判断"有没有新版"，本地用来判断"这个包能不能加载"。
/// </summary>
public sealed record ArchitectureManifest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public int ApiVersion { get; init; } = ArchitectureApi.Version;
    /// <summary>主壳最低版本。低于这个版本的主壳不加载该包。</summary>
    public string MinShellVersion { get; init; } = "";
    /// <summary>入口程序集文件名（相对包目录）。</summary>
    public string Assembly { get; init; } = "";
    /// <summary>工程库卡片上的徽标文字（如 "PyQt" / "HTML" / "Android"）。</summary>
    public string Badge { get; init; } = "";
    /// <summary>主类型标识（工程记录里的 Kind）。新增架构包靠它接管徽标与入口路由。</summary>
    public string Kind { get; init; } = "";
    /// <summary>徽标底色 #RRGGBB。</summary>
    public string BadgeColor { get; init; } = "";
    public List<ArchDependency> Dependencies { get; init; } = new();
}

/// <summary>工程探测结果。Kind 就是工程记录里的 Kind，插件自己定义命名空间。</summary>
public sealed record ProjectMatch(string Kind, string? Entry, string DisplayName);

/// <summary>
/// 工程分型器：一个功能包能认领哪些文件夹。
/// 主壳按 <see cref="Priority"/> 从大到小询问，第一个认领的生效。
/// </summary>
public interface IProjectProbe
{
    int Priority { get; }
    ProjectMatch? Detect(string folder);
}

/// <summary>
/// 功能包的"自我介绍"：清单 + 工程分型器。
///
/// 只实现这一层，主壳就能把该架构的工程收进工程库、显示徽标、正确分型；
/// 要让模式真正跑起来，再实现能力接口（<see cref="IProbeEngineProvider"/> /
/// <see cref="IWebEngineProvider"/>）——能力是"有就提供"，不是每个包都必须有。
/// </summary>
public interface IArchitectureDescriptor
{
    ArchitectureManifest Manifest { get; }
    IProjectProbe Prober { get; }
}

/// <summary>
/// 提供"探针模式"引擎（启动被测进程、收发树、停止）。PyQt 包实现它。
///
/// 为什么是工厂而不是 EnterAsync：主壳的引擎是**窗口级常驻**的（工具栏、树、属性面板
/// 一直存在，跨工程复用），不是"每打开一个工程就新建一个会话"。工厂在窗口构造时
/// 调用一次，语义和真实生命周期一致。
/// </summary>
public interface IProbeEngineProvider
{
    IProbeSession CreateProbeSession();

    /// <summary>
    /// 启动本引擎是否需要外部 Python 解释器。PyQt 需要；WPF 等进程内探针不需要。
    /// 主壳据此决定「解释器栏」是否显示、启动前是否强制校验 python.exe。
    /// </summary>
    bool RequiresPythonRuntime => true;
}

/// <summary>
/// 提供"网页模式"引擎（WebView2 生命周期、CDP、回写）。HTML 包实现它。
/// </summary>
public interface IWebEngineProvider
{
    IWebModeController CreateWebController(IHostServices host, EngineUi ui);
}

/// <summary>
/// 主壳交给引擎的 UI 引用：右侧浏览器列、控件树、属性面板都由壳持有，
/// 引擎只往里填内容，不负责布局。浏览器控件用 object 传，避免契约绑死 WebView2 包。
/// </summary>
public sealed record EngineUi(
    Window Owner,
    System.Windows.Controls.TreeView Tree,
    System.Windows.Controls.ScrollViewer PropsScroll,
    System.Windows.Controls.StackPanel PropsPanel);

/// <summary>
/// 主壳提供给功能包的公共能力。功能包不直接碰 MainWindow，避免和某一个壳版本绑死。
/// </summary>
public interface IHostServices
{
    ObservableCollection<UiNode> TreeRoots { get; }
    Panel PropsPanel { get; }
    /// <summary>弹窗的归属窗口（功能包自己 new 的窗口需要它）。</summary>
    Window Owner { get; }

    void Log(string message);
    void SetStatus(string text, bool ok);

    // ---- 弹窗：功能包不引用宿主 UI，统一走这里 ----
    // ---- 壳持有的用户设置：功能包不自己存配置，避免两份状态 ----
    string? AndroidProjectPath { get; set; }
    string? AndroidLastHost { get; set; }
    void SaveSettings();

    bool Confirm(string title, string message, string okText = "确认", bool danger = false);
    void Info(string title, string message);
    void Warn(string title, string message);
    void Error(string title, string message, string? detail = null);
    AskResult Ask(string title, string message, string? detail, params AskOption[] options);

    /// <summary>取色器。返回 null 表示用户取消。</summary>
    System.Windows.Media.Color? PickColor(System.Windows.Media.Color initial);

    /// <summary>MCP 快照（同一份 tree.json；参数是 object，主壳不需要认识具体节点类型）。</summary>
    void ExportMcpSnapshot(object tree, string page, string title);

    /// <summary>
    /// 备份 → 写入 → 记历史。功能包只描述"改了哪些文件的哪些行"，备份目录、
    /// 历史文件与保留策略都由宿主决定（见 ChangeHistory）。
    /// </summary>
    (bool Ok, string Message) ApplyWithHistory(
        string projectPath,
        string source,
        IReadOnlyList<(string File, List<ChangeEdit> Edits)> files,
        Func<(bool Ok, string Message)> write,
        IReadOnlyList<string>? skipped = null);
}

/// <summary>三态询问的结果。</summary>
public enum AskResult
{
    Yes,
    No,
    Cancel,
}

/// <summary>三态询问的一个按钮：文案 + 结果 + 是否主按钮 + 是否危险动作。</summary>
public sealed record AskOption(string Text, AskResult Result, bool IsDefault = false, bool Danger = false);
