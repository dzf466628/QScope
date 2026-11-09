// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Winforms;

/// <summary>WinForms 功能包描述符：清单读嵌入的 arch.json，探针会话不需要 Python。</summary>
public sealed class WinFormsArchitecture : IArchitectureDescriptor, IProbeEngineProvider
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new WinFormsProjectProbe();

    public IProbeSession CreateProbeSession() => new WinFormsProbeSession();

    /// <summary>进程内探针：不需要外部 Python 解释器。</summary>
    public bool RequiresPythonRuntime => false;

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(WinFormsArchitecture).Assembly, "QScope.Arch.Winforms.arch.json");
        if (m == null)
            throw new InvalidOperationException("WinForms 包清单无效：" + err);
        return m;
    }
}
