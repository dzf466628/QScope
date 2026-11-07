// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.IO.Compression;
using QScope.Sdk;

namespace QScope.Host.Services;

/// <summary>安装 / 卸载结果（Message 直接给用户看）。</summary>
public sealed record InstallResult(bool Ok, string Message, string? Id = null);

/// <summary>
/// 功能包安装器：把 `qscope.arch.*.zip` 解到 `plugins/&lt;id&gt;/`，或反方向删掉。
///
/// 安全边界（这几条是硬要求，不是"顺手加的"）：
///   · 解压前逐条检查路径，拒绝绝对路径与 `..`（zip slip）；
///   · 先解到临时目录并走一遍清单校验，通过后才替换目标目录；
///   · 替换失败要回滚，不能把已装的包弄丢；
///   · 卸载只允许删 `plugins/` 下、且目录里带 `arch.json` 的包。
/// </summary>
public static class ArchitectureInstaller
{
    /// <summary>安装 zip。pluginsRoot 与 shell 版本显式传入，便于测试不碰真实目录。</summary>
    public static InstallResult Install(
        string zipPath, string pluginsRoot, int shellApiVersion, Version shellVersion)
    {
        if (!File.Exists(zipPath)) return new(false, "找不到安装包：" + zipPath);

        string stage = Path.Combine(pluginsRoot, ".staging-" + Guid.NewGuid().ToString("N")[..8]);
        string? backup = null;
        string? target = null;
        try
        {
            Directory.CreateDirectory(stage);
            using var zip = ZipFile.OpenRead(zipPath);

            var manifestEntry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/') == "arch.json");
            if (manifestEntry == null)
                return new(false, "安装包里没有 arch.json（要求放在 zip 根目录）");

            string json;
            using (var reader = new StreamReader(manifestEntry.Open()))
                json = reader.ReadToEnd();

            var (peek, parseError) = ArchitectureManifestReader.Parse(json);
            if (peek == null) return new(false, parseError ?? "清单解析失败");

            // 解压：逐条校验路径，拒绝 ../ 与绝对路径
            foreach (var entry in zip.Entries)
            {
                string rel = entry.FullName.Replace('\\', '/');
                if (rel.EndsWith("/") || rel.Length == 0) continue;
                if (rel.StartsWith("/") || rel.Contains(".."))
                    return new(false, "安装包含非法路径：" + rel);

                string dest = Path.GetFullPath(Path.Combine(stage, rel));
                if (!dest.StartsWith(Path.GetFullPath(stage) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    return new(false, "安装包含非法路径：" + rel);

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }

            // 完整校验：id / 名称 / 版本 / apiVersion / minShellVersion / 入口程序集存在
            var (manifest, error) = ArchitectureManifestReader.ReadPackage(
                stage, shellApiVersion, shellVersion);
            if (manifest == null) return new(false, error ?? "功能包校验失败");

            target = Path.Combine(pluginsRoot, manifest.Id);
            if (Directory.Exists(target) && File.Exists(Path.Combine(target, DisabledMarker)))
                return new(false, "该包已卸载但文件仍被占用，请重启 QScope 后再安装 / 更新。");

            if (Directory.Exists(target))
            {
                backup = target + ".old-" + Guid.NewGuid().ToString("N")[..6];
                Directory.Move(target, backup);
            }

            Directory.Move(stage, target);
            if (backup != null) SafeDelete(backup);
            try { File.Delete(TombstonePath(pluginsRoot, manifest.Id)); } catch { }
            return new(true, $"已安装 {manifest.Name} {manifest.Version}", manifest.Id);
        }
        catch (Exception ex)
        {
            // 回滚：目标没搬成功就把旧目录放回去
            if (target != null && !Directory.Exists(target) && backup != null && Directory.Exists(backup))
            {
                try { Directory.Move(backup, target); } catch { /* 回滚失败只能如实报错 */ }
            }
            return new(false, "安装失败：" + ex.Message);
        }
        finally
        {
            if (Directory.Exists(stage)) SafeDelete(stage);
        }
    }

    /// <summary>卸载标记文件：程序集被占用时先写它，扫描器据此跳过，下次启动清理。</summary>
    public const string DisabledMarker = ".disabled";

    /// <summary>
    /// 卸载墓碑：放在 plugins 根目录（`.uninstalled-<id>`）。
    /// 为什么需要它：开发态每次构建都会由 ArchPacks.targets 把包重新拷回 plugins/，
    /// 光删目录的话，重启（含 IDE 重新构建）后包又出现。墓碑与目录解耦，
    /// 构建复制回来的包也会被扫描器忽略，直到用户重新安装。
    /// </summary>
    public static string TombstonePath(string pluginsRoot, string id)
        => Path.Combine(pluginsRoot, ".uninstalled-" + id);

    public static bool IsUninstalled(string pluginsRoot, string id)
        => File.Exists(TombstonePath(pluginsRoot, id));

    /// <summary>卸载：只删 plugins/ 下带 arch.json 的目录。</summary>
    public static InstallResult Uninstall(string id, string pluginsRoot)
    {
        if (!IsSafeId(id)) return new(false, "包 id 不合法：" + id);

        string dir = Path.Combine(pluginsRoot, id);
        if (!Directory.Exists(dir)) return new(false, "没有安装这个包：" + id);
        // 不再要求 arch.json 还在：上一次失败的删除可能已经把清单删掉了，
        // 只剩被占用的 dll；此时仍要允许卸载，否则这个包永远删不掉。

        try
        {
            Directory.Delete(dir, recursive: true);
            WriteTombstone(pluginsRoot, id);
            AppLog.Write("[pack] 卸载 " + id + "：目录已删除");
            return new(true, "已卸载 " + id + "，重启 QScope 生效", id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 程序集已在本进程加载，Windows 上删不掉 dll。
            // 退一步：把目录改名成 .trash-*（目录名变更不要求文件句柄可删），
            // 扫描器会跳过；下次启动由 PurgePending 清掉。
            string trash = Path.Combine(pluginsRoot,
                $".trash-{id}-{DateTime.Now:yyyyMMddHHmmss}");
            try
            {
                Directory.Move(dir, trash);
                WriteTombstone(pluginsRoot, id);
                AppLog.Write("[pack] 卸载 " + id + "：已改名到 " + trash);
                return new(true, "已卸载 " + id + "（文件将在下次启动时清理），重启 QScope 生效", id);
            }
            catch
            {
                // 改名也失败（极少见）：写标记文件，保证扫描器不再加载它
                try
                {
                    File.WriteAllText(Path.Combine(dir, DisabledMarker), DateTime.Now.ToString("O"));
                    WriteTombstone(pluginsRoot, id);
                    AppLog.Write("[pack] 卸载 " + id + "：已写 .disabled 标记");
                    return new(true, "已标记卸载 " + id + "，重启 QScope 时清理并生效", id);
                }
                catch
                {
                    return new(false, "卸载失败：" + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            return new(false, "卸载失败：" + ex.Message);
        }
    }

    private static void WriteTombstone(string pluginsRoot, string id)
    {
        try { File.WriteAllText(TombstonePath(pluginsRoot, id), DateTime.Now.ToString("O")); }
        catch { /* 写不进去就只能靠目录本身；不要因此让卸载失败 */ }
    }

    /// <summary>启动时清理上次卸载留下的目录（此时没有程序集占用）。</summary>
    public static void PurgePending(string pluginsRoot)
    {
        try
        {
            if (!Directory.Exists(pluginsRoot)) return;
            foreach (string dir in Directory.GetDirectories(pluginsRoot))
            {
                string name = Path.GetFileName(dir);
                bool trash = name.StartsWith(".trash-", StringComparison.OrdinalIgnoreCase);
                bool disabled = File.Exists(Path.Combine(dir, DisabledMarker));
                if (!trash && !disabled) continue;
                try { Directory.Delete(dir, recursive: true); } catch { /* 下次再清 */ }
            }
        }
        catch { /* 清理失败不影响启动 */ }
    }

    /// <summary>id 只允许小写字母/数字/点/减号/下划线（与清单校验一致，另挡路径分隔符）。</summary>
    private static bool IsSafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80) return false;
        foreach (var c in id)
        {
            bool ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_';
            if (!ok) return false;
        }
        return id != "." && id != "..";
    }

    private static void SafeDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 临时目录删不掉不致命 */ }
    }
}
