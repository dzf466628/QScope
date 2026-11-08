// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using QScope.Sdk;

namespace QScope.Arch.Android;

/// <summary>
/// Android 工程体检：Gradle 结构 + 布局映射（LayoutIndex）+ adb 可用性。
///
/// 与其他三包不同，这里的布局映射在 <see cref="AndroidWorkspace.LayoutIndex"/> 里
/// （构建过才有），所以体检实现挂在 Architecture 上，通过门面拿工作区状态。
/// </summary>
public sealed class AndroidCheckup : ICheckupProvider
{
    private readonly Func<AndroidWorkspaceFacade?> _facade;

    public AndroidCheckup(Func<AndroidWorkspaceFacade?> facade) => _facade = facade;

    public void ScanStatic(string projectRoot, CheckupIntro intro)
    {
        intro.TypeName = "Android 工程";
        intro.Title = new DirectoryInfo(projectRoot).Name;
        intro.Entry = "app/build.gradle";

        int files = 0, lines = 0, layouts = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in new[] { "*.java", "*.kt", "*.xml", "*.gradle", "*.kts" })
            foreach (var file in CheckupWalk.EnumerateSources(projectRoot, ext, "build", ".git", ".gradle", ".idea"))
            {
                if (!seen.Add(file)) continue;
                files++;
                try { lines += File.ReadLines(file).Count(); } catch { }
                if (ext == "*.xml" && (file.Contains($"{Path.DirectorySeparatorChar}layout{Path.DirectorySeparatorChar}")
                                      || file.Contains("/layout")))
                    layouts++;
            }

        intro.FileCount = files;
        intro.CodeLines = lines;
        intro.Summary = layouts > 0
            ? $"Android 应用（{layouts} 个布局文件）"
            : "Android 应用";
    }

    public List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot)
    {
        var sections = new List<CheckupSection>();
        var facade = _facade();

        // adb 可用性是安卓模式的第一道门槛，体检就把它暴露出来
        var adb = facade?.Adb ?? AndroidBridge.LocateAdb();
        if (adb == null)
        {
            sections.Add(new CheckupSection
            {
                Name = "adb 未找到", Tone = "red",
                Note = "装 Android Studio（自带 platform-tools），或把 adb 所在目录加进 PATH 后重新体检",
            });
            return sections;
        }

        sections.Add(new CheckupSection
        {
            Name = "adb 环境", Tone = "green",
            Note = "已定位：" + adb,
        });

        int mapped = facade?.FindLayout(null)?.Count ?? -1;
        if (tree == null || tree.Count == 0)
        {
            sections.Add(new CheckupSection
            {
                Name = "手机屏幕控件", Tone = "yellow",
                Note = mapped >= 0
                    ? $"布局索引已建好（{mapped} 个映射），连上设备抓一次屏幕就能点着改"
                    : "还没连接设备。工具 → 连接 Android 设备… 插上 USB 或扫码无线连接",
            });
            return sections;
        }

        int named = 0, total = 0;
        foreach (var n in CheckupWalk.Walk(tree))
        {
            total++;
            if (!string.IsNullOrWhiteSpace(n.ObjectName)) named++;
        }

        sections.Add(new CheckupSection
        {
            Name = "文字与控件", Tone = "green",
            Detectable = named, Writable = named,
            Note = "带 resource-id 的控件，改完存回 res/layout 的 XML",
        });
        sections.Add(new CheckupSection
        {
            Name = "系统生成的界面", Tone = "yellow",
            Detectable = Math.Max(0, total - named),
            Note = "输入法、系统弹窗这类没有 resource-id 的节点，不属于你的工程",
        });
        sections.Add(new CheckupSection
        {
            Name = "不该修改：生成文件", Tone = "red",
            Note = "build/ 与 R.java 是构建自动生成的，改了下次编译就没了",
        });
        return sections;
    }

    public List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => new();


}
