// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Electron;

/// <summary>Electron 功能包描述符：清单读嵌入的 arch.json，工程识别走 ElectronProjectProbe。</summary>
public sealed class ElectronArchitecture : IArchitectureDescriptor
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new ElectronProjectProbe();

    /// <summary>宿主内置能力，不需要外部 Python 解释器。</summary>
    public bool RequiresPythonRuntime => false;

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(ElectronArchitecture).Assembly, "QScope.Arch.Electron.arch.json");
        if (m == null)
            throw new InvalidOperationException("Electron 包清单无效：" + err);
        return m;
    }
}
