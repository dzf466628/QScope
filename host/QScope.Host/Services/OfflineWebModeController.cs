// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections;
using QScope.Sdk;

namespace QScope.Host.Services;

/// <summary>
/// HTML 功能包缺失时的降级实现：主壳照常启动，网页工程打不开。
///
/// 主壳已不在编译期引用 HTML 包；`plugins/qscope.arch.html/` 被删掉或加载失败时，
/// `ArchitectureRegistry.CreateWebController()` 返回 null，这里保证右侧面板与菜单不会空引用。
/// </summary>
internal sealed class OfflineWebModeController : IWebModeController
{
#pragma warning disable CS0067 // 降级实现：事件由接口定义，这里永远不会触发
    public event Action<string>? Log;
    public event Action<string>? StateText;
    public event Action<bool>? StateOk;
    public event Action<bool>? PickStateSync;
    public event Action? ChangesChanged;
    public event Action<string>? StatsText;
    public event Action? SearchClearedByPick;
    public event Action<string>? BrowserFatal;
    public event Action? PageReady;
    public event Action<byte[]?, string, bool>? ElementPreview;
#pragma warning restore CS0067

    public bool IsActive => false;

    /// <summary>降级占位：HTML 包不在时，右侧列显示这句提示而不是空白。</summary>
    public System.Windows.FrameworkElement View { get; } = new System.Windows.Controls.TextBlock
    {
        Text = "HTML 功能包未安装，网页预览不可用。",
        Foreground = System.Windows.Media.Brushes.Gray,
        Margin = new System.Windows.Thickness(16),
        TextWrapping = System.Windows.TextWrapping.Wrap,
    };

    public bool IsBrowserReady => false;

    public void SetZoom(double zoom) { }

    public System.Threading.Tasks.Task ApplyDeviceMetricsAsync(string json)
        => System.Threading.Tasks.Task.CompletedTask;

    public bool CanRecordSourceChanges => false;
    public int PendingChangeCount => 0;
    public int ChangesCount => 0;
    public int UndoCount => 0;
    public IWebNode? SelectedNode => null;
    public IEnumerable RootList => Array.Empty<IWebNode>();

    public void Shutdown() { }
    public bool ConfirmDetach() => true;
    public void Detach() { }
    public void DiscardChanges() { }
    public Task OpenProjectAsync(string folder, string? entryHint = null) => Task.CompletedTask;
    public Task<bool> OpenUrlAsync(string url, string? localDir = null) => Task.FromResult(false);
    public int CountNodes() => 0;
    public bool TrySelect(object? item) => false;
    public Task<int> PasteStyleAsync(IReadOnlyList<KeyValuePair<string, string>> items) => Task.FromResult(0);
    public bool ReloadPage() => false;
    public void SetPick(bool on) { }
    public void ClearSelection() { }
    public void ApplyFilter(string keyword, bool showHidden = false, ElementCategory? category = null) { }
    public Task<bool> UndoLastChangeAsync() => Task.FromResult(false);
    public void SaveAll() { }
    public Task<bool> CaptureThumbnailAsync(string outPath) => Task.FromResult(false);
}
