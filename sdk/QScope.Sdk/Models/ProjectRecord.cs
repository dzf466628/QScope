// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Sdk;

/// <summary>
/// 每个工程自己的界面状态（跟着工程走，不再是全局一套）。
///
/// 放在 SDK 而不是宿主：功能包打开工程时也要读它（窗口布局、过滤词、展开现场），
/// 但读写由宿主负责——插件只拿这份数据，不落盘。
/// </summary>
public sealed class ProjectUiState
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool ShowInternal { get; set; }
    /// <summary>「显示隐藏元素」开关。与 ShowInternal 对称：网页模式有大量
    /// display:none / 0×0 的 Modal/Overlay，默认收起；这个偏好同样按工程记忆，
    /// 否则切工程会互相干扰（以前只有 ShowInternal 记忆，隐藏开关是全局串味的）。</summary>
    public bool ShowHidden { get; set; }
    public string? FilterKeyword { get; set; }
    /// <summary>展开的树节点 id（切换工程后恢复现场用）。</summary>
    public List<string>? TreeExpanded { get; set; }
    /// <summary>
    /// 展开节点的**稳定身份**（objectName + 类名 + 父链）。
    /// 控件重建后 id 会变，只靠 TreeExpanded 里的 id 恢复不了现场 ——
    /// 这也是"展开一下子又关上"的另一半原因。
    /// </summary>
    public List<string>? TreeExpandedKeys { get; set; }
}

/// <summary>上次收树的规模，首页卡片上显示，用户一眼看出这工程多大。</summary>
public sealed class ProjectStats
{
    public int Windows { get; set; }
    public int Widgets { get; set; }
    /// <summary>网页工程用：DOM 节点数。</summary>
    public int Nodes { get; set; }
}

/// <summary>
/// 一条工程记录。工程 = 一个已存在的文件夹，QScope 只记住它，不创建也不改动它。
/// 全部字段都写在 %APPDATA%\QScope\projects\&lt;路径哈希&gt;.json，不写进用户工程。
/// </summary>
public sealed class ProjectRecord
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>pyqt | web | android（android 没有入口文件，Entry 为空）</summary>
    public string Kind { get; set; } = "pyqt";
    public string? Entry { get; set; }
    /// <summary>本工程自己的解释器（手动指定过也记在这里，换回来不会丢）。</summary>
    public string? PythonExe { get; set; }
    public DateTime LastOpened { get; set; }
    public int OpenCount { get; set; }
    public bool Pinned { get; set; }
    public ProjectUiState Ui { get; set; } = new();
    public ProjectStats Stats { get; set; } = new();

    /// <summary>
    /// 上次启动的探针进程 PID 与启动时刻：下次启动时用它精确清理"没退干净的残留"
    /// （按命令行匹配会在路径大小写不一致、或目标进程权限更高读不到命令行时漏掉）。
    /// 正常退出/离开工程时会清空，避免长期留着一个可能被系统复用的 PID。
    /// </summary>
    public int? LastProbePid { get; set; }
    public DateTime? LastProbeStart { get; set; }

    /// <summary>首页卡片与标题栏显示的名字；没设过就用文件夹名。派生字段，不落盘。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name : System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));

    public bool SameAs(string other)
        => ProjectPath.Normalize(Path) == ProjectPath.Normalize(other);
}

/// <summary>
/// 工程路径归一化（比较"是不是同一个工程"用）。
///
/// 放在 SDK：ProjectRecord 与宿主都要用；MSBuild 的路径大小写在 Windows 上不敏感，
/// 但工程记录里存的大小写未必和启动时一致，必须统一再比。
/// </summary>
public static class ProjectPath
{
    public static string Normalize(string path)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            return full.TrimEnd('\\', '/').ToLowerInvariant();
        }
        catch
        {
            return (path ?? "").TrimEnd('\\', '/').ToLowerInvariant();
        }
    }
}
