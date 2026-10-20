// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using QScope.Host.Services;
using System.Text.Json.Serialization;

namespace QScope.Host.Web;

/// <summary>
/// 把网页节点翻译成 <see cref="NodeFacts"/>（纯逻辑，WebSmoke 直接链接测试）。
///
/// 单独抽出来是因为"从真实节点取哪些信号"是最容易和分类逻辑对不上的地方：
/// 两边各自维护一张表，改探针字段时这里会同步报错。
/// </summary>
public static class WebNodeFacts
{
    public static NodeFacts Of(WebNode n)
    {
        string tag = (n.Tag ?? "").ToUpperInvariant();
        bool isRoot = tag is "HTML" or "BODY";
        // 有文字内容：直接文本非空（富文本子节点不在此列，标签自带的文本才算）
        bool hasText = !string.IsNullOrWhiteSpace(n.Text);
        return new NodeFacts(
            IsWeb: true,
            Tag: tag,
            InputType: n.InputType,
            HasImage: false,     // 网页的图片由标签本身表达（IMG/SVG/VIDEO…），见 Dominant()
            HasText: hasText,
            HasValue: false,     // 网页没有"值/状态"类可写属性，占位保持语义完整
            IsTopLevel: isRoot,
            InLayout: false,     // 网页没有布局管理器托管几何的概念
            ChildCount: n.Kids?.Count ?? 0);
    }
}
