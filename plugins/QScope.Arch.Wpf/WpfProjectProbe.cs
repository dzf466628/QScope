// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.RegularExpressions;

namespace QScope.Arch.Wpf;

/// <summary>
/// WPF 工程分型：目录里有带 &lt;UseWPF&gt;true&lt;/UseWPF&gt; 的 csproj 才认领。
/// Entry 存 csproj 文件名（不是易变的 bin 路径）——输出 exe 由会话启动时解析。
/// </summary>
public sealed class WpfProjectProbe : IProjectProbe
{
    public int Priority => 20;   // PyQt 40 > Html 30 > WPF 20 > Android 10

    private static readonly Regex UseWpf = new(@"<UseWPF>\s*true\s*</UseWPF>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            foreach (string csproj in Directory.GetFiles(folder, "*.csproj"))
            {
                string text = File.ReadAllText(csproj);
                if (!UseWpf.IsMatch(text)) continue;

                string name = Path.GetFileNameWithoutExtension(csproj);
                return new ProjectMatch("wpf", Path.GetFileName(csproj), name);
            }
        }
        catch { /* 读不了就当不是 WPF 工程 */ }
        return null;
    }
}
