// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using QScope.Sdk;

namespace QScope.Arch.PyQt;

/// <summary>
/// PyQt 工程体检：静态扫描（py 文件/行数/Qt 绑定）+ 从探针树统计大项。
///
/// 可回写的唯一硬依据是节点的 SrcPath（探针回写靠 file:line 定位源码）——
/// 没有它的控件（动态创建、容器、窗口本身）只能运行时生效，标 yellow。
/// </summary>
public sealed class PyQtCheckup : ICheckupProvider
{
    private static readonly string[] SkipDirs = { "__pycache__", ".git", "venv", ".venv", "node_modules", "build", "dist" };

    /// <summary>体检扫到的 Qt 绑定（PyQt6 / PySide6 / PyQt5）。探针目前只支持 PyQt6。</summary>
    private string? _binding;

    public void ScanStatic(string projectRoot, CheckupIntro intro)
    {
        intro.TypeName = "PyQt 工程";
        intro.Title = new DirectoryInfo(projectRoot).Name;
        intro.Entry = EntryProbe.Detect(projectRoot, out var entry) == "pyqt" ? entry : "main.py";

        int files = 0, lines = 0;
        string? binding = null;
        foreach (var file in CheckupWalk.EnumerateSources(projectRoot, "*.py", "venv", ".venv", "__pycache__", "build", "dist"))
        {
            files++;
            try
            {
                foreach (string line in File.ReadLines(file))
                {
                    lines++;
                    if (binding == null)
                    {
                        if (line.Contains("PyQt6", StringComparison.Ordinal)) binding = "PyQt6";
                        else if (line.Contains("PySide6", StringComparison.Ordinal)) binding = "PySide6";
                        else if (line.Contains("PyQt5", StringComparison.Ordinal)) binding = "PyQt5";
                    }
                }
            }
            catch { /* 读不了的文件跳过，不因一个文件卡住体检 */ }
        }
        intro.FileCount = files;
        intro.CodeLines = lines;
        intro.FrameworkVersion = binding ?? "";
        _binding = binding;
        intro.Summary = binding == null
            ? "Python 桌面程序（没扫到 Qt 绑定的 import，可能是动态引入）"
            : $"Python + {binding} 桌面程序";
    }

    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        var sections = new List<CheckupSection>();
        if (tree == null || tree.Count == 0)
        {
            sections.Add(new CheckupSection
            {
                Name = "界面控件", Tone = "yellow",
                Note = "被测程序没能起来（缺 Python？点「重新检查」会自动再试一次）",
            });
            return sections;
        }

        int textOk = 0, textRo = 0, ctrlOk = 0, dynamic = 0, total = 0;
        foreach (var n in CheckupWalk.Walk(tree))
        {
            if (n.IsWindow) continue;
            total++;
            bool hasSrc = !string.IsNullOrWhiteSpace(n.SrcPath);
            if (!string.IsNullOrWhiteSpace(n.Name))
            {
                if (hasSrc) textOk++; else textRo++;
            }
            if (hasSrc) ctrlOk++; else dynamic++;
        }

        sections.Add(new CheckupSection
        {
            Name = "文字", Tone = "green",
            Detectable = textOk + textRo, Writable = textOk,
            Note = "改文案、按钮、标题；存回对应 .py 源码",
        });
        sections.Add(new CheckupSection
        {
            Name = "控件属性（显隐/可用）", Tone = "green",
            Detectable = total, Writable = total,
            Note = "显示隐藏、可用禁用即时生效",
        });
        sections.Add(new CheckupSection
        {
            Name = "动态创建的控件", Tone = "yellow",
            Detectable = dynamic, Note = "代码运行时生成的，改了本次生效但存不回源码",
        });
        sections.Add(new CheckupSection
        {
            Name = "不该修改：字节码与缓存", Tone = "red",
            Note = "__pycache__ / *.pyc 是 Python 自动生成的，改了会被覆盖",
        });
        return sections;
    }

    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        // 探针（agent/qscope_probe）只 import PyQt6。PySide6 / PyQt5 工程会被认领、
        // 能体检，但启动注入时探针会打印 "PyQt6 not available" 然后什么都不做。
        // 这条必须显式说出来，不能让用户以为是工程坏了。
        if (_binding is "PySide6" or "PyQt5")
            return new List<string>
            {
                $"这个工程用的是 {_binding}，QScope 探针目前只支持 PyQt6，启动注入不会生效。"
                + "可改用 PyQt6，或等后续版本支持。",
            };
        return new List<string>();
    }


}
