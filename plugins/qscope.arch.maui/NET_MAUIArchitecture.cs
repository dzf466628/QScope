// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Arch.Uia;
using QScope.Sdk;

namespace QScope.Arch.NET_MAUI;

/// <summary>
/// .NET MAUI 功能包描述符：清单读嵌入的 arch.json，工程识别走 NET_MAUIProjectProbe。
/// Windows 上的 MAUI 就是 WinUI 3，探测通道与 WinUI 包共用进程外 UIA。
/// </summary>
public sealed class NET_MAUIArchitecture : IArchitectureDescriptor, IProbeEngineProvider
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new NET_MAUIProjectProbe();

    public IProbeSession CreateProbeSession() => new UiaProbeSession();

    /// <summary>不需要外部 Python 解释器（UIA 是宿主进程外通道）。</summary>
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
