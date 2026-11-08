// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>
/// 全局设置：窗口尺寸、上次打开的工程等**不属于单个工程**的东西。
/// 每个工程自己的状态（解释器、布局、展开节点）在 ProjectStore 里单独存。
/// 存于 %APPDATA%\QScope\settings.json；读写失败一律静默降级，不影响主流程。
/// </summary>
public class AppSettings
{
    // ---- 旧字段：v1.0.0 及以前是全局单份，现已迁移进工程库（保留仅为兼容读取）----
    public string? Workdir { get; set; }
    public string? PythonExe { get; set; }
    public string? WebWorkdir { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool ShowInternal { get; set; }

    // ---- 全局状态 ----
    /// <summary>上次打开的工程绝对路径：仅用于首页高亮"上次用的那个"，不再用于自动进入。</summary>
    public string? LastProject { get; set; }

    /// <summary>启动后自动检查更新（3 秒延迟）。默认开：更新是静默检查，发现新版才弹窗。</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>
    /// 「支持的框架」欢迎窗不再弹出。
    ///
    /// 为什么单独一个开关而不是复用 AutoCheckUpdates：用户可能想关掉欢迎窗，
    /// 但仍希望自动检查更新；两者绑在一起会让「不想看欢迎页」变成「也不再提醒有新版本」。
    /// </summary>
    public bool FrameworkWelcomeDismissed { get; set; }

    /// <summary>
    /// 已做过开箱体检的工程（kind|路径 指纹）。同一工程只自动弹一次体检——
    /// 不存体检结果本身：工程随时会改，禁区清单每次现算。
    /// </summary>
    public List<string> CheckupDone { get; set; } = new();
    /// <summary>首页（工程库）自己的窗口尺寸，与各工程的布局分开记。</summary>
    public double? HomeLeft { get; set; }
    public double? HomeTop { get; set; }
    public double? HomeWidth { get; set; }
    public double? HomeHeight { get; set; }

    /// <summary>
    /// 网页模式下内嵌浏览器占（浏览器 + 属性面板）宽度的比例。
    /// 用比例而不是固定像素：固定 560px 在宽窗口下浏览器显得很小、
    /// 在窄窗口下又挤掉属性面板，用户看到的"比例不对"就是这个。
    /// </summary>
    public double? BrowserColRatio { get; set; }

    // ---- MCP 接入（服务端尚未实现，先把开关与状态存进来，接上后无需再动 UI） ----
    public bool McpEnabled { get; set; }

    // ---- git 集成（保存回写成功后自动提交；傻瓜机制：检测不到就完全不启用） ----
    /// <summary>
    /// 默认**关闭**。自动提交会往用户的版本历史里写 commit，属于"用户没要求就别做"的动作：
    /// 早先默认开启又没有开关，等于替所有人决定。现在由「工具 → 保存后自动提交到 git」
    /// 显式打开，选择结果就存在这里。
    /// </summary>
    public bool GitAutoCommit { get; set; }
    /// <summary>留空 = 用 PATH 里的 git；指定时可填 git.exe 完整路径。</summary>
    public string? GitExe { get; set; }

    // ---- Android 模式 ----
    /// <summary>
    /// 上次选的 Android 工程根目录。回写源码要它，而它藏在几层目录里，
    /// 每次重新选一遍很烦——所以记住。目录后来被删了就当作没设（回填时校验存在性）。
    /// </summary>
    public string? AndroidProject { get; set; }

    /// <summary>上次无线连接的 IP（不含端口）：重连时预填，端口每次都会变所以不存。</summary>
    public string? AndroidLastHost { get; set; }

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

    /// <summary>
    /// 保存设置，返回是否真的落盘。
    ///
    /// 失败不能让主流程崩（设置是附加能力），但也**不能一声不响**：
    /// 用户改了开关、下次启动又变回去，是最难自查的那类问题。
    /// 内部记一次 WarnOnce，调用方若是用户动作（点开关），应把 false 也说给用户听。
    /// </summary>
    public bool Save()
    {
        try
        {
            var path = SettingsPath;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
            }));
            // 同一目录内替换，进程中断时旧 settings.json 仍完整可读。
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.WarnOnce("settings-save", "设置没写进磁盘（本次改动重启后会丢）：" + ex.Message);
            return false;
        }
    }
}
