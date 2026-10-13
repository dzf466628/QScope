using System.IO;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>
/// 轻量持久化：记住上次的工程目录 / Python / 窗口位置，下次启动自动还原。
/// 存于 %APPDATA%\QScope\settings.json；读写失败一律静默降级，不影响主流程。
/// </summary>
public class AppSettings
{
    public string? Workdir { get; set; }
    public string? PythonExe { get; set; }
    public string? WebWorkdir { get; set; }   // 网页模式上次打开的工程目录
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool ShowInternal { get; set; }

    private static string SettingsPath
    {
        get
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QScope");
            Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null) return s;
            }
        }
        catch { /* 损坏或无权限：用默认值 */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
            }));
        }
        catch { /* 写失败不影响使用 */ }
    }
}
