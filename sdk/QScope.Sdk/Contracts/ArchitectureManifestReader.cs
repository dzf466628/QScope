// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;

namespace QScope.Sdk;

/// <summary>
/// 读取与校验功能包清单（`arch.json`）。
///
/// 为什么校验放在 SDK 而不是加载器里：安装（解压前）和启动（加载前）都要判同一套规则，
/// 两处各写一份迟早会走偏——一边放行的包，另一边拒绝，用户看到的是"装上了但用不了"。
/// </summary>
public static class ArchitectureManifestReader
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>读包目录下的 arch.json，并校验。目录里没有清单时返回明确错误。</summary>
    /// <param name="shellVersion">主壳版本；给了才校验 minShellVersion，不给只解析不比较。</param>
    public static (ArchitectureManifest? Manifest, string? Error) ReadPackage(
        string packageDir, int shellApiVersion, Version? shellVersion = null)
    {
        var path = Path.Combine(packageDir, "arch.json");
        if (!File.Exists(path)) return (null, "包内缺少 arch.json");
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            return (null, "读取 arch.json 失败：" + ex.Message);
        }
        var (manifest, error) = Parse(json);
        if (manifest == null) return (null, error);
        return Validate(manifest, packageDir, shellApiVersion, shellVersion) is { } bad
            ? (null, bad)
            : (manifest, null);
    }

    /// <summary>
    /// 从程序集的嵌入资源读清单。
    ///
    /// 包里的 arch.json 同时被两处消费：打包脚本（决定 zip 内容）和功能包自己
    /// （向主壳报 id/版本）。用同一份文件、以嵌入资源形式带进 dll，避免代码里
    /// 再手抄一份 id/版本——抄错的表现是"装上了但主壳认不出"。
    /// </summary>
    public static (ArchitectureManifest? Manifest, string? Error) FromAssembly(
        System.Reflection.Assembly assembly, string resourceName)
    {
        try
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return (null, $"程序集内缺少清单资源：{resourceName}");
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception ex)
        {
            return (null, "读取内嵌清单失败：" + ex.Message);
        }
    }

    /// <summary>只解析，不校验（远端清单也走这里）。</summary>
    public static (ArchitectureManifest? Manifest, string? Error) Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, "清单为空");
        try
        {
            var m = JsonSerializer.Deserialize<ArchitectureManifest>(json, JsonOpts);
            return m == null ? (null, "清单解析结果为空") : (m, null);
        }
        catch (JsonException ex)
        {
            return (null, "清单不是合法 JSON：" + ex.Message);
        }
    }

    /// <summary>
    /// 校验清单与包目录是否一致。返回 null 表示通过，否则返回一句可直接展示的原因。
    /// </summary>
    /// <param name="shellVersion">主壳版本；给了才校验 minShellVersion。</param>
    public static string? Validate(
        ArchitectureManifest m, string packageDir, int shellApiVersion, Version? shellVersion = null)
    {
        if (string.IsNullOrWhiteSpace(m.Id)) return "清单缺少 id";
        foreach (var c in m.Id)
        {
            bool ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_';
            if (!ok) return $"id 只能用小写字母/数字/点/减号/下划线：{m.Id}";
        }
        if (string.IsNullOrWhiteSpace(m.Name)) return "清单缺少 name";
        if (string.IsNullOrWhiteSpace(m.Version)) return "清单缺少 version";
        if (m.ApiVersion != shellApiVersion)
            return $"接口版本不匹配（包 {m.ApiVersion} / 主壳 {shellApiVersion}）";

        if (!string.IsNullOrWhiteSpace(m.MinShellVersion))
        {
            if (!Version.TryParse(m.MinShellVersion, out var min))
                return $"minShellVersion 不是合法版本号：{m.MinShellVersion}";
            if (shellVersion != null && shellVersion < min)
                return $"需要主壳 {min} 或更高（当前 {shellVersion}）";
        }

        if (string.IsNullOrWhiteSpace(m.Assembly)) return "清单缺少 assembly";
        if (!File.Exists(Path.Combine(packageDir, m.Assembly)))
            return $"入口程序集不存在：{m.Assembly}";
        return null;
    }
}
