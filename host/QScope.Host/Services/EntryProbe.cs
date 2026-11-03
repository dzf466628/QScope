// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;

namespace QScope.Host.Services;

/// <summary>
/// 工程入口探测 / 分型。单独放一个不依赖 WebView2 的类，是因为工程库（ProjectStore）
/// 也要用它 —— 如果直接调 WebBridge，迁数据这种事就被迫拖上整个内嵌浏览器依赖。
/// WebBridge 的入口候选从这里取，保证只有一份定义。
/// </summary>
public static class EntryProbe
{
    /// <summary>网页工程入口文件候选（按优先级）。</summary>
    public static readonly string[] WebEntries =
        { "index.html", "default.html", "home.html", "main.html" };

    /// <summary>PyQt 工程入口：约定的 main.py。</summary>
    public const string PyQtEntry = "main.py";

    public static string? FindWebEntry(string dir)
    {
        try
        {
            foreach (var e in WebEntries)
                if (File.Exists(System.IO.Path.Combine(dir, e))) return e;
        }
        catch { /* 目录不可读 */ }
        return null;
    }

    /// <summary>
    /// 分型：含 main.py → pyqt；含网页入口 → web；是 Gradle 工程 → android；都不是 → null。
    /// entry 输出相对文件名（工程记录里存这个，比绝对路径更耐搬移）。
    /// Android 没有"入口文件"这个概念，entry 恒为 null。
    /// </summary>
    public static string? Detect(string dir, out string? entry)
    {
        try
        {
            if (File.Exists(System.IO.Path.Combine(dir, PyQtEntry)))
            {
                entry = PyQtEntry;
                return "pyqt";
            }
        }
        catch { /* 目录不可读 */ }

        var web = FindWebEntry(dir);
        if (web != null)
        {
            entry = web;
            return "web";
        }

        // Android：没有 main.py、也没有 html 入口，但它是个完整工程。
        // 以前这里直接返回 null，用户点「添加工程」只会收到"既没有 PyQt 入口也没有网页入口"，
        // 看起来像工程坏了——其实只是分型没认出第三类。
        if (IsAndroidProject(dir))
        {
            entry = null;
            return "android";
        }

        entry = null;
        return null;
    }

    /// <summary>
    /// 这个文件夹是不是 Android 工程（Gradle 工程 + 某个模块下有 src/main/res）。
    ///
    /// 为什么要在分型之外单独判一次：Android 不走「添加工程」（工程库只收 pyqt/web），
    /// 但用户的第一反应一定是点「添加工程」。不认出来就只能回一句
    /// 「既没有 PyQt 入口也没有网页入口」——把「入口用错了」说成「你的工程不对」，
    /// 而工程本身完全正常。
    /// </summary>
    public static bool IsAndroidProject(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            bool hasGradle = File.Exists(System.IO.Path.Combine(dir, "settings.gradle"))
                          || File.Exists(System.IO.Path.Combine(dir, "settings.gradle.kts"));
            if (!hasGradle) return false;

            if (Directory.Exists(System.IO.Path.Combine(dir, "app", "src", "main", "res")))
                return true;

            // 单模块但模块名不叫 app：只往下看一层，不把整个仓库翻一遍
            foreach (string module in Directory.EnumerateDirectories(dir))
            {
                if (Directory.Exists(System.IO.Path.Combine(module, "src", "main", "res")))
                    return true;
            }
        }
        catch { /* 目录不可读就当不是 */ }
        return false;
    }
}
