using System.Windows;

namespace WpfDemo;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var win = new MainWindow();
        MainWindow = win;
        win.Show();

        // 自动化用：设置 QSCOPE_FIXTURE_EXIT_MS 后到时自动退出，避免冒烟留下僵尸窗口
        if (int.TryParse(Environment.GetEnvironmentVariable("QSCOPE_FIXTURE_EXIT_MS"), out int ms) && ms > 0)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (_, _) => { timer.Stop(); Shutdown(); };
            timer.Start();
        }
    }
}
