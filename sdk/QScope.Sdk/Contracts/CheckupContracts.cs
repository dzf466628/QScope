// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Generic;

namespace QScope.Sdk;

/// <summary>
/// 工程体检：第一次添加工程时的「开箱报告」。
///
/// 为什么做成可选接口（与 <see cref="IProbeEngineProvider"/> 同款「有就提供」模式）：
/// 体检的大项统计规则每个框架差别很大（Qt 看 srcPath、WPF 看 x:Name、Android 看
/// resource-id 映射），主壳不可能写一份通用规则。主壳只负责编排阶段与 UI，
/// 「怎么算可改/只读」全部下放给功能包。
///
/// 体检全程只读。禁区清单（不该修改的大项）**不持久化**——工程随时会改，
/// 每次体检现算，结果只活在本次会话内存里。
/// </summary>
public interface ICheckupProvider
{
    /// <summary>
    /// 阶段 1+2：静态信息。填 <paramref name="intro"/> 的类型/摘要/入口/文件数/行数。
    /// 必须能在没有任何探针的情况下完成（纯文件系统扫描）。
    /// </summary>
    void ScanStatic(string projectRoot, CheckupIntro intro);

    /// <summary>
    /// 阶段 4：从界面树统计大项。<paramref name="tree"/> 为 null 或空表示探针没起来，
    /// 实现应返回带「未能检测」提示的降级结果，而不是抛异常。
    /// 返回顺序即展示顺序；Tone 决定左边的色点（green 可回写 / yellow 只读 / red 不该修改）。
    /// </summary>
    List<CheckupSection> SectionsFromTree(IReadOnlyList<UiNode>? tree, string projectRoot);

    /// <summary>阶段 4 附带的警告（动态控件、缺 adb 之类）。可以返回空列表。</summary>
    List<string> Warnings(IReadOnlyList<UiNode>? tree, string projectRoot) => new();
}

/// <summary>体检报告顶部的项目简介（左栏内容）。</summary>
public sealed class CheckupIntro
{
    /// <summary>类型徽标文字，如 "PyQt 工程" / "WPF 工程"。</summary>
    public string TypeName { get; set; } = "";
    /// <summary>工程名（目录名或从入口推断）。</summary>
    public string Title { get; set; } = "";
    /// <summary>一句话概括（由功能包按框架特性生成）。</summary>
    public string Summary { get; set; } = "";
    /// <summary>入口文件（相对路径；网页工程可以是 index.html）。</summary>
    public string? Entry { get; set; }
    public int FileCount { get; set; }
    public int CodeLines { get; set; }
    /// <summary>界面控件数（探针树到了才有，否则 0）。</summary>
    public int ControlCount { get; set; }
    /// <summary>框架/绑定版本（如 "PyQt6.5" / ".NET 8"），拿不到留空。</summary>
    public string FrameworkVersion { get; set; } = "";
}

/// <summary>报告里的一个大项（一行）。</summary>
public sealed class CheckupSection
{
    public string Name { get; set; } = "";
    /// <summary>green=可回写 / yellow=只读（可检测但存不回）/ red=不该修改。</summary>
    public string Tone { get; set; } = "green";
    public int Detectable { get; set; }
    public int Writable { get; set; }
    /// <summary>行尾的一句话说明。</summary>
    public string Note { get; set; } = "";
}

/// <summary>主壳推给体检 UI 的一次更新（流式逐项显示）。</summary>
public sealed class CheckupUpdate
{
    /// <summary>stage=阶段行 / section=大项行 / intro=简介数据就绪 / warning=警告行 / progress=总进度变化</summary>
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>running / done / fail（stage 用）；section 走 Tone。</summary>
    public string Status { get; set; } = "";
    public string Detail { get; set; } = "";
    public int? Detectable { get; set; }
    public int? Writable { get; set; }
    public string Tone { get; set; } = "green";
    /// <summary>0~1 的真实进度（主壳按「已完成步骤 / 已知总步骤」计算，不是假的匀速动画）。</summary>
    public double Progress { get; set; }
}
