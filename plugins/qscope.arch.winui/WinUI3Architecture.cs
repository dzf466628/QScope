// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Arch.Uia;
using QScope.Sdk;

namespace QScope.Arch.WinUI3;

/// <summary>
/// WinUI 3 功能包描述符：清单读嵌入的 arch.json，工程识别走 WinUI3ProjectProbe。
/// 探测通道用进程外 UIA（QScope.Arch.Uia）：读树 / 实时改文本与勾选；
/// 源码回写需要 XAML 映射层，暂不支持（会话内明确说明，不假装成功）。
/// </summary>
public sealed class WinUI3Architecture : IArchitectureDescriptor, IProbeEngineProvider
{
    public ArchitectureManifest Manifest { get; } = LoadManifest();

    public IProjectProbe Prober { get; } = new WinUI3ProjectProbe();

    public IProbeSession CreateProbeSession() => new UiaProbeSession();

    /// <summary>不需要外部 Python 解释器（UIA 是宿主进程外通道）。</summary>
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
