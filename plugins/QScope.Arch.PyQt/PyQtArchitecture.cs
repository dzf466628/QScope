// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.PyQt;

/// <summary>
/// PyQt 工程的认领规则：约定的入口 `main.py`。
///
/// 优先级 40 高于网页（30）：与主壳历史行为一致——含 main.py 的目录优先当 PyQt 工程。
/// </summary>
public sealed class PyQtProjectProbe : IProjectProbe
{
    public int Priority => 40;

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(folder, EntryProbe.PyQtEntry)))
                return new ProjectMatch("pyqt", EntryProbe.PyQtEntry, "PyQt");
        }
        catch { /* 目录不可读就当认不出 */ }
        return null;
    }
}

/// <summary>
/// PyQt 功能包的描述符：主壳靠它把 PyQt 工程收进工程库、显示徽标。
/// 清单来自包内 `arch.json`（嵌入资源），与打包脚本共用同一份。
/// </summary>
public sealed class PyQtArchitecture : IArchitectureDescriptor, IProbeEngineProvider, ICheckupProvider
{
    public ICheckupProvider Checkup { get; } = new PyQtCheckup();

    public void ScanStatic(string projectRoot, CheckupIntro intro) => Checkup.ScanStatic(projectRoot, intro);
    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.SectionsFromTree(tree, projectRoot);
    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.Warnings(tree, projectRoot);

    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new PyQtProjectProbe();

    /// <summary>提供探针引擎：主壳在窗口构造时调用一次，之后跨工程复用。</summary>
    public IProbeSession CreateProbeSession() => new ProbeSession();

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(PyQtArchitecture).Assembly, "QScope.Arch.PyQt.arch.json");
        if (m == null)
            throw new InvalidOperationException("PyQt 功能包清单加载失败：" + err);
        return m;
    }
}
