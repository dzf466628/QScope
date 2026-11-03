// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;

namespace QScope.Host;

// MainWindow 的 partial 拆分：Android 设备接入。
//
// 为什么单独一个文件：Android 模式还在接入期，先把"连接设备"这块独立出来，
// 不往 4000 行的主文件里再塞。等树/属性/回写都接上了再考虑合并。
public partial class MainWindow : Window
{
    /// <summary>工具 → 连接 Android 设备…：打开连接窗口（自动发现 + 手动配对）。</summary>
    private void MenuAndroidConnect_Click(object sender, RoutedEventArgs e)
    {
        // 从菜单进来也要把工作区传进去：安卓模式下重连设备时，
        // 连上之后要能接着抓树，底部的连接状态也得跟着变。
        Views.AndroidConnectDialog.Show(this, _android);
        if (_mode == "android") UpdateAndroidState();
        if (_mode == "android" && _android.IsConnected && _rootList.Count == 0)
            ReloadAndroidTree(null);
    }
}
