// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Host.Models;

namespace QScope.Host.Services;

/// <summary>
/// 把 PyQt 节点翻译成 <see cref="NodeFacts"/>（纯逻辑，HostSmoke 直接链接测试）。
///
/// 与网页侧的 <c>WebNodeFacts</c> 对称：分类逻辑的输入单独一层，
/// 改探针字段时这里会同步报错，不会静默地让分类退化。
/// </summary>
public static class UiNodeFacts
{
    public static NodeFacts Of(UiNode n)
    {
        string role = n.Role ?? "";
        bool isTopLevel = n.IsWindow || role is "Window" or "Dialog" or "Menu";
        // 文字内容：控件自带文本，或富文本（含片段）
        bool hasText = !string.IsNullOrEmpty(n.Name) || n.RichText != null
            || n.RichSegments is { Count: > 0 };
        // 值/状态：勾选、数值、进度这类可写"值"的控件
        bool hasValue = n.Checked.HasValue || n.Value.HasValue
            || role is "SpinBox" or "ComboBox" or "Slider" or "Progress" or "ScrollBar";
        return new NodeFacts(
            IsWeb: false,
            Tag: n.Cls ?? "",
            InputType: null,
            Role: role,
            HasImage: n.HasPixmap || n.HasIcon,
            HasText: hasText,
            HasValue: hasValue,
            IsTopLevel: isTopLevel,
            InLayout: n.InLayout,
            ChildCount: n.ChildCount);
    }
}
