// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace QScope.Host.Services;

/// <summary>某个 id 在布局文件里的一处定义。</summary>
public sealed class LayoutMatch
{
    public string File { get; init; } = "";
    public int Line { get; init; }
    public string Tag { get; init; } = "";
    public string ElementId { get; init; } = "";
    public string Display => $"{Path.GetFileName(File)}:{Line} · <{Tag}>";
}

/// <summary>
/// 布局索引：`res/layout*/*.xml` 里的 `android:id` → 文件 + 行号 + 标签名。
///
/// 为什么需要它：uiautomator 只给 `包名:id/btn_primary`，不告诉这个控件定义在哪。
/// 要"改属性 + 回写源码"，第一步就是把它映射回 XML。
///
/// 为什么建索引而不是每次扫：一个工程几十上百个 layout，每次选中都全读一遍
/// （几百 KB 到几 MB）会让选中变卡。index 只在打开工程/刷新时建一次。
///
/// 已知边界：同一 id 出现在多个布局（`layout` / `layout-land` / 不同屏幕）时全部列出，
/// 由用户选——猜错会改到另一个布局上，比让他多点一下更糟。
/// </summary>
public sealed class AndroidLayoutIndex
{
    private readonly Dictionary<string, List<LayoutMatch>> _byId = new(StringComparer.Ordinal);

    public string ProjectRoot { get; private init; } = "";
    public int FileCount { get; private set; }
    public int IdCount => _byId.Count;

    private static readonly Regex IdPattern = new(
        @"android:id\s*=\s*""@\+?id/(?<id>[A-Za-z_][A-Za-z0-9_]*)""", RegexOptions.Compiled);

    /// <summary>建索引。工程目录不合法时返回 null 并给出原因。</summary>
    public static AndroidLayoutIndex? Build(string? projectRoot, out string message)
    {
        message = "";
        if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
        {
            message = "工程目录不存在：" + (projectRoot ?? "（未设置）");
            return null;
        }

        var res = Path.Combine(projectRoot, "app", "src", "main", "res");
        if (!Directory.Exists(res))
        {
            // 有些工程是单模块但模块名不叫 app，退一步找任何一个 src/main/res
            res = FindResDir(projectRoot);
            if (res == null)
            {
                message = "没找到 res 目录（期望 app/src/main/res 或 */src/main/res）";
                return null;
            }
        }

        var index = new AndroidLayoutIndex { ProjectRoot = projectRoot };
        int files = 0;
        foreach (string dir in Directory.EnumerateDirectories(res, "layout*"))
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories))
            {
                files++;
                index.ScanFile(file);
            }
        }
        index.FileCount = files;
        message = files == 0 ? "res 下没有 layout 目录" : $"索引 {files} 个布局，{index.IdCount} 个 id";
        return index;
    }

    private static string? FindResDir(string root)
    {
        try
        {
            foreach (string candidate in Directory.EnumerateDirectories(root, "src", SearchOption.AllDirectories))
            {
                if (!candidate.Replace('\\', '/').EndsWith("/src", StringComparison.Ordinal)) continue;
                string res = Path.Combine(candidate, "main", "res");
                if (Directory.Exists(res)) return res;
            }
        }
        catch { /* 权限/符号链接问题，当作没找到 */ }
        return null;
    }

    private void ScanFile(string file)
    {
        string text;
        try { text = File.ReadAllText(file); }
        catch { return; }

        foreach (Match m in IdPattern.Matches(text))
        {
            string id = m.Groups["id"].Value;
            if (!_byId.TryGetValue(id, out var list))
            {
                list = new List<LayoutMatch>();
                _byId[id] = list;
            }
            // 同一文件里同一 id 只记第一处（重复定义本身就是错的）
            if (list.Any(x => x.File == file)) continue;

            list.Add(new LayoutMatch
            {
                File = file,
                Line = LineOf(text, m.Index),
                Tag = TagAt(text, m.Index),
                ElementId = id,
            });
        }
    }

    private static int LineOf(string text, int position)
    {
        int line = 1;
        for (int i = 0; i < position && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    /// <summary>从 id 位置往前找最近的 '<'，再读出标签名（跳过 '/' 与空白）。</summary>
    private static string TagAt(string text, int position)
    {
        int lt = position;
        while (lt >= 0 && text[lt] != '<') lt--;
        if (lt < 0) return "?";
        int i = lt + 1;
        while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '/')) i++;
        int start = i;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '.' || text[i] == '_')) i++;
        string tag = text[start..i];
        return tag.Length == 0 ? "?" : tag;
    }

    public IReadOnlyList<LayoutMatch> Find(string? elementId)
        => elementId != null && _byId.TryGetValue(elementId, out var list)
            ? list
            : Array.Empty<LayoutMatch>();
}

/// <summary>
/// 构建并安装：`gradlew assembleDebug` → 找 APK → `adb install -r`。
///
/// 这是"改完 XML 怎么让它生效"的唯一自动路径——我们没有应用内 agent，
/// 不能运行时改属性，所以只能 重新编译 + 重装。
/// 代价是十几秒到几十秒，但它是真的改到了源码，而不是只改了个影子。
/// </summary>
public static class AndroidBuild
{
    /// <summary>
    /// 找 JDK。gradlew 必须有 JAVA_HOME，但**用 Android Studio 的人通常没设这个环境变量**
    /// （Studio 自带 JBR，只在 IDE 内部用）。所以这里主动去找，而不是让用户去配环境变量。
    /// 顺序：已有的 JAVA_HOME → Android Studio 自带 JBR → 本机装的 JDK → PATH 里的 java。
    /// </summary>
    public static string? LocateJavaHome()
    {
        string? current = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (IsJdk(current)) return current;

        var candidates = new List<string?>
        {
            // Android Studio 自带运行时：装了 Studio 的人不用再单独装 JDK
            @"C:\Program Files\Android\Android Studio\jbr",
            @"C:\Program Files\Android\Android Studio1\jbr",
            @"C:\Program Files\Android\jbr",
            @"C:\Android\jdk-17.0.13+11",
        };

        // 从 PATH 里的 java.exe 反推：<jdk>\bin\java.exe → <jdk>
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = "java.exe",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (string raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    string exe = raw.Trim();
                    string? bin = Path.GetDirectoryName(exe);
                    string? home = bin == null ? null : Path.GetDirectoryName(bin);
                    if (home != null) candidates.Add(home);
                }
            }
        }
        catch { /* 没有 where.exe 就算了 */ }

        // 本机可能装了多个 JDK 版本，扫一遍目录
        try
        {
            foreach (string root in new[] { @"C:\Program Files\Java", @"C:\Program Files\Eclipse Adoptium",
                                            @"C:\Program Files\Microsoft", @"C:\Android" })
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root))
                    candidates.Add(dir);
            }
        }
        catch { /* 没权限就跳过 */ }

        return candidates.FirstOrDefault(IsJdk);
    }

    private static bool IsJdk(string? home)
    {
        if (string.IsNullOrWhiteSpace(home)) return false;
        try
        {
            // 要 javac 而不是只有 java：JRE 不能编译
            return File.Exists(Path.Combine(home, "bin", "javac.exe"))
                || File.Exists(Path.Combine(home, "bin", "javac"));
        }
        catch { return false; }
    }

    /// <summary>优先用工程自带的 gradlew（版本和其它人一致）；没有就报错而不是乱猜 Gradle 路径。</summary>
    public static string? LocateGradle(string projectRoot)
    {
        foreach (string name in new[] { "gradlew.bat", "gradlew" })
        {
            string path = Path.Combine(projectRoot, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>执行 assembleDebug，返回 (成功, 输出尾部)。</summary>
    public static (bool Ok, string Output) Build(string projectRoot, int timeoutMs = 600000)
    {
        string? gradle = LocateGradle(projectRoot);
        if (gradle == null)
            return (false, "工程里没有 gradlew（Gradle Wrapper）。用 Android Studio 打开一次工程即可生成，"
                         + "或手动执行 `gradle wrapper`。不猜全局 Gradle 路径是为了保证版本和工程一致。");

        string? javaHome = LocateJavaHome();
        if (javaHome == null)
            return (false, "没找到可用的 JDK（需要 javac）。装一个 JDK 17，或装 Android Studio（它自带 JBR）。");

        // gradlew 是 .bat，AndroidBridge.Run 内部会套命令行解释器执行；
        // JAVA_HOME 只注入子进程，不动当前进程
        const string args = "assembleDebug --console=plain";
        var env = new Dictionary<string, string> { ["JAVA_HOME"] = javaHome };
        var (code, output) = AndroidBridge.Run(gradle, args, timeoutMs, projectRoot, env);
        string tail = output.Length > 4000 ? output[^4000..] : output;
        return (code == 0 && output.Contains("BUILD SUCCESSFUL", StringComparison.OrdinalIgnoreCase),
                $"JAVA_HOME={javaHome}\nexit={code}\n{tail}");
    }

    /// <summary>在常见输出目录里找最近生成的 APK。</summary>
    public static string? FindApk(string projectRoot)
    {
        try
        {
            var candidates = Directory
                .EnumerateFiles(projectRoot, "*.apk", SearchOption.AllDirectories)
                .Where(p => p.Replace('\\', '/').Contains("/build/outputs/apk/", StringComparison.OrdinalIgnoreCase))
                .Where(p => !p.Replace('\\', '/').Contains("/androidTest/", StringComparison.OrdinalIgnoreCase))
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            return candidates.FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }
}
