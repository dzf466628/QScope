// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using Microsoft.Win32;

namespace QScope.Host;

// MainWindow 的 partial 拆分（OPT-044）：这里只剩「选解释器」的界面动作。
// 探测逻辑（venv / 注册表 / py 启动器 / PATH / PyQt6 自检）已随 P2 迁到
// QScope.Sdk.PythonLocator——纯逻辑，和窗口无关。
public partial class MainWindow : Window
{
    private void BtnPython_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 python.exe",
            Filter = "Python|python.exe|可执行文件|*.exe",
        };
        if (dlg.ShowDialog(this) == true)
        {
            _pythonExe = dlg.FileName;
            TxtPython.Text = _pythonExe;
        }
    }
}
