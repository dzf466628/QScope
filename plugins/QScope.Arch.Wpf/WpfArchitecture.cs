// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Arch.Wpf;

/// <summary>WPF 功能包描述符：清单读嵌入的 arch.json，探针会话不需要 Python。</summary>
public sealed class WpfArchitecture : IArchitectureDescriptor, IProbeEngineProvider, ICheckupProvider
{
    public ICheckupProvider Checkup { get; } = new WpfCheckup();

    public void ScanStatic(string projectRoot, CheckupIntro intro) => Checkup.ScanStatic(projectRoot, intro);
    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.SectionsFromTree(tree, projectRoot);
    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => Checkup.Warnings(tree, projectRoot);

    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new WpfProjectProbe();

    public IProbeSession CreateProbeSession() => new WpfProbeSession();

    /// <summary>进程内探针：不需要外部 Python 解释器，主壳据此隐藏解释器栏。</summary>
    public bool RequiresPythonRuntime => false;

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(WpfArchitecture).Assembly, "QScope.Arch.Wpf.arch.json");
        if (m == null)
            throw new InvalidOperationException("WPF 包清单无效：" + err);
        return m;
    }
}
