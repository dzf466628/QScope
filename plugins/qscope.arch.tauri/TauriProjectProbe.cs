// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Arch.Tauri;

/// <summary>Tauri 工程探测（逻辑与 ShellFrameworks 兜底一致；包在场时由这里正式认领）。</summary>
public sealed class TauriProjectProbe : IProjectProbe
{
    public int Priority => 30;   // 比通用兜底优先；低于 WPF/PyQt 的特异性探测

    public ProjectMatch? Detect(string folder)
    {
        try
        {
            var conf = Path.Combine(folder, "src-tauri", "tauri.conf.json");
            if (!File.Exists(conf)) return null;
            string? devUrl = null, distDir = null;
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(conf)))
            {
                if (doc.RootElement.TryGetProperty("build", out var build))
                {
                    devUrl = build.TryGetProperty("devUrl", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String ? d.GetString() : null;
                    distDir = (build.TryGetProperty("frontendDist", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.String ? f.GetString() : null)
                           ?? (build.TryGetProperty("distDir", out var dd) && dd.ValueKind == System.Text.Json.JsonValueKind.String ? dd.GetString() : null);
                }
            }
            // frontendDist 相对 tauri.conf.json 所在目录（src-tauri）
            string? entry = null;
            if (!string.IsNullOrEmpty(distDir))
            {
                var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(conf)!, distDir.Replace('/', Path.DirectorySeparatorChar)));
                var idx = Path.Combine(full, "index.html");
                if (File.Exists(idx)) entry = Path.GetRelativePath(folder, idx).Replace('\\', '/');
            }
            entry ??= devUrl ?? "dist/index.html";
            var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
            return new ProjectMatch("tauri", entry, name);
        }
        catch { return null; }
        return null;
    }
}
