// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Sdk;

namespace QScope.Host.Services;

/// <summary>
/// PyQt 功能包缺失时的降级实现：主壳照常启动，只是 PyQt 工程打不开。
///
/// 为什么需要：主壳已经不在编译期引用 PyQt 包，`plugins/qscope.arch.pyqt/` 被删掉
/// 或加载失败时，`ArchitectureRegistry.CreateProbeSession()` 返回 null。
/// 这里给一个"什么都不做"的实现，避免用户在启动阶段直接看到崩溃弹窗。
/// </summary>
internal sealed class OfflineProbeSession : IProbeSession
{
    public bool IsRunning => false;
    public string Session => "";
    public int? LaunchedPid => null;
    public DateTime? LaunchedStartTime => null;

#pragma warning disable CS0067 // 降级实现：事件由接口定义，这里永远不会触发
    public event Action<string>? OnLog;
    public event Action<TreeSnapshot>? OnTree;
    public event Action<UiNode>? OnClick;
    public event Action<SourcePatch>? OnPatch;
    public event Action<bool>? OnStateChanged;
    public event Action<string>? OnPreview;
    public event Action<int>? OnChangedCount;
    public event Action<string>? CommandSent;
#pragma warning restore CS0067

    public bool Start(string agentDir, string pythonExe, string workdir, string entry,
                      string? dataDir = null, int? lastPid = null, DateTime? lastStartTime = null)
        => false;

    public void Stop() { }

    public Task StopAsync() => Task.CompletedTask;

    public void SendCommand(string cmd) { }

    public Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000)
        => Task.FromResult(false);

    public Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000)
        => Task.FromResult<string?>(null);
}
