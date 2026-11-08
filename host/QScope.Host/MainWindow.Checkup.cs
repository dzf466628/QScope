// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using QScope.Host.Services;
using QScope.Sdk;

namespace QScope.Host;

// MainWindow 的 partial 拆分：工程体检的编排。
//
// 编排只做三件事：找到当前框架的 ICheckupProvider、组装「等树」闭包、把指纹记进设置。
// 阶段推进与大项统计全在功能包和体检窗里——这里不放任何框架特定的规则。

public partial class MainWindow : Window
{
    /// <summary>第一次添加工程后自动体检（同一工程只自动弹一次）。</summary>
    private void MaybeAutoCheckup(string folder, string kind)
    {
        var fingerprint = kind + "|" + Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (_settings.CheckupDone.Contains(fingerprint)) return;
        _settings.CheckupDone.Add(fingerprint);
        _settings.Save();
        _ = ShowProjectCheckupAsync();
    }

    /// <summary>工具 → 工程体检…：随时手动重跑。</summary>
    private void MenuCheckup_Click(object sender, RoutedEventArgs e) => _ = ShowProjectCheckupAsync();

    /// <summary>
    /// 组装当前工程的体检参数并弹窗。
    ///
    /// 「自动启动程序」对**两个入口**都生效（用户口径）：PyQt/WPF 工程如果树还没到，
    /// 先自动走一遍启动注入，让被测程序跑起来——手动从工具菜单进和首次添加
    /// 走的是同一条路。树已经在了（会话在跑）就不重启，避免打断使用中的会话。
    /// </summary>
    private async Task ShowProjectCheckupAsync()
    {
        var rec = _current;
        if (rec == null || string.IsNullOrEmpty(rec.Path))
        {
            Views.ThemedDialog.Info(this, "QScope · 工程体检", "先打开一个工程再体检。");
            return;
        }

        // kind（"web"）与包 id 后缀（"html"）不同名，做一次映射
        var archSuffix = rec.Kind switch { "web" => "html", var k => k };
        var provider = ArchitectureRegistry.Descriptors
            .Where(d => d.Manifest.Id.EndsWith("." + archSuffix, StringComparison.OrdinalIgnoreCase))
            .OfType<ICheckupProvider>()
            .FirstOrDefault();
        if (provider == null)
        {
            Views.ThemedDialog.Info(this, "QScope · 工程体检",
                $"当前框架（{rec.Kind}）还不支持体检。");
            return;
        }

        if (rec.Kind is "pyqt" or "wpf" && _rootList.Count == 0)
        {
            try
            {
                await StartProbeCoreAsync();
                // 启动成功不等于树已到：WPF 首次要构建被测工程，可能远超体检的等待窗。
                // 关键状态落一份进 crash.log——「未能检测」再出现时有据可查。
                AppLog.Write("[checkup-probe] " +
                    $"自动启动完成：session={(_session == null ? "null" : "ok")}，树={_rootList.Count} 个根节点");
            }
            catch (Exception ex)
            {
                AppLog.Write("[checkup-probe] 自动启动被测程序失败：" + ex.Message);
                AppendLog("自动启动被测程序失败：" + ex.Message);
            }
        }

        Func<IReadOnlyList<UiNode>?> getTree = rec.Kind switch
        {
            "web" => () =>
            {
                var list = _web.RootList?.Cast<UiNode>().ToList();
                return list is { Count: > 0 } ? list : null;
            },
            "android" => () => _android.RootList.Count > 0 ? _android.RootList.ToList() : null,
            _ => () =>
            {
                try { _session?.SendCommand("TREE"); } catch { /* 会话没起就返回空，体检窗会降级 */ }
                return _rootList.Count > 0 ? _rootList.ToList() : null;
            },
        };

        Views.ProjectCheckupDialog.Show(this, rec.Kind, rec.Path, provider, getTree);
    }
}
