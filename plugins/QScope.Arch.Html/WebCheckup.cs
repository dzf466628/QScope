// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using QScope.Sdk;

namespace QScope.Arch.Html;

/// <summary>
/// 网页工程体检：静态页可直接存回文件（green）；需要启动命令的页能改能看但不存回（yellow）。
/// node_modules / CDN 外链是不该碰的（red）。
/// </summary>
public sealed class WebCheckup : ICheckupProvider
{
    private static readonly string[] SkipDirs = { "node_modules", ".git", "dist", "build", "__pycache__" };

    /// <summary>静态判断结果在 ScanStatic 里记下来，Sections 用（同一次体检内有效）。</summary>
    private bool _isStatic = true;
    private string _entry = "index.html";

    public void ScanStatic(string projectRoot, CheckupIntro intro)
    {
        intro.TypeName = "HTML";
        intro.Title = new DirectoryInfo(projectRoot).Name;
        // 实例字段要重置：同一会话体检第二个 web 工程时不能带着上一个的入口
        _entry = "index.html";

        int files = 0, lines = 0;
        foreach (var ext in new[] { "*.html", "*.css", "*.js", "*.ts" })
            foreach (var file in CheckupWalk.EnumerateSources(projectRoot, ext, "node_modules", "dist", "build"))
            {
                files++;
                try { lines += File.ReadLines(file).Count(); } catch { }
                if (_entry == "index.html" && Path.GetFileName(file).Equals("index.html", StringComparison.OrdinalIgnoreCase)
                    && Path.GetDirectoryName(file) == projectRoot)
                    _entry = Path.GetFileName(file);
            }

        // 静态判断与主壳的工程认领同一口径：有 package.json 就当需要启动命令
        bool needsServer = File.Exists(Path.Combine(projectRoot, "package.json"));
        _isStatic = !needsServer;
        _entry = needsServer ? "(由启动命令决定)" : _entry;

        intro.FileCount = files;
        intro.CodeLines = lines;
        intro.Entry = _entry;
        intro.Summary = needsServer
            ? "需要启动命令的网页工程（能改能看，不存回）"
            : "静态网页（改完能直接存回文件）";
    }

    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        var sections = new List<CheckupSection>();
        if (tree == null || tree.Count == 0)
        {
            sections.Add(new CheckupSection
            {
                Name = "页面元素", Tone = "yellow",
                Note = "页面还没加载好，本次未能检测；进主程序后刷新即可",
            });
            return sections;
        }

        int text = 0, color = 0, box = 0, total = 0;
        foreach (var n in CheckupWalk.Walk(tree))
        {
            total++;
            if (!string.IsNullOrWhiteSpace(n.Name)) text++;
            if (!string.IsNullOrWhiteSpace(n.Fg) || !string.IsNullOrWhiteSpace(n.Bg)) color++;
            if (n.W > 0 && n.H > 0) box++;
        }

        string tone = _isStatic ? "green" : "yellow";
        string suffix = _isStatic ? "静态页改完存回文件" : "本页由服务端渲染，改完只在本页生效";
        sections.Add(new CheckupSection
        {
            Name = "文字", Tone = tone, Detectable = text, Writable = _isStatic ? text : 0,
            Note = suffix,
        });
        sections.Add(new CheckupSection
        {
            Name = "颜色与背景", Tone = tone, Detectable = color, Writable = _isStatic ? color : 0,
            Note = suffix,
        });
        sections.Add(new CheckupSection
        {
            Name = "大小与位置", Tone = tone, Detectable = box, Writable = _isStatic ? box : 0,
            Note = suffix,
        });
        sections.Add(new CheckupSection
        {
            Name = "不该修改：依赖与外链", Tone = "red",
            Note = "node_modules 和 CDN 上的资源不是你的源码，改了下次更新就被覆盖",
        });
        return sections;
    }

    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        var list = new List<string>();
        if (!_isStatic)
            list.Add("这个工程需要启动命令才能跑：改动即时可见，但不会写回源文件。");
        return list;
    }
}
