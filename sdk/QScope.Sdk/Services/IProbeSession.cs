// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 探针会话（主壳 → 被测进程的那条链路）。
///
/// 主壳只依赖这个接口：启动、发命令、收树/预览/日志事件、停止。
/// 具体实现（注入环境变量、长度帧协议、令牌校验、进程树清理）在功能包里，
/// 主壳编译期不再引用 PyQt 包的任何类型。
/// </summary>
public interface IProbeSession
{
    bool IsRunning { get; }

    /// <summary>本次会话 id（写在 stdout 令牌里，用于过滤迟到消息）。</summary>
    string Session { get; }

    /// <summary>本次启动的 PID 与启动时刻（供下次启动精确清理残留）。</summary>
    int? LaunchedPid { get; }
    DateTime? LaunchedStartTime { get; }

    event Action<string>? OnLog;
    event Action<TreeSnapshot>? OnTree;
    event Action<UiNode>? OnClick;
    event Action<SourcePatch>? OnPatch;
    event Action<bool>? OnStateChanged;
    event Action<string>? OnPreview;
    event Action<int>? OnChangedCount;
    event Action<string>? CommandSent;

    bool Start(string agentDir, string pythonExe, string workdir, string entry,
               string? dataDir = null, int? lastPid = null, DateTime? lastStartTime = null);

    void Stop();
    Task StopAsync();
    void SendCommand(string cmd);
    Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000);
    Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000);
}
