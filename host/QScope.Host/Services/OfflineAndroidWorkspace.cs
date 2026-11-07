// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.ObjectModel;
using System.Windows;
using QScope.Host.Views;
using QScope.Sdk;

namespace QScope.Host.Services;

/// <summary>
/// 安卓功能包缺失时的降级：主壳照常启动，安卓工程不可用。
/// 所有能力返回空/失败，不抛异常——打开工程前的提示由 MissingReason 负责。
/// </summary>
internal sealed class OfflineAndroidWorkspace : IAndroidWorkspace
{
    public string? Adb => null;
    public string? Serial => null;
    public bool IsConnected => false;

    public ObservableCollection<UiNode> RootList { get; } = new();
    public int NodeCount => 0;

    public bool HasLayoutIndex => false;
    public IReadOnlyList<AndroidLayoutMatch> FindLayout(string? elementId)
        => Array.Empty<AndroidLayoutMatch>();
    public string Describe(AndroidUiNode node) => "";

    public void SetProject(string? root) { }
    public void Detach() { }
    public bool BuildIndex(out string message)
    {
        message = "安卓功能包未加载";
        return false;
    }

    public (bool Ok, string Message) Load() => (false, "安卓功能包未加载");
    public byte[]? Screenshot() => null;
    public UiNode? Find(string? id) => null;
    public UiNode? HitTest(int x, int y) => null;
    public (bool Ok, string Message) Tap(UiNode node) => (false, "安卓功能包未加载");
    public (bool Ok, string Message) LongPress(UiNode node) => (false, "安卓功能包未加载");

    public string WriteMcpTree(string? serial, string? package, string token)
        => "执行失败：安卓功能包未加载。";

    public (bool Ok, string Message) StartTouchPick(int width, int height,
        Action<int, int> onTapped, Action<string> onStopped)
        => (false, "安卓功能包未加载");

    public void StopTouchPick() { }

    public void ShowConnectDialog(Window? owner)
        => ThemedDialog.Warn(owner, "QScope · 安卓",
            "安卓功能包未加载。\n\n" + ArchitectureRegistry.MissingReason("android"));

    public void ShowPropsDialog(Window? owner, string elementId)
        => ThemedDialog.Warn(owner, "QScope · 安卓", "安卓功能包未加载，无法改属性。");
}
