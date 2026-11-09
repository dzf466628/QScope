// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.UI.Xaml;

namespace QScopeWinUiDemo;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // WinUI 3 的 Window.Title 不是依赖属性，不能在 XAML 里设，只能在代码里赋值
        Title = "QScope WinUI Demo";
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
        => StatusText.Text = $"已点击确定，名称={NameBox.Text}，音量={(int)VolumeSlider.Value}";

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        NameBox.Text = "初始文本";
        VolumeSlider.Value = 30;
        StatusText.Text = "已重置";
    }
}
