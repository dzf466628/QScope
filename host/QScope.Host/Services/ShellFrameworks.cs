// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>
/// 宿主内置框架识别：Electron / Tauri / WinUI 3 / .NET MAUI（WinForms 走独立架构包，
/// 这里只做包缺失时的兜底识别）。这些框架不需要独立架构包：
/// · Electron / Tauri —— 渲染层就是网页，QScope 内嵌 WebView2 直接加载入口页面，
///   复用整条静态网页 / 映射会话链路（file:// 回写、React/Vue 定位回写全部生效）。
///   诚实边界：Electron 的主进程 / preload / nodeIntegration 逻辑不执行，
///   依赖 IPC 的页面会缺功能（只做渲染层预览与回写）。
/// · WinUI 3 / MAUI —— Windows 目标编译成 WinUI 3，走宿主内置 UIA（UI Automation）
///   进程外通道：树定位 + 文本回写（ValuePattern）；样式属性 UIA 不暴露，诚实标注只读。
///
/// 识别结果 <see cref="Match"/>：Kind 进工程库；网页类框架给 Entry（html 相对路径）
/// 或 DevUrl（vite dev server 等），打开流程按此接管。
/// </summary>
public static class ShellFrameworks
{
    public sealed record Match(string Kind, string? Entry, string? DevUrl);

    /// <summary>识别顺序即优先级：Tauri（tauri.conf.json 最明确）→ Electron → csproj 系。</summary>
    public static Match? Detect(string folder)
    {
        try { return DetectTauri(folder) ?? DetectElectron(folder) ?? DetectCsprojFamily(folder); }
        catch { return null; }
    }

    // ---------------- Electron ----------------

    private static Match? DetectElectron(string folder)
    {
        var pkgPath = Path.Combine(folder, "package.json");
        if (!File.Exists(pkgPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pkgPath));
            if (!HasDep(doc.RootElement, "electron")) return null;

            // main 字段（默认 main.js / index.js）；入口 html 从 main 文件的 loadFile() 里解析
            string mainFile = "main.js";
            if (doc.RootElement.TryGetProperty("main", out var mainEl)
                && mainEl.ValueKind == JsonValueKind.String)
                mainFile = mainEl.GetString() ?? mainFile;
            var mainPath = Path.GetFullPath(Path.Combine(folder, mainFile.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(mainPath))
                mainPath = new[] { "main.js", "main.cjs", "main.mts", "index.js", "index.cjs" }
                    .Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists) ?? mainPath;

            string? entry = null, devUrl = null;
            if (File.Exists(mainPath))
            {
                var src = File.ReadAllText(mainPath);
                // loadFile('renderer/index.html') / loadFile("./ui/main.html")——相对 app 根
                var m = System.Text.RegularExpressions.Regex.Match(src,
                    @"loadFile\s*\(\s*[""']([^""']*\.html)[""']");
                if (m.Success)
                {
                    // 不能 TrimStart('.', '/')：那会把 loadFile('../outside.html')
                    // 变成「工程内的 outside.html」，路径语义整个错掉。
                    var rawRel = m.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar);
                    var full = Path.GetFullPath(Path.Combine(folder, rawRel));
                    var rootDir = Path.GetFullPath(folder)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
                    // 文件不存在也记下入口：还没构建时能给出准确提示，而不是含糊的「没有入口」
                    if (full.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                        entry = Path.GetRelativePath(folder, full).Replace('\\', '/');
                }
                if (entry == null)
                {
                    // dev 模式（electron-vite / webpack-dev-server）：loadURL('http://localhost:5173')
                    var u = System.Text.RegularExpressions.Regex.Match(src,
                        @"loadURL\s*\(\s*[""'](https?://(localhost|127\.0\.0\.1):\d+[^""']*)[""']");
                    if (u.Success) devUrl = u.Groups[1].Value;
                }
            }
            if (entry == null && devUrl == null)
            {
                // 解析不出入口也认领（至少卡片能进库、日志里给明确指引）
                entry = "index.html";
            }
            return new Match("electron", entry, devUrl);
        }
        catch { return null; }
    }

    // ---------------- Tauri ----------------

    private static Match? DetectTauri(string folder)
    {
        // src-tauri/tauri.conf.json（v1/v2 同名）或 package.json 的 @tauri-apps/cli
        var conf = Path.Combine(folder, "src-tauri", "tauri.conf.json");
        if (!File.Exists(conf)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(conf));
            var root = doc.RootElement;

            // v2: build.devUrl / build.frontendDist；v1: build.devPath / build.distDir
            string? devUrl = null, distDir = null;
            if (root.TryGetProperty("build", out var build))
            {
                devUrl = Str(build, "devUrl") ?? Str(build, "devPath");
                distDir = Str(build, "frontendDist") ?? Str(build, "distDir");
            }

            string? entry = null;
            if (!string.IsNullOrEmpty(distDir))
            {
                if (distDir!.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    devUrl ??= distDir;
                }
                else
                {
                    // frontendDist/distDir 相对 tauri.conf.json 所在目录（src-tauri），不是工程根。
                    // 目录还没构建也把入口路径记下来——打开时会明确提示「可能还没构建」。
                    var confDir = Path.GetDirectoryName(conf)!;
                    var full = Path.GetFullPath(Path.Combine(confDir, distDir.Replace('/', Path.DirectorySeparatorChar)));
                    var rootDir = Path.GetFullPath(folder)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
                    if (full.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
                        entry = Path.GetRelativePath(folder, Path.Combine(full, "index.html")).Replace('\\', '/');
                }
            }
            // dist 目录没 index.html（还没构建）也认领——devUrl 或指引优先
            return new Match("tauri", entry, devUrl);
        }
        catch { return null; }
    }

    // ---------------- WinUI 3 / MAUI / WinForms（csproj 系） ----------------

    private static Match? DetectCsprojFamily(string folder)
    {
        foreach (var csproj in Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
        {
            if (csproj.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || csproj.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            try
            {
                var s = File.ReadAllText(csproj);
                if (s.Contains("UseMaui", StringComparison.OrdinalIgnoreCase) || s.Contains("Microsoft.Maui", StringComparison.OrdinalIgnoreCase))
                    return new Match("maui", null, null);
                if (s.Contains("UseWinUI", StringComparison.OrdinalIgnoreCase) || s.Contains("WindowsAppSDK", StringComparison.OrdinalIgnoreCase))
                    return new Match("winui", null, null);
                if (s.Contains("UseWindowsForms", StringComparison.OrdinalIgnoreCase) || s.Contains("System.Windows.Forms", StringComparison.OrdinalIgnoreCase))
                    return new Match("winforms", null, null);
            }
            catch { /* 单个 csproj 读坏不影响整体 */ }
        }
        return null;
    }

    // ---------------- 工具 ----------------

    private static bool HasDep(JsonElement root, string name)
        => new[] { "dependencies", "devDependencies" }.Any(sec =>
            root.TryGetProperty(sec, out var o) && o.ValueKind == JsonValueKind.Object
            && o.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)));

    private static string? Str(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
