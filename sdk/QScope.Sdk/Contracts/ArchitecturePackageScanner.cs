// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Linq;

namespace QScope.Sdk;

/// <summary>磁盘上的一个功能包目录。<see cref="Error"/> 非空表示"存在但不能用"。</summary>
public sealed record ArchitecturePackage(string Directory, ArchitectureManifest? Manifest, string? Error)
{
    public bool Ok => Manifest != null && Error == null;

    /// <summary>目录名（没有清单时也能报出是哪个目录有问题）。</summary>
    public string FolderName => System.IO.Path.GetFileName(Directory.TrimEnd('\\', '/'));
}

/// <summary>
/// 扫描已安装的功能包目录（`&lt;pluginsRoot&gt;/&lt;id&gt;/arch.json`）。
///
/// 只做"发现 + 校验"，**不加载程序集**：
/// 列表/诊断不需要执行包里的代码；真正加载放到会话创建时，加载失败也只影响那一个包。
/// </summary>
public static class ArchitecturePackageScanner
{
    public const string ManifestFileName = "arch.json";

    /// <summary>
    /// 返回每个含 `arch.json` 的子目录。没有清单的目录直接跳过（可能是残留或用户放错）。
    /// 目录不存在时返回空列表，不抛异常——"没装包"是正常状态。
    /// </summary>
    /// <param name="shellVersion">主壳版本；给了才校验 minShellVersion。</param>
    public static IReadOnlyList<ArchitecturePackage> Scan(
        string pluginsRoot, int shellApiVersion, Version? shellVersion = null)
    {
        var list = new List<ArchitecturePackage>();
        if (string.IsNullOrWhiteSpace(pluginsRoot) || !Directory.Exists(pluginsRoot)) return list;

        string[] dirs;
        try { dirs = Directory.GetDirectories(pluginsRoot); }
        catch { return list; }

        foreach (var dir in dirs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            // 已卸载待清理的包：.trash-* 目录、或目录里有 .disabled 标记。
            // 程序集被当前进程加载时删不掉，只能先改名/标记，下次启动再清。
            string folder = Path.GetFileName(dir);
            if (folder.StartsWith(".", StringComparison.Ordinal)) continue;
            if (File.Exists(Path.Combine(dir, ".disabled"))) continue;
            // 卸载墓碑：即使构建把包重新拷回来，也保持已卸载状态
            if (File.Exists(Path.Combine(pluginsRoot, ".uninstalled-" + folder))) continue;
            if (!File.Exists(Path.Combine(dir, ManifestFileName))) continue;
            var (manifest, error) =
                ArchitectureManifestReader.ReadPackage(dir, shellApiVersion, shellVersion);
            list.Add(new ArchitecturePackage(dir, manifest, error));
        }
        return list;
    }

    /// <summary>主壳约定：功能包放在 exe 旁边的 `plugins\`。</summary>
    public static string DefaultPluginsRoot => Path.Combine(AppContext.BaseDirectory, "plugins");
}
