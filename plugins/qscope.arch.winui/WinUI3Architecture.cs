// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.WinUI3;

/// <summary>WinUI 3 功能包描述符：清单读嵌入的 arch.json，工程识别走 WinUI3ProjectProbe。</summary>
public sealed class WinUI3Architecture : IArchitectureDescriptor
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new WinUI3ProjectProbe();

    /// <summary>宿主内置能力，不需要外部 Python 解释器。</summary>
    public bool RequiresPythonRuntime => false;

    private static ArchitectureManifest LoadManifest()
    {
        var (m, err) = ArchitectureManifestReader.FromAssembly(
            typeof(WinUI3Architecture).Assembly, "QScope.Arch.WinUI3.arch.json");
        if (m == null)
            throw new InvalidOperationException("WinUI 3 包清单无效：" + err);
        return m;
    }
}
