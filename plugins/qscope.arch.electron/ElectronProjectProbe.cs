// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Electron;

/// <summary>Electron 工程探测（逻辑与 ShellFrameworks 兜底一致；包在场时由这里正式认领）。</summary>
public sealed class ElectronProjectProbe : IProjectProbe
{
    public int Priority => 30;   // 比通用兜底优先；低于 WPF/PyQt 的特异性探测

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            var pkgPath = Path.Combine(folder, "package.json");
            if (!File.Exists(pkgPath)) return null;
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pkgPath)))
            {
                bool isElectron = false;
                if (doc.RootElement.TryGetProperty("dependencies", out var deps)
                    && deps.EnumerateObject().Any(p => string.Equals(p.Name, "electron", StringComparison.OrdinalIgnoreCase)))
                    isElectron = true;
                if (!isElectron && doc.RootElement.TryGetProperty("devDependencies", out var dev)
                    && dev.EnumerateObject().Any(p => string.Equals(p.Name, "electron", StringComparison.OrdinalIgnoreCase)))
                    isElectron = true;
                if (!isElectron) return null;
            }

            // 入口 html：main.js 的 loadFile(...)；dev server 的 loadURL(...) 存进 Entry
            string mainFile = "main.js";
            try
            {
                using var doc2 = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pkgPath));
                if (doc2.RootElement.TryGetProperty("main", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String)
                    mainFile = m.GetString() ?? mainFile;
            }
            catch { }
            var mainPath = Path.GetFullPath(Path.Combine(folder, mainFile.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(mainPath))
                mainPath = new[] { "main.js", "main.cjs", "main.mts", "index.js", "index.cjs" }
                    .Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists) ?? mainPath;

            string? entry = null;
            if (File.Exists(mainPath))
            {
                var src = File.ReadAllText(mainPath);
                var f = System.Text.RegularExpressions.Regex.Match(src,
                    @"loadFile\s*\(\s*[""']([^""']*\.html)[""']");
                if (f.Success)
                {
                    var rel = f.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar).TrimStart('.', '/', '\\');
                    var full = Path.GetFullPath(Path.Combine(folder, rel));
                    if (File.Exists(full)) entry = Path.GetRelativePath(folder, full);
                }
                if (entry == null)
                {
                    var u = System.Text.RegularExpressions.Regex.Match(src,
                        @"loadURL\s*\(\s*[""'](https?://(localhost|127\.0\.0\.1):\d+[^""']*)[""']");
                    if (u.Success) entry = u.Groups[1].Value;   // dev server 地址，宿主按映射会话接管
                }
            }
            if (entry == null) entry = "index.html";
            var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
            return new ProjectMatch("electron", entry, name);
        }
        catch { return null; }
        return null;
    }
}
