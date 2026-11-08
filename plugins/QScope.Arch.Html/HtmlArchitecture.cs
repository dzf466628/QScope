// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Html;

/// <summary>
/// 网页工程的认领规则：目录里有 index / default / home / main.html 之一。
///
/// 优先级 30 低于 PyQt（40）：同一个目录里既有 main.py 又有 index.html 时，
/// 按 PyQt 工程算——这是主壳一直以来的行为，不能因为拆包而改变。
/// </summary>
public sealed class HtmlProjectProbe : IProjectProbe
{
    public int Priority => 30;

    public ProjectMatch? Detect(string folder)
    {
        var entry = EntryProbe.FindWebEntry(folder);
        return entry == null ? null : new ProjectMatch("web", entry, "Web");
    }
}

/// <summary>
/// HTML 功能包的描述符：主壳靠它把网页工程收进工程库、显示徽标。
///
/// 清单直接从包内 `arch.json`（嵌入资源）读取，不在代码里另抄一份 id/版本——
/// 打包脚本和功能包读同一份文件，抄错导致的"装上了但主壳认不出"从源头消失。
/// </summary>
public sealed class HtmlArchitecture : IArchitectureDescriptor, IWebEngineProvider, ICheckupProvider
{
    public ICheckupProvider Checkup { get; } = new WebCheckup();

    public void ScanStatic(string projectRoot, CheckupIntro intro) => Checkup.ScanStatic(projectRoot, intro);
    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.SectionsFromTree(tree, projectRoot);
    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.Warnings(tree, projectRoot);

    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new HtmlProjectProbe();

    /// <summary>提供网页引擎：浏览器由本包创建，宿主只把 View 挂进布局。</summary>
    public IWebModeController CreateWebController(IHostServices host, EngineUi ui)
        => new WebModeController(host, ui.Owner, ui.Tree, ui.PropsScroll, ui.PropsPanel);

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(HtmlArchitecture).Assembly, "QScope.Arch.Html.arch.json");
        if (m == null)
            throw new InvalidOperationException("HTML 功能包清单加载失败：" + err);
        return m;
    }
}
