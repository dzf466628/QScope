using System.Windows;

namespace WpfDemo;

public partial class MainWindow : Window
{
    public string BoundTitle => "绑定出来的文本";

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
    }
}
