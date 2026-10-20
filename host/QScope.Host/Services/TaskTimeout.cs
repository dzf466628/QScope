// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Host.Services;

/// <summary>
/// 给「可能永远不返回的异步调用」加一个上限。
///
/// 为什么需要：第三方 API（WebView2 的截图、进程等待等）在异常状态下可能一直
/// 不返回。这些调用一旦被直接 await 在关键流程里（比如「回工程库」要先抓一张
/// 缩略图），就会把整个界面永久卡死 —— 窗口还在、点什么都没反应，
/// 比"慢"严重得多。
///
/// 注意：超时**不会取消**原任务（多数 API 也没给取消入口），它只是不再等它。
/// 调用方应当把超时当作"这一步没成功"，继续往下走。
/// </summary>
public static class TaskTimeout
{
    /// <summary>等待任务完成；超时返回 false。</summary>
    public static async Task<bool> WaitAsync(Task task, int timeoutMs)
        => await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(true) == task;

    /// <summary>等待任务并取结果；超时返回 false（结果用 default）。</summary>
    public static async Task<(bool done, T? result)> WaitAsync<T>(Task<T> task, int timeoutMs)
    {
        if (await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(true) != task)
            return (false, default);
        return (true, await task.ConfigureAwait(true));
    }
}
