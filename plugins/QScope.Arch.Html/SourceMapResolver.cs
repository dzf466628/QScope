// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QScope.Arch.Html;

/// <summary>反解结果：源文件 + 源行列（行列均为 1-based，与 V8 栈帧口径一致）。</summary>
public sealed record JsxSourcePos(string File, int Line, int Col);

/// <summary>
/// Base64 VLQ 解码 + sourcemap 查询（纯逻辑，无 IO，便于测试工程直接链接）。
///
/// 只实现查询所需的最小集：mappings → 绝对坐标 segments → 给定产物行列找
/// 「生成列 ≤ 目标列的最近带源段」。dev server（Vite/esbuild）的 mappings 按生成
/// 位置升序输出，但这里不做顺序假设，按位置二分/线性扫都稳。
/// </summary>
public static class SourceMapDecoder
{
    private const string B64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    /// <summary>一个映射段：生成位置 → 源位置（行列均为 0-based；SourceIndex 指向 sources[]）。</summary>
    public readonly record struct Segment(int GenLine, int GenCol, int SourceIndex, int SrcLine, int SrcCol, bool HasSource);

    /// <summary>
    /// 解析 sourcemap JSON 的 mappings 字段。sourceIndex/srcLine/srcCol 为段内相对值，
    /// 这里直接累计成绝对值返回。
    /// </summary>
    public static List<Segment> DecodeMappings(string mappings)
    {
        var result = new List<Segment>();
        int genLine = 0, srcIdx = 0, srcLine = 0, srcCol = 0;
        foreach (var lineStr in mappings.Split(';'))
        {
            int genCol = 0;   // 生成列每行重置；其余字段跨行累计（规范如此）
            if (lineStr.Length > 0)
            {
                foreach (var segStr in lineStr.Split(','))
                {
                    if (segStr.Length == 0) continue;
                    var fields = DecodeVlq(segStr);
                    genCol += fields[0];
                    if (fields.Count >= 4)
                    {
                        srcIdx += fields[1];
                        srcLine += fields[2];
                        srcCol += fields[3];
                        result.Add(new Segment(genLine, genCol, srcIdx, srcLine, srcCol, true));
                    }
                    else
                    {
                        result.Add(new Segment(genLine, genCol, 0, 0, 0, false));
                    }
                }
            }
            genLine++;
        }
        return result;
    }

    /// <summary>解码一段 Base64 VLQ（一个 segment 的全部字段）。</summary>
    private static List<int> DecodeVlq(string s)
    {
        var fields = new List<int>();
        int shift = 0, value = 0;
        foreach (var c in s)
        {
            int digit = B64.IndexOf(c);
            if (digit < 0) throw new FormatException($"VLQ 字符非法：{c}");
            bool cont = (digit & 32) != 0;
            value += (digit & 31) << shift;
            if (cont) { shift += 5; continue; }
            // 最低位是符号位，其余为绝对值（负数补码变体）
            int v = (value & 1) == 1 ? -(value >> 1) : (value >> 1);
            fields.Add(v);
            value = 0; shift = 0;
            if (fields.Count >= 5) break;   // nameIdx 之后不应再有字段，防御性截断
        }
        return fields;
    }

    /// <summary>
    /// 在 mappings 里查询产物位置（genLine 1-based，genCol 0-based，与 trace-mapping 口径一致）。
    /// 返回 sources 数组下标 + 源行列（0-based）。找不到映射返回 null。
    /// </summary>
    public static (int SourceIndex, int SrcLine, int SrcCol)? Query(
        IReadOnlyList<Segment> segments, int genLine1, int genCol0)
    {
        int best = -1;
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.GenLine != genLine1 - 1) continue;
            if (s.GenCol > genCol0) break;          // 已越过目标列（esbuild 输出有序）
            if (!s.HasSource) continue;             // 纯生成段（如刷新标记），不落源
            best = i;
        }
        if (best < 0)
        {
            // 目标列可能落在两个映射点之间且同行没有更早的段：退一步取该行**第一个**
            // 带源段（esbuild 对 jsxDEV 调用整体连续编码，起点即元素位置）。
            for (int i = 0; i < segments.Count; i++)
            {
                var s0 = segments[i];
                if (s0.GenLine == genLine1 - 1 && s0.HasSource) { best = i; break; }
            }
        }
        if (best < 0) return null;
        var hit = segments[best];
        return (hit.SourceIndex, hit.SrcLine, hit.SrcCol);
    }
}

/// <summary>
/// React 产物行列 → JSX 源码行列的反解服务（React 19 路径）。
///
/// 原理（spike 已实测 4/4 精确命中）：dev server 对每个源模块的响应尾部带内嵌
/// base64 sourcemap（含 sourcesContent 原始源码）；把 fiber._debugStack 业务帧的
/// 产物行列喂给 sourcemap 即得源码行列，列号精确落在 JSX 标签起点。
/// 模块内容按 URL（剥 query）缓存——同 dev server 会话内转译结果稳定；
/// HMR 后源码变了会命中旧缓存，但缓存里存的是**映射表**（源码结构级），
/// 行列漂移由回写前的旧行内容校验兜底（JsxPatcher 对不上即 Skipped，绝不写错）。
/// </summary>
public sealed class SourceMapResolver : IDisposable
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = true };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(5) };
        // dev server 场景全是本机/局域网，走系统代理反而可能被拦（本会话实测：
        // 代理对 127.0.0.1 直接 connection refused），明确禁用。
        return c;
    }

    private sealed class CachedMap
    {
        public List<SourceMapDecoder.Segment> Segments = new();
        public List<string> Sources = new();     // 绝对化后的源文件路径（与 SourceIndex 对齐）
    }

    private readonly ConcurrentDictionary<string, CachedMap?> _maps = new(StringComparer.Ordinal);

    /// <summary>
    /// 把 React 19 产物位置反解为源码位置。
    /// moduleUrl 为 owner stack 帧里的转译模块 URL（可带 query，内部剥掉做缓存键）。
    /// 拉不到 sourcemap / 无映射 / 源文件不存在时返回 null——调用方一律按 Skipped 处理。
    /// </summary>
    public async Task<JsxSourcePos?> ResolveAsync(string moduleUrl, int genLine, int genCol1)
    {
        var map = await GetMapAsync(moduleUrl).ConfigureAwait(true);
        if (map == null) return null;
        var hit = SourceMapDecoder.Query(map.Segments, genLine, genCol1 - 1);
        if (hit == null) return null;
        var (idx, srcLine, srcCol) = hit.Value;
        if (idx < 0 || idx >= map.Sources.Count) return null;
        string file = map.Sources[idx];
        if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
        return new JsxSourcePos(file, srcLine + 1, srcCol + 1);
    }

    /// <summary>批量预热：一次保存里可能涉及多个模块，先逐个拉缓存（并发 2，dev server 是单进程）。</summary>
    public async Task PrefetchAsync(IEnumerable<string> moduleUrls)
    {
        var tasks = moduleUrls.Distinct(StringComparer.Ordinal).Take(16)
            .Select(async u => await GetMapAsync(u).ConfigureAwait(true));
        try { await Task.WhenAll(tasks).ConfigureAwait(true); } catch { /* 单个失败不致命，查询时再报 */ }
    }

    /// <summary>
    /// 向 dev server 重新请求模块做转译校验：源码被写坏时 Vite 返回非 200。
    /// 无法校验（server 已停 / 网络断）按通过处理——校验是尽力而为的告警，不是闸门。
    /// </summary>
    public static async Task<bool> TranspileOkAsync(string moduleUrl)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var resp = await Http.GetAsync(moduleUrl, cts.Token).ConfigureAwait(true);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// 探测本机 dev server：对候选端口逐个 GET，第一个能返回的就算命中。
    /// 用于打开 React/Vite 工程时自动发现「npm run dev 已经跑着的那个端口」。
    /// 超时收紧到 600ms，六个端口全部拒绝也只花约 4 秒（连接拒绝是即时的）。
    /// </summary>
    /// <returns>命中的 baseUrl（http://localhost:{port}），没有则 null。</returns>
    /// <summary>
    /// 探测本工程的 dev server。
    ///
    /// 不能只看「端口返回 2xx」：5173/3000 这类端口经常同时跑着别的工程，
    /// 那样会把别人的页面当成当前工程渲染，再按当前工程的路径回写源码——
    /// 属于会改错文件的事故。这里要求 `/package.json` 的 name 与本地一致；
    /// 取不到就放弃自动接管（让用户走「按网址打开」手动确认），宁缺勿错。
    /// </summary>
    public static async Task<string?> ProbeDevServerAsync(string projectFolder, params int[] ports)
    {
        string? localName = ReadPackageName(projectFolder);
        if (string.IsNullOrWhiteSpace(localName)) return null;

        foreach (int port in ports)
        {
            if (await IsSameProjectAsync(port, localName!))
                return $"http://localhost:{port}";
        }
        return null;
    }

    private static string? ReadPackageName(string folder)
    {
        try
        {
            string pkg = Path.Combine(folder, "package.json");
            if (!File.Exists(pkg)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(pkg));
            return doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()
                : null;
        }
        catch { return null; }
    }

    private static async Task<bool> IsSameProjectAsync(int port, string localName)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
            using var resp = await Http.GetAsync($"http://localhost:{port}/package.json", cts.Token).ConfigureAwait(true);
            if (!resp.IsSuccessStatusCode) return false;
            string json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(true);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
                return false;
            return string.Equals(n.GetString(), localName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private async Task<CachedMap?> GetMapAsync(string moduleUrl)
    {
        string key = StripQuery(moduleUrl);
        if (_maps.TryGetValue(key, out var cached)) return cached;
        var map = await LoadMapAsync(key).ConfigureAwait(true);
        _maps[key] = map;   // null 也缓存：拉不到的模块不再反复打 dev server
        return map;
    }

    private async Task<CachedMap?> LoadMapAsync(string url)
    {
        try
        {
            string code = await Http.GetStringAsync(url).ConfigureAwait(true);
            string? mapJson = ExtractInlineMap(code);
            string? mapUrl = null;
            if (mapJson == null)
            {
                // 兜底：外链 sourceMappingURL（相对模块同目录）。dev server 一般内嵌，这条很少走。
                var refMatch = Regex.Match(code, @"//[#@]\s*sourceMappingURL\s*=\s*([^\s]+)\s*$",
                    RegexOptions.Multiline);
                if (refMatch.Success)
                {
                    var baseUri = new Uri(url);
                    mapUrl = new Uri(baseUri, refMatch.Groups[1].Value).ToString();
                    mapJson = await Http.GetStringAsync(mapUrl).ConfigureAwait(true);
                }
            }
            if (string.IsNullOrEmpty(mapJson)) return null;

            using var doc = System.Text.Json.JsonDocument.Parse(mapJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("mappings", out var mappingsEl) || mappingsEl.GetString() is not { } mappings)
                return null;
            var segments = SourceMapDecoder.DecodeMappings(mappings);

            // 源文件绝对化：esbuild 在 file 字段给绝对路径（实测）；缺失时用 sources
            // 自身（可能是绝对）或按模块 URL 推同目录。sourceRoot 规范上要前置。
            string? fileField = root.TryGetProperty("file", out var fEl) && fEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? fEl.GetString() : null;
            string sourceRoot = root.TryGetProperty("sourceRoot", out var rEl) && rEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? rEl.GetString() ?? "" : "";
            var sources = new List<string>();
            if (root.TryGetProperty("sources", out var srcEl) && srcEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var s in srcEl.EnumerateArray())
                {
                    string raw = s.GetString() ?? "";
                    sources.Add(AbsoluteSourcePath(raw, sourceRoot, fileField, url));
                }
            }
            return new CachedMap { Segments = segments, Sources = sources };
        }
        catch
        {
            return null;   // 网络/解析失败一律 null，调用方 Skipped
        }
    }

    private static string StripQuery(string url)
    {
        int q = url.IndexOf('?');
        if (q >= 0) url = url[..q];
        int h = url.IndexOf('#');
        if (h >= 0) url = url[..h];
        return url;
    }

    private static string? ExtractInlineMap(string code)
    {
        var m = Regex.Match(code, @"//[#@]\s*sourceMappingURL\s*=\s*data:application/json(?:;charset=[^;,]+)?;base64,([A-Za-z0-9+/=]+)");
        if (!m.Success) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)); }
        catch { return null; }
    }

    private static string AbsoluteSourcePath(string raw, string sourceRoot, string? fileField, string moduleUrl)
    {
        var s = string.IsNullOrEmpty(sourceRoot) ? raw : sourceRoot.TrimEnd('/') + "/" + raw;
        if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try { return new Uri(s).LocalPath; } catch { /* 保持原样走后面的兜底 */ }
        }
        if (Path.IsPathRooted(s)) return s;
        // file 字段（esbuild 给绝对路径）提供目录锚点；否则用模块 URL 的宿主与路径推
        if (!string.IsNullOrEmpty(fileField) && Path.IsPathRooted(fileField))
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fileField) ?? "", s));
        try
        {
            var moduleUri = new Uri(moduleUrl);
            if (moduleUri.IsFile)
                return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(moduleUri.LocalPath) ?? "", s));
        }
        catch { /* 非 file URI：返回相对路径，File.Exists 会拦住 */ }
        return s;
    }

    public void Dispose() { /* HttpClient 为静态共享，随进程结束 */ }
}
