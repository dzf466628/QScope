// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.NET_MAUI;

/// <summary>NET_MAUI 工程探测（逻辑与 ShellFrameworks 兜底一致；包在场时由这里正式认领）。</summary>
public sealed class NET_MAUIProjectProbe : IProjectProbe
{
    public int Priority => 30;   // 比通用兜底优先；低于 WPF/PyQt 的特异性探测

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            foreach (var csproj in Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            {
                if (csproj.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    || csproj.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
                var s = File.ReadAllText(csproj);
                if (s.Contains("UseMaui", StringComparison.OrdinalIgnoreCase) || s.Contains("Microsoft.Maui", StringComparison.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileNameWithoutExtension(csproj);
                    return new ProjectMatch("maui", null, name);
                }
            }
        }
        catch { return null; }
        return null;
    }
}
