// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using QScope.Sdk;

namespace QScope.Arch.Wpf;

/// <summary>
/// WPF 工程体检：csproj/XAML 计数 + 探针树的 x:Name 统计。
/// 可回写的硬依据是 ObjectName（x:Name）——探针回写靠它定位 XAML 里的标签；
/// 没有 x:Name 的控件是运行时生成的，只能看不能存。
/// </summary>
public sealed class WpfCheckup : ICheckupProvider
{
    private static readonly string[] SkipDirs = { "bin", "obj", ".git", ".vs", "packages" };

    public void ScanStatic(string projectRoot, CheckupIntro intro)
    {
        intro.TypeName = "WPF 工程";
        intro.Title = new DirectoryInfo(projectRoot).Name;

        int files = 0, lines = 0, xaml = 0;
        string? tfm = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in new[] { "*.cs", "*.xaml", "*.csproj", "*.sln" })
            foreach (var file in CheckupWalk.EnumerateSources(projectRoot, ext, "bin", "obj", ".git", ".vs", "packages"))
            {
                if (!seen.Add(file)) continue;
                files++;
                try
                {
                    foreach (string line in File.ReadLines(file))
                    {
                        lines++;
                        if (tfm == null && line.Contains("<TargetFramework>"))
                        {
                            int a = line.IndexOf('>') + 1, b = line.IndexOf('<', a);
                            if (a > 0 && b > a) tfm = line[a..b].Trim();
                        }
                    }
                }
                catch { }
                if (ext == "*.xaml") xaml++;
            }

        intro.FileCount = files;
        intro.CodeLines = lines;
        intro.Entry = "(由 csproj 的 StartupUri / App 决定)";
        intro.FrameworkVersion = tfm ?? ".NET";
        intro.Summary = xaml > 0
            ? $"C# + XAML 桌面程序（{xaml} 个 XAML 界面文件）"
            : "C# 桌面程序";
    }

    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        var sections = new List<CheckupSection>();
        if (tree == null || tree.Count == 0)
        {
            sections.Add(new CheckupSection
            {
                Name = "界面控件", Tone = "yellow",
                Note = "程序还没抓到界面树，本次未能检测；进主程序后刷新即可",
            });
            return sections;
        }

        int named = 0, text = 0, styled = 0, anon = 0, total = 0;
        foreach (var n in CheckupWalk.Walk(tree))
        {
            total++;
            bool hasName = !string.IsNullOrWhiteSpace(n.ObjectName);
            if (hasName) named++; else anon++;
            if (!string.IsNullOrWhiteSpace(n.Name)) text++;
            if (!string.IsNullOrWhiteSpace(n.Fg) || !string.IsNullOrWhiteSpace(n.Bg) || n.Font != null) styled++;
        }

        sections.Add(new CheckupSection
        {
            Name = "文字", Tone = "green",
            Detectable = text, Writable = text,
            Note = "改文案、标题，存回 XAML",
        });
        sections.Add(new CheckupSection
        {
            Name = "颜色与字体", Tone = "green",
            Detectable = styled, Writable = styled,
            Note = "前景/背景/字号，存回 XAML",
        });
        sections.Add(new CheckupSection
        {
            Name = "带 x:Name 的控件", Tone = "green",
            Detectable = named, Writable = named,
            Note = "x:Name 是回写的定位依据，名字越全能改的越多",
        });
        sections.Add(new CheckupSection
        {
            Name = "运行时生成的控件", Tone = "yellow",
            Detectable = anon, Note = "没有 x:Name（代码动态创建或模板实例），改了本次生效但存不回",
        });
        sections.Add(new CheckupSection
        {
            Name = "不该修改：生成文件", Tone = "red",
            Note = "obj/ 与 *.g.cs 是编译自动生成的，改了下次编译就没了",
        });
        return sections;
    }

    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => new();

}
