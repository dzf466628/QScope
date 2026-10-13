using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QScope.Host.Services;

/// <summary>每个工程自己的界面状态（跟着工程走，不再是全局一套）。</summary>
public sealed class ProjectUiState
{
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool ShowInternal { get; set; }
    public string? FilterKeyword { get; set; }
    /// <summary>展开的树节点 id（切换工程后恢复现场用）。</summary>
    public List<string>? TreeExpanded { get; set; }
    /// <summary>网页模式上次停留的页面文件名。</summary>
    public string? WebPage { get; set; }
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
    /// <summary>pyqt | web</summary>
    public string Kind { get; set; } = "pyqt";
    public string? Entry { get; set; }
    /// <summary>本工程自己的解释器（手动指定过也记在这里，换回来不会丢）。</summary>
    public string? PythonExe { get; set; }
    public DateTime LastOpened { get; set; }
    public int OpenCount { get; set; }
    public bool Pinned { get; set; }
    public ProjectUiState Ui { get; set; } = new();
    public ProjectStats Stats { get; set; } = new();

    /// <summary>首页卡片与标题栏显示的名字；没设过就用文件夹名。派生字段，不落盘。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name : System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));

    public bool SameAs(string other)
        => ProjectStore.Normalize(Path) == ProjectStore.Normalize(other);
}

/// <summary>
/// 工程库的持久化。
///
/// 目录布局：
///   %APPDATA%\QScope\projects\&lt;哈希&gt;.json   工程记录
///   %APPDATA%\QScope\projects\&lt;哈希&gt;.png    首页缩略图
///
/// 用「规范化路径的哈希」当文件名，而不是直接拿路径当文件名：避免非法字符、
/// 超长路径，也避免在文件名里泄露用户目录结构。原始路径存在记录里，可反查。
/// </summary>
public static class ProjectStore
{
    public static string RootDir
    {
        get
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QScope");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ProjectsDir
    {
        get
        {
            var dir = System.IO.Path.Combine(RootDir, "projects");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>规范化路径：全路径 + 去掉尾部分隔符 + 大小写归一，作为工程身份。</summary>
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

    public static string HashOf(string path)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(Normalize(path)));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static string RecordPath(string projectPath)
        => System.IO.Path.Combine(ProjectsDir, HashOf(projectPath) + ".json");

    public static string ThumbnailPath(string projectPath)
        => System.IO.Path.Combine(ProjectsDir, HashOf(projectPath) + ".png");

    public static ProjectRecord? Load(string projectPath)
    {
        try
        {
            var p = RecordPath(projectPath);
            if (!File.Exists(p)) return null;
            return JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(p));
        }
        catch { return null; }
    }

    /// <summary>列出全部工程记录：置顶的在前，其余按最后打开时间倒序。</summary>
    public static List<ProjectRecord> LoadAll()
    {
        var list = new List<ProjectRecord>();
        try
        {
            foreach (var f in Directory.GetFiles(ProjectsDir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(f));
                    if (r != null && !string.IsNullOrWhiteSpace(r.Path)) list.Add(r);
                }
                catch { /* 单条损坏不影响其它工程 */ }
            }
        }
        catch { /* 目录不可读：当作空库 */ }

        return list
            .OrderByDescending(r => r.Pinned)
            .ThenByDescending(r => r.LastOpened)
            .ToList();
    }

    /// <summary>写入记录（原子替换：先写临时文件再 Move，避免半截 JSON）。</summary>
    public static void Save(ProjectRecord record)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(record.Path)) return;
            var p = RecordPath(record.Path);
            var tmp = p + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, JsonOpts));
            File.Move(tmp, p, overwrite: true);
        }
        catch { /* 保存失败不影响本次使用 */ }
    }

    public static void Delete(string projectPath)
    {
        try
        {
            var p = RecordPath(projectPath);
            if (File.Exists(p)) File.Delete(p);
            var t = ThumbnailPath(projectPath);
            if (File.Exists(t)) File.Delete(t);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>把一批工程按最后打开时间倒序排列（首页用）。</summary>
    public static List<ProjectRecord> Sort(IEnumerable<ProjectRecord> src)
        => src.OrderByDescending(r => r.Pinned)
              .ThenByDescending(r => r.LastOpened)
              .ToList();

    /// <summary>
    /// 从旧的全局 settings.json 迁移：老版本只存了 Workdir / WebWorkdir 两个目录，
    /// 把它们变成工程库里的两条记录，老用户升级后不用重新添加一遍。
    /// 只在工程库为空时执行一次。
    /// </summary>
    public static void MigrateFrom(AppSettings settings)
    {
        try
        {
            if (Directory.GetFiles(ProjectsDir, "*.json").Length > 0) return;

            void Seed(string? dir, string kind)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                var entry = kind == "pyqt" ? "main.py" : Web.WebBridge.FindEntryName(dir);
                Save(new ProjectRecord
                {
                    Path = dir!,
                    Name = System.IO.Path.GetFileName(dir!.TrimEnd('\\', '/')),
                    Kind = kind,
                    Entry = entry,
                    PythonExe = kind == "pyqt" ? settings.PythonExe : null,
                    LastOpened = DateTime.Now,
                    OpenCount = 1,
                    Ui = new ProjectUiState
                    {
                        ShowInternal = settings.ShowInternal,
                        WindowLeft = settings.WindowLeft,
                        WindowTop = settings.WindowTop,
                        WindowWidth = settings.WindowWidth,
                        WindowHeight = settings.WindowHeight,
                    },
                });
            }

            Seed(settings.Workdir, "pyqt");
            Seed(settings.WebWorkdir, "web");
        }
        catch { /* 迁移失败就当作空库，用户手动添加即可 */ }
    }
}
