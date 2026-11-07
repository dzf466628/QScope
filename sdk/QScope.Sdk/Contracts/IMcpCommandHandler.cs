// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 功能包自带的 MCP 工具执行入口。
///
/// 分工：工具**声明**在包的 `mcp.json`（服务端合并进 tools/list），**执行**在这里。
/// 服务端把调用写成命令文件（与 set_property 同一条反向通道），主壳遇到未知工具名时
/// 交给实现了本接口的包——这样主壳不需要认识具体工具，新包也能扩 MCP 面。
///
/// 约束：Handle 必须同步返回可直接给 AI 的文本；抛异常会被主壳转成"执行失败：…"。
/// </summary>
public interface IMcpCommandHandler
{
    bool CanHandle(string tool);

    /// <param name="argsJson">MCP 工具参数原始 JSON（可能为空对象）。</param>
    string Handle(string argsJson);
}
