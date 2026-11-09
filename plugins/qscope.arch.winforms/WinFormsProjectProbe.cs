// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Winforms;

/// <summary>WinForms 工程探测：csproj 带 UseWindowsForms（不含 WPF/WinUI/MAUI 标记）。</summary>
public sealed class WinFormsProjectProbe : IProjectProbe
{
    public int Priority => 40;

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            foreach (var csproj in Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            {
                if (csproj.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    || csproj.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
                var s = File.ReadAllText(csproj);
                if (!s.Contains("UseWindowsForms", StringComparison.OrdinalIgnoreCase)) continue;
                // WPF / WinUI / MAUI 的 csproj 常同时带 UseWindowsForms（布局兼容）——让位给更明确的包
                if (s.Contains("UseWPF", StringComparison.OrdinalIgnoreCase)
                    || s.Contains("UseWinUI", StringComparison.OrdinalIgnoreCase)
                    || s.Contains("UseMaui", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(csproj);
                return new ProjectMatch("winforms", null, name);
            }
        }
        catch { }
        return null;
    }
}
