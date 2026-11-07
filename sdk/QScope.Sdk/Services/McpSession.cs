// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 宿主与 MCP 服务端共用的会话令牌（通过快照文件传递）。
///
/// 放在 SDK 而不是主壳或某个功能包：令牌必须全进程唯一，两份就会各自生成、
/// 互相拒绝。功能包（安卓快照）与主壳读到的是同一个静态字段。
/// </summary>
public static class McpSession
{
    public static readonly string Token = Guid.NewGuid().ToString("N")[..16];
}
