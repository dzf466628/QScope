// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace QScope.Host.Services;

/// <summary>远端目录里的一个功能包文件。</summary>
public sealed record RemotePack(string Id, string Version, string FileName, string Url);

/// <summary>
/// 从 NAS 目录页发现功能包（与软件更新同一个下载根，子目录 `packs/`）。
///
/// 为什么解析目录页而不是清单文件：当前发布流程只上传 `.qs`，没有 index.json；
/// 目录页是 nginx autoindex，文件名本身已经带 id 与版本，够用且零维护。
/// 代价：拿不到 apiVersion / 最低主壳版本，这两个仍由安装时的清单校验兜底。
///
/// 文件名约定：`qscope.arch.&lt;id&gt;-&lt;版本&gt;.qs`，例如 `qscope.arch.android-1.0.0.qs`。
/// </summary>
public static class PackUpdates
{
    /// <summary>远端功能包目录（与 UpdateSource.BaseUrl 同一个下载根）。</summary>
    public static Uri PacksDir => new(UpdateSource.BaseUrl + "packs/");

    private static readonly Regex FilePattern = new(
        @"(?<file>qscope\.arch\.[A-Za-z0-9._-]+?-(?<ver>\d+\.\d+\.\d+)\.qs)(?![\w.])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        // 与软件更新同源：自建 NAS 的自签证书，内容只有公开包
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// 从目录页 HTML 解析功能包；同一 id 只留最高版本。纯逻辑，测试直接喂字符串。
    /// </summary>
    public static IReadOnlyList<RemotePack> ParseIndex(string html, Uri baseUri)
    {
        var best = new Dictionary<string, (Version Ver, RemotePack Pack)>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in FilePattern.Matches(html))
        {
            string file = m.Groups["file"].Value;
            if (!Version.TryParse(m.Groups["ver"].Value, out var ver)) continue;

            // 去掉版本后缀得到 id：qscope.arch.android-1.0.0.qs → qscope.arch.android
            string id = file[..file.LastIndexOf('-' + m.Groups["ver"].Value, StringComparison.OrdinalIgnoreCase)];
            if (best.TryGetValue(id, out var old) && old.Ver >= ver) continue;

            best[id] = (ver, new RemotePack(
                id, m.Groups["ver"].Value, file, new Uri(baseUri, file).ToString()));
        }
        return best.Values.Select(x => x.Pack).OrderBy(p => p.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>拉目录页并解析。`.index.php` 与裸路径两种格式都试，和软件更新保持同一策略。</summary>
    public static async Task<IReadOnlyList<RemotePack>> FetchAsync()
    {
        Uri dir = PacksDir;
        string html = await GetAsync(new Uri(dir, ".index.php")) ?? await GetAsync(dir)
            ?? throw new InvalidOperationException("打不开远端功能包目录：" + dir);
        return ParseIndex(html, dir);
    }

    private static async Task<string?> GetAsync(Uri url)
    {
        try { return await Http.GetStringAsync(url); }
        catch { return null; }
    }

    /// <summary>下载 .qs 到临时目录，返回本地路径（安装器负责校验与落盘）。</summary>
    public static async Task<string> DownloadAsync(RemotePack pack)
    {
        string dir = Path.Combine(Path.GetTempPath(), "QScopePacks");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, pack.FileName);
        byte[] bytes = await Http.GetByteArrayAsync(pack.Url);
        if (bytes.Length == 0) throw new InvalidOperationException("下载到的文件是空的：" + pack.Url);
        await File.WriteAllBytesAsync(target, bytes);
        return target;
    }
}
