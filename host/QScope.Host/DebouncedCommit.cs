// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace QScope.Host;

/// <summary>
/// 属性面板编辑器的「停顿即提交」绑定：300ms 防抖 + 回车立即提交 + 失焦兜底。
///
/// 这个绑定曾以四份拷贝散落在网页文本/数值与 PyQt 属性/片段编辑器里，
/// **四份全都漏订 Timer.Tick** —— 定时器到点没人听，「输入停顿即实时生效」
/// 整段是死代码，用户输入后什么都不会发生，只能按回车。收到这里并加测试钉住。
///
/// 返回值是「先停表再提交」的刷新动作，调用方挂到 TextBox.Tag 和
/// _propertyCommitters，供面板重建前强制提交用。
/// </summary>
internal static class DebouncedCommit
{
    /// <param name="tb">目标输入框。</param>
    /// <param name="shouldArm">
    /// 本次文本变化是否值得排定提交（如数值编辑器的半成品 "1." 返回 false）。
    /// 面板重建过程中的 TextChanged 由调用方用 _rendering 标志挡掉。
    /// </param>
    /// <param name="commit">提交动作（调用方负责判空/比对原值）。</param>
    /// <returns>先停表再提交的刷新动作（挂 Tag 供面板重建前 Flush）。</returns>
    public static Action Bind(TextBox tb, Func<bool> shouldArm, Action commit)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        // 关键：Tick 订阅。漏了它上面全部白搭（历史上正是漏了它）。
        timer.Tick += (_, _) => { timer.Stop(); commit(); };

        tb.TextChanged += (_, _) =>
        {
            if (shouldArm())
            {
                timer.Stop();
                timer.Start();
            }
            else
            {
                // 半成品输入不排定；同时撤掉待执行的提交，避免把 "1." 之类的
                // 中间态提交上去（回车/失焦仍会在 Commit 里校验并还原）
                timer.Stop();
            }
        };
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { timer.Stop(); commit(); e.Handled = true; }
        };
        tb.LostFocus += (_, _) => { timer.Stop(); commit(); };
        // 面板重建会销毁编辑器：停掉旧定时器，别让已卸载的输入框补刀
        tb.Unloaded += (_, _) => timer.Stop();

        return () => { timer.Stop(); commit(); };
    }
}
