// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.NET_MAUI;

/// <summary>.NET MAUI 功能包描述符：清单读嵌入的 arch.json，工程识别走 NET_MAUIProjectProbe。</summary>
public sealed class NET_MAUIArchitecture : IArchitectureDescriptor
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new NET_MAUIProjectProbe();

    /// <summary>宿主内置能力，不需要外部 Python 解释器。</summary>
    public bool RequiresPythonRuntime => false;

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(NET_MAUIArchitecture).Assembly, "QScope.Arch.NET_MAUI.arch.json");
        if (m == null)
            throw new InvalidOperationException(".NET MAUI 包清单无效：" + err);
        return m;
    }
}
