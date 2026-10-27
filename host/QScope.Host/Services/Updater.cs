// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;

namespace QScope.Host.Services;

/// <summary>更新源常量（唯一出处；改动请同步 NAS 上的发布目录）。</summary>
public static class UpdateSource
{
    public const string BaseUrl = "https://dudua.synology.me:8443/download/QScope/";
    public const string AppPrefix = "QScope";
    /// <summary>低于这个字节数的安装包视为不完整（截断/半截响应），拒绝安装。</summary>
    public const long MinInstallerBytes = 100_000;
}

/// <summary>
/// 更新检查与下载（自建 NAS 目录页 + 正则取版本），dudu 家族通用更新链路的 C# 版。
///
/// 流程与分寸：
/// - 目录页是 nginx autoindex（`.index.php` 与裸路径两种格式都试）；
///   安装包名形如 QScope_Setup_1.3.0.exe，正则取版本后按数字比大小（别用字符串比）；
/// - 当前版本单一来源 = csproj 的 &lt;Version&gt;（编进程序集，与关于页同一处）；
/// - 静默安装 `/SILENT /CLOSEAPPLICATIONS`：装完由 iss 的 [Run] 段拉起新版，
///   关闭中的旧 QScope 由 Inno 负责结束（CloseApplications=yes）。
///
/// 为什么放行自签证书：更新源是自建 NAS（Synology 默认证书），不走它就没有更新
/// 功能。传输内容只有公开安装包、没有凭据，风险面成立；真要防投毒靠的是
/// 安装包本身由本机构建 + 版本号单调递增的发布纪律。
/// </summary>
public static class Updater
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        // 自签证书：见类注释。仅用于私有更新源。
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>当前版本（csproj 的 &lt;Version&gt;，与关于页同源）。</summary>
    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// <summary>
    /// 从目录页 HTML 里找最新的安装包。返回 (版本原文, 文件名)；没有安装包返回 null。
    /// 纯逻辑，WebSmoke 直接链接测试。
    /// </summary>
    public static (string VersionText, string FileName)? FindLatest(string html, string prefix)
    {
        var pattern = new Regex(
            Regex.Escape(prefix) + @"[_-]?(?:Setup[_-]?)?v?\.?(\d+\.\d+\.\d+)\.exe",
            RegexOptions.IgnoreCase);
        Version? best = null;
        string bestRaw = "", bestFile = "";
        foreach (Match m in pattern.Matches(html))
        {
            if (!System.Version.TryParse(m.Groups[1].Value, out var v)) continue;
            if (best != null && v <= best) continue;
            best = v;
            bestRaw = m.Groups[1].Value;
            bestFile = m.Value;
        }
        return best == null ? null : (bestRaw, bestFile);
    }

    /// <summary>
    /// 拉目录页并比较版本。返回 null 表示"已是最新或目录里没有安装包"；
    /// 有新版返回 (新版本原文, 安装包完整 URL)。
    /// </summary>
    public static async Task<(string VersionText, string Url)?> CheckLatestAsync()
    {
        var html = await FetchDirectoryPageAsync();
        var found = FindLatest(html, UpdateSource.AppPrefix);
        if (found == null) return null;
        if (!System.Version.TryParse(found.Value.VersionText, out var latest)) return null;
        if (latest <= CurrentVersion) return null;
        var baseUri = new Uri(UpdateSource.BaseUrl);
        return (found.Value.VersionText, new Uri(baseUri, found.Value.FileName).ToString());
    }

    private static async Task<string> FetchDirectoryPageAsync()
    {
        string? lastError = null;
        foreach (var url in new[] { UpdateSource.BaseUrl + ".index.php", UpdateSource.BaseUrl })
        {
            try
            {
                return await Http.GetStringAsync(url);
            }
            catch (Exception ex)
            {
                lastError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        throw new InvalidOperationException(lastError ?? "打不开更新目录");
    }

    /// <summary>下载安装包到 %TEMP%\QScopeUpdate\。进度按 1MB 或 0.2s 限频上报（照抄 dudu 惯例）。</summary>
    public static async Task<string> DownloadAsync(string url,
        IProgress<(long Done, long Total, double SpeedMBps)>? progress = null,
        CancellationToken cancel = default)
    {
        var fileName = Path.GetFileName(new Uri(url).LocalPath);
        var dir = Path.Combine(Path.GetTempPath(), "QScopeUpdate");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, fileName);

        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync(cancel);
        await using var fs = new FileStream(target, FileMode.Create, FileAccess.Write);

        var buffer = new byte[64 * 1024];
        long done = 0;
        var start = Environment.TickCount64;
        var lastEmit = 0L;
        int read;
        while ((read = await src.ReadAsync(buffer, cancel)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read), cancel);
            done += read;
            var now = Environment.TickCount64;
            // 限频：每 1MB 或每 0.2 秒一次，别刷爆 UI 线程
            if (progress != null && (done - lastEmit >= 1024 * 1024 || now - lastEmit > 200))
            {
                lastEmit = done;
                var speed = done / Math.Max(now - start, 1) / 1024.0 / 1024.0;
                progress.Report((done, total, speed));
            }
        }

        if (new FileInfo(target).Length < UpdateSource.MinInstallerBytes)
        {
            File.Delete(target);
            throw new InvalidOperationException("下载的文件过小，已放弃安装（可能不是完整安装包）");
        }
        return target;
    }

    /// <summary>静默安装并返回；装完由 iss 的 [Run] 段拉起新版，旧进程由 Inno 结束。</summary>
    public static void LaunchInstaller(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }
}
