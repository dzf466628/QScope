// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.RegularExpressions;

namespace QScope.Host.Services;

/// <summary>设备上这个包的状态（是否安装、装的哪个版本，以及本地构建是什么版本）。</summary>
public sealed record AndroidAppState(
    string Package,
    string? LocalVersion,
    string? DeviceVersion,
    bool Installed,
    string? ApkPath)
{
    /// <summary>值得提示安装：没装，或者装的不是当前构建。</summary>
    public bool NeedsInstall =>
        Package.Length > 0 && ApkPath != null
        && (!Installed
            || (LocalVersion != null && DeviceVersion != null
                && !string.Equals(LocalVersion, DeviceVersion, StringComparison.OrdinalIgnoreCase)));

    public string DeviceLabel => Installed ? (DeviceVersion ?? "已安装") : "未安装";
}

/// <summary>
/// 连上设备后自动核对「设备上的包」和「工程里的构建产物」。
///
/// 为什么值得做：扫码连上之后，用户接下来必然要点「抓取界面」——可如果手机上
/// 装的是上一版（或者压根没装），抓出来的树跟源码对不上，改完属性回写也不会生效，
/// 看起来就像"QScope 改不动"。所以连上就把这件事查清楚，缺什么直接问要不要装。
/// </summary>
public static class AndroidAppCheck
{
    /// <summary>
    /// 探测包名与版本。包名优先取 gradle 的 applicationId，其次 namespace；
    /// 版本比对用 versionName（人看得懂），因为 versionCode 每次构建不一定变。
    /// </summary>
    public static AndroidAppState Inspect(string adb, string? serial, string? projectRoot)
    {
        string root = projectRoot ?? "";
        string? gradle = FindGradleFile(root);
        string? package = gradle == null ? null : ReadValue(gradle, "applicationId") ?? ReadValue(gradle, "namespace");
        string? localVersion = gradle == null ? null : ReadValue(gradle, "versionName");
        string? apk = string.IsNullOrEmpty(root) ? null : AndroidBuild.FindApk(root);

        if (package == null || string.IsNullOrEmpty(serial))
            return new AndroidAppState(package ?? "", localVersion, null, false, apk);

        // dumpsys package 的输出在部分 ROM 上是几十 KB，这里只关心版本两行
        var dump = AndroidBridge.Run(adb, $"-s {serial} shell dumpsys package {package}", 20000);
        string output = dump.Output;
        bool installed = output.Contains("versionName=") || output.Contains("versionCode=");
        string? deviceVersion = Match(output, @"versionName=(\S+)");
        return new AndroidAppState(package, localVersion, deviceVersion, installed, apk);
    }

    /// <summary>找模块的 build.gradle(.kts)：优先 app 模块，否则取第一个带 applicationId 的。</summary>
    private static string? FindGradleFile(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        foreach (string name in new[] { "build.gradle.kts", "build.gradle" })
        {
            string app = Path.Combine(root, "app", name);
            if (File.Exists(app)) return app;
            string top = Path.Combine(root, name);
            if (File.Exists(top)) return top;
        }
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                foreach (string name in new[] { "build.gradle.kts", "build.gradle" })
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { /* 目录不可读 */ }
        return null;
    }

    /// <summary>读 `key = "value"` 或 `key "value"`（kts 与 groovy 两种写法都认）。</summary>
    private static string? ReadValue(string path, string key)
    {
        try
        {
            string text = File.ReadAllText(path);
            var m = Regex.Match(text, key + @"\s*=?\s*""([^""]+)""");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    private static string? Match(string text, string pattern)
    {
        var m = Regex.Match(text, pattern);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}
