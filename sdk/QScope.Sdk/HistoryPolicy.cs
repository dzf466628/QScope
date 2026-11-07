// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 改动历史保留条数（同时决定备份最多留多少份）。
///
/// 放在 SDK 是因为它有三个使用者：宿主 ChangeHistory、网页功能包的写回、以及
/// 探针 runtime.py（通过 `QSCOPE_HISTORY_KEEP` 环境变量传入）。三方不一致会出现
/// 「历史里还有条目、备份已经被清」这种无法回退的状态。
/// </summary>
public static class HistoryPolicy
{
    public const int Keep = 50;
}
