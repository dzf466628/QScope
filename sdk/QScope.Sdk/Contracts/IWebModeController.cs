// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections;

namespace QScope.Sdk;

/// <summary>
/// 网页节点在主壳侧的最小视图。
///
/// 主壳只读这几个字段（树标题、复制样式）；完整 DOM 模型仍留在 HTML 功能包里。
/// 这样主壳编译期不需要引用功能包，也不会把一整棵 DOM 类型搬进契约程序集。
/// </summary>
public interface IWebNode
{
    string Tag { get; }
    string IdAttr { get; }
    string Path { get; }
    string Text { get; }
    IWebNodeStyle Style { get; }
}

/// <summary>复制样式用到的外观字段（只读视图）。</summary>
public interface IWebNodeStyle
{
    string Color { get; }
    string Background { get; }
    double FontSize { get; }
    string FontFamily { get; }
    bool Bold { get; }
    bool Italic { get; }
    string TextAlign { get; }
    double BorderRadius { get; }
    double Opacity { get; }
    string ZIndex { get; }
    string Cursor { get; }
    double BorderWidth { get; }
    string BorderStyle { get; }
    string BorderColor { get; }
    string BackgroundImage { get; }
}

/// <summary>
/// 网页模式的会话引擎（主壳 → 浏览器控制器）。
///
/// 主壳只依赖这个接口：打开工程/网址、刷新、保存、过滤、拾取、撤销、缩略图与各种状态事件。
/// 实现（WebView2 生命周期、CDP、探测脚本注入、回写）全在 HTML 功能包里。
/// </summary>
public interface IWebModeController
{
    event Action<string>? Log;
    event Action<string>? StateText;
    event Action<bool>? StateOk;
    event Action<bool>? PickStateSync;
    event Action? ChangesChanged;
    event Action<string>? StatsText;
    event Action? SearchClearedByPick;
    event Action<string>? BrowserFatal;
    event Action? PageReady;
    event Action<byte[]?, string, bool>? ElementPreview;

    /// <summary>浏览器控件由功能包创建；宿主只负责把它挂进布局。</summary>
    System.Windows.FrameworkElement View { get; }
    /// <summary>浏览器内核是否已就绪（宿主用它决定能否缩放 / 判断残影是否需要清理）。</summary>
    bool IsBrowserReady { get; }
    /// <summary>按视口预设缩放整幅预览；未就绪时实现方自行忽略。</summary>
    void SetZoom(double zoom);
    /// <summary>下发 CDP 设备模拟（Emulation.setDeviceMetricsOverride 的参数 JSON）。</summary>
    Task ApplyDeviceMetricsAsync(string json);

    bool IsActive { get; }
    bool CanRecordSourceChanges { get; }
    int PendingChangeCount { get; }
    int ChangesCount { get; }
    int UndoCount { get; }
    IWebNode? SelectedNode { get; }
    IEnumerable RootList { get; }

    void Shutdown();
    bool ConfirmDetach();
    void Detach();
    void DiscardChanges();
    Task OpenProjectAsync(string folder, string? entryHint = null);
    Task<bool> OpenUrlAsync(string url, string? localDir = null);
    int CountNodes();
    bool TrySelect(object? item);
    Task<int> PasteStyleAsync(IReadOnlyList<KeyValuePair<string, string>> items);
    bool ReloadPage();
    void SetPick(bool on);
    void ClearSelection();
    void ApplyFilter(string keyword, bool showHidden = false, ElementCategory? category = null);
    Task<bool> UndoLastChangeAsync();
    void SaveAll();
    Task<bool> CaptureThumbnailAsync(string outPath);
}
