// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;

namespace QScope.Arch.Html;

/// <summary>
/// 浏览器进程故障的日志节流器（纯逻辑，无 WPF 依赖，可单测）。
///
/// 背景：WebView2 的 ProcessFailed 会把非致命故障（典型 UtilityProcessExited，
/// 即 GPU/渲染工具进程退出）也报上来。在弱 GPU、远程桌面、虚拟会话里这类事件
/// 一次会话可触发几十到几百次，逐条写日志会把日志区刷满、把真正有用的信息挤掉。
///
/// 策略：同类型故障在时间窗内只汇报首次，之后每 N 次汇报一次累计次数；
/// 致命故障（BrowserProcessExited）永远立即汇报，不受节流影响。
/// </summary>
public sealed class BrowserFailureThrottle
{
    private readonly TimeSpan _window;
    private readonly int _everyNth;
    private string _lastKind = "";
    private DateTime _lastAt = DateTime.MinValue;
    private int _repeat;

    public BrowserFailureThrottle(TimeSpan? window = null, int everyNth = 50)
    {
        _window = window ?? TimeSpan.FromSeconds(10);
        _everyNth = Math.Max(1, everyNth);
    }

    /// <summary>
    /// 登记一次故障。返回 (是否应写日志, 该类型当前累计次数)。
    /// nowUtc 由调用方传入，便于测试时间窗行为。
    /// </summary>
    public (bool report, int repeat) Register(string kind, bool fatal, DateTime nowUtc)
    {
        bool sameKind = kind == _lastKind && (nowUtc - _lastAt) < _window;
        _lastAt = nowUtc;
        _repeat = sameKind ? _repeat + 1 : 1;
        _lastKind = kind;

        bool report = !sameKind || fatal || _repeat % _everyNth == 0;
        return (report, _repeat);
    }

    /// <summary>按节流结果组装日志文案；调用方在 report 为 false 时无需调用。</summary>
    public static string Format(string kind, int repeat)
        => repeat > 1
            ? $"⚠ 内嵌浏览器进程异常（{kind}）· 该类型已累计 {repeat} 次"
            : $"⚠ 内嵌浏览器进程异常（{kind}）";
}
