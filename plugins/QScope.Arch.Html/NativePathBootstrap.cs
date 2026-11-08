// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace QScope.Arch.Html;

/// <summary>
/// 把本包自带的 native 依赖目录加进 PATH。
///
/// 背景（2026-11-08 实测）：WebView2 的**托管** dll 随功能包走，主壳用
/// `Assembly.LoadFrom` 加载本包时能顺带解析到它们；但它的 **native** 依赖
/// `WebView2Loader.dll` 位于 `runtimes/win-x64/native/`，而 .NET 的 native 探测
/// 只认「应用基目录 → PATH → 系统目录」，**不认 runtimes/ 这种布局**。
///
/// 后果：按 `start.bat publish` 做一次干净发布，dist 根目录不会有 loader，
/// 网页模式一创建 WebView2 环境就 `DllNotFoundException`。
/// 1.3.12 的包之所以没问题，是因为 dist 是增量覆盖——根目录里躺着 09-21 发布时的
/// 残留 loader，属于运气而不是设计。
///
/// 由 <see cref="WebBridge"/> 的静态构造调用：那一定发生在 `CoreWebView2Environment.CreateAsync`
/// 之前（包内只有 WebBridge 会碰 WebView2）。这里刻意不用 `[ModuleInitializer]`——
/// 库里的模块初始化器会触发 CA2255，而项目的基线是 0 警告。
/// </summary>
internal static class NativePathBootstrap
{
    private static bool _done;

    internal static void Ensure()
    {
        if (_done) return;
        _done = true;
        try
        {
            string rid = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64",
            };

            // 包目录（本程序集所在目录）是主路径；AppContext.BaseDirectory 兜底，
            // 覆盖「包被复制到主壳目录旁」的绿色部署。
            foreach (string? root in new[]
                     {
                         Path.GetDirectoryName(typeof(NativePathBootstrap).Assembly.Location),
                         AppContext.BaseDirectory,
                     })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                string native = Path.Combine(root, "runtimes", rid, "native");
                if (!File.Exists(Path.Combine(native, "WebView2Loader.dll"))) continue;

                string? path = Environment.GetEnvironmentVariable("PATH") ?? "";
                if (path.Contains(native, StringComparison.OrdinalIgnoreCase)) continue;
                Environment.SetEnvironmentVariable("PATH", native + ";" + path);
            }
        }
        catch
        {
            // 路径拼不出来就让默认探测继续：这里失败不该影响包加载，
            // 真正的错误会在创建 WebView2 环境时以 DllNotFoundException 暴露。
        }
    }
}
