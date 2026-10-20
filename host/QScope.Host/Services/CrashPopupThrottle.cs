// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;

namespace QScope.Host.Services;

/// <summary>
/// 崩溃弹窗限流：**同类提示不能在短时间内连环弹**。
///
/// 为什么需要：未处理异常常发生在渲染/定时器回调里 —— 弹窗本身又会触发一次布局与渲染，
/// 于是同一个异常被反复抛出、反复弹窗，用户面对的是一屏接一屏的对话框，
/// 连"复制日志路径"都做不到。这里把展示频率压到每 N 秒最多一次，
/// 其余次数只计数（供下一次弹窗合并说明"还有 N 次同类问题"）。
///
/// 为什么抽成独立类：这是纯时间逻辑，HostSmoke 可以直接喂时间戳验证，
/// 不需要真的制造崩溃（真制造崩溃的测试没法稳定跑，也没法断言）。
/// </summary>
public sealed class CrashPopupThrottle
{
    private readonly TimeSpan _minInterval;
    private DateTime? _lastShown;
    private int _suppressed;

    /// <param name="minInterval">两次弹窗的最小间隔；默认 30 秒。</param>
    public CrashPopupThrottle(TimeSpan? minInterval = null)
        => _minInterval = minInterval ?? TimeSpan.FromSeconds(30);

    /// <summary>本次崩溃该不该弹窗。false 表示已被限流（只累加计数）。</summary>
    public bool ShouldShow(DateTime now) => ShouldShow(now, out _);

    /// <param name="mergedCount">上次弹窗之后被压掉的次数，供这次弹窗合并说明。</param>
    public bool ShouldShow(DateTime now, out int mergedCount)
    {
        mergedCount = _suppressed;
        if (_lastShown is { } last && now - last < _minInterval)
        {
            _suppressed++;
            return false;
        }
        _lastShown = now;
        _suppressed = 0;
        return true;
    }

    /// <summary>上次弹窗之后被限流压掉的次数（供弹窗正文合并说明）。</summary>
    public int Suppressed => _suppressed;
}
