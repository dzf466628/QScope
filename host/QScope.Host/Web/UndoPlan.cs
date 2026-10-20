// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Host.Web;

/// <summary>
/// 撤销一条改动该怎么落地（纯逻辑，WebSmoke 直接链接测试）。
///
/// 难点不是"存旧值"，而是**旧值原本存在哪里**：
///
/// - 该属性原本就写在元素的内联 style 里 → 还原成那个原值（精确）。
/// - 原本没有内联该属性（值来自样式表或继承）→ **必须移除内联属性**，
///   而不是把当前 computed 值钉成内联。否则撤销会把"继承来的颜色"变成
///   "写死的颜色"，越撤越脏，而且源码回写会多出一堆本来不存在的声明。
/// - 本次会话已经改过一次 → 直接还原上一条改动记录的值（最准）。
/// - 文本被 MAX_TEXT 截断过 → 没有可靠的旧值，**放弃这条撤销**（宁可不撤，不能丢字）。
/// </summary>
internal static class UndoPlan
{
    public enum Action
    {
        /// <summary>把属性设回 <c>Value</c>。</summary>
        SetBack,
        /// <summary>移除内联属性，让它回到样式表/默认值。</summary>
        Unset,
        /// <summary>不可安全撤销（比如文本被截断），不记录也不执行。</summary>
        Skip,
    }

    public readonly record struct Decision(Action Action, string? Value);

    /// <param name="isText">这条改动是不是文本内容。</param>
    /// <param name="textTruncated">快照里的文本是否被截断过（仅 isText 时有意义）。</param>
    /// <param name="hadPrevChange">本次会话是否已改过同一元素同一属性（有上一条记录）。</param>
    /// <param name="prevValue">
    /// 旧值：hadPrevChange 时是上一条改动记录的值；文本改动时是快照里的原文本；
    /// 否则是元素内联里的原值（wasInline 为假时忽略）。
    /// </param>
    /// <param name="wasInline">该属性原本就写在元素内联 style 里吗（文本改动忽略此项）。</param>
    public static Decision Decide(bool isText, bool textTruncated,
        bool hadPrevChange, string? prevValue, bool wasInline)
    {
        // 文本：旧值只能是快照里那段文字；截断过就放弃（不能拿半截文本覆盖回去）
        if (isText)
            return !hadPrevChange && textTruncated
                ? new Decision(Action.Skip, null)
                : new Decision(Action.SetBack, prevValue);

        if (hadPrevChange || wasInline)
            return string.IsNullOrEmpty(prevValue)
                ? new Decision(Action.Skip, null)
                : new Decision(Action.SetBack, prevValue);

        // 原本没有内联该属性：移除内联，回到样式表/默认值
        return new Decision(Action.Unset, null);
    }
}
