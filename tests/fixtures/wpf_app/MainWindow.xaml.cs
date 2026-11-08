using System.Windows;
using System.Windows.Controls;
using WpfApp.Views;

namespace WpfApp;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        DataTable.ItemsSource = new[]
        {
            new BuildRow("构建", "成功", "12s"),
            new BuildRow("单测", "成功", "38s"),
            new BuildRow("打包", "运行中", "—"),
            new BuildRow("上传", "等待", "—"),
        };

        StatusCount.Text = $"控件 {CountDescendants(this)}";
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow { Owner = this };
        dialog.ShowDialog();
        StatusMessage.Text = "设置已关闭";
    }

    private void OnAboutClick(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this, "复杂夹具 · 多窗口 / 资源字典 / 自定义控件", "关于",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static int CountDescendants(DependencyObject root)
    {
        int n = 0;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            n++;
            if (child is DependencyObject d) n += CountDescendants(d);
        }
        return n;
    }

    private sealed record BuildRow(string Task, string Status, string Duration);
}
