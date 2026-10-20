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
    /// 分型：含 main.py → pyqt；否则含网页入口 → web；都不是 → null。
    /// entry 输出相对文件名（工程记录里存这个，比绝对路径更耐搬移）。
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
        entry = null;
        return null;
    }
}
