// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 一次探针启动的完整参数。不同架构的运行时不同（PyQt 要 python.exe，WPF 直接跑 exe），
/// 主壳只填字段，怎么用由包决定；不再把 Python 概念写进启动签名。
/// </summary>
public sealed record ProbeLaunchContext
{
    public string WorkDir { get; init; } = "";
    /// <summary>入口（PyQt: main.py；WPF: 可执行文件或工程文件）。</summary>
    public string Entry { get; init; } = "";
    /// <summary>包内 agent 资源目录（协议脚本/启动钩子）；可为空。</summary>
    public string? AgentDir { get; init; }
    /// <summary>外部运行时路径（PyQt: python.exe）；进程内探针为空。</summary>
    public string? RuntimePath { get; init; }
    public string? DataDir { get; init; }
    public int? LastPid { get; init; }
    public DateTime? LastStartTime { get; init; }
}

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

    /// <summary>
    /// 新启动入口：主壳统一用这个；旧实现不覆盖也能工作（默认转调旧签名）。
    /// </summary>
    bool Start(ProbeLaunchContext context)
        => Start(context.AgentDir ?? "", context.RuntimePath ?? "", context.WorkDir, context.Entry,
                context.DataDir, context.LastPid, context.LastStartTime);

    void Stop();
    Task StopAsync();
    void SendCommand(string cmd);
    Task<bool> CaptureThumbnailAsync(string outPath, int timeoutMs = 8000);
    Task<string?> WaitForLogAsync(string prefix, int timeoutMs = 5000);
}
