// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;

namespace QScope.Sdk;

/// <summary>某个 id 在布局文件里的一处定义（宿主属性面板只读展示"文件:行号"）。</summary>
public sealed record AndroidLayoutMatch
{
    public string File { get; init; } = "";
    public int Line { get; init; }
    public string Tag { get; init; } = "";
    public string ElementId { get; init; } = "";
    public string Display => $"{System.IO.Path.GetFileName(File)}:{Line} · <{Tag}>";
}

/// <summary>
/// 安卓工作区门面：主壳用它看连接状态、抓树、命中测试、点击、布局索引与两个对话框入口。
///
/// 呈现（树/属性/截图标注）仍留在主壳——安卓与 PyQt/网页共用同一套面板；
/// 这里只把"设备交互"这层隔开，让主壳编译期不引用安卓包。
/// </summary>
public interface IAndroidWorkspace
{
    string? Adb { get; }
    string? Serial { get; }
    bool IsConnected { get; }

    ObservableCollection<UiNode> RootList { get; }
    int NodeCount { get; }

    bool HasLayoutIndex { get; }
    IReadOnlyList<AndroidLayoutMatch> FindLayout(string? elementId);
    string Describe(AndroidUiNode node);

    void SetProject(string? root);
    void Detach();
    bool BuildIndex(out string message);

    (bool Ok, string Message) Load();
    byte[]? Screenshot();
    UiNode? Find(string? id);
    UiNode? HitTest(int x, int y);
    (bool Ok, string Message) Tap(UiNode node);
    (bool Ok, string Message) LongPress(UiNode node);

    /// <summary>MCP：抓一次树并写快照，返回可直接回给 AI 的文本结果。</summary>
    string WriteMcpTree(string? serial, string? package, string token);

    /// <summary>开始真机触摸监听（手机上点哪儿，树跳到哪个控件）。</summary>
    (bool Ok, string Message) StartTouchPick(int width, int height,
        Action<int, int> onTapped, Action<string> onStopped);

    void StopTouchPick();

    /// <summary>打开「连接 Android 设备」窗口（包内自带，主壳只传 owner）。</summary>
    void ShowConnectDialog(Window? owner);

    /// <summary>打开「改属性（写回布局 XML）」窗口。</summary>
    void ShowPropsDialog(Window? owner, string elementId);
}

/// <summary>提供安卓工作区引擎。安卓包实现它；包缺失时主壳降级为空实现。</summary>
public interface IAndroidEngineProvider
{
    IAndroidWorkspace CreateAndroidWorkspace(IHostServices host);
}
