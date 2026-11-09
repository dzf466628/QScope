// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text;

namespace QScope.Sdk;

/// <summary>
/// 源码文件的「按原编码读、按原编码写」。
///
/// 为什么要有：WPF 的 .xaml 与 WinForms 的 .Designer.cs 都可能不是 UTF-8——
/// 老工程常见 GB2312/GB18030，个别工具链会存 UTF-16。直接按 UTF-8 解码会得到
/// 替换字符（U+FFFD），再写回去就是**整份文件的中文被毁**，而且用户很难察觉
/// （文件仍能打开，只是字都变成了问号/方块）。
///
/// 策略与网页回写（WebPatcher.ReadText）同口径：认不出来就拒绝写，绝不猜。
/// 识别顺序：BOM → 无 NUL 的严格 UTF-8 → GB18030 → 拒绝。
/// </summary>
public static class SourceTextFile
{
    public sealed record Content(string Text, string EncodingName, bool HasBom);

    private static bool _providerReady;

    private static void EnsureProvider()
    {
        if (_providerReady) return;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { /* 注册失败后续按不支持处理 */ }
        _providerReady = true;
    }

    /// <summary>读取并识别编码。无法安全识别时抛 <see cref="InvalidDataException"/>（消息可直接给用户看）。</summary>
    public static Content Read(string file)
    {
        EnsureProvider();
        byte[] bytes = File.ReadAllBytes(file);

        if (bytes.Length >= 4
            && ((bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
             || (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)))
            throw new InvalidDataException("不支持 UTF-32 编码，已拒绝回写");

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new Content(Decode(bytes, 3, new UTF8Encoding(false, true)), "utf-8", true);

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return new Content(Decode(bytes, 2, new UnicodeEncoding(false, false, true)), "utf-16le", true);

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return new Content(Decode(bytes, 2, new UnicodeEncoding(true, false, true)), "utf-16be", true);

        // 无 BOM 却含 NUL：几乎只可能是 UTF-16/32。宁可拒绝，也不要把文件改成乱码。
        if (Array.IndexOf(bytes, (byte)0) >= 0)
            throw new InvalidDataException("文件没有 BOM 但包含 NUL 字节，疑似 UTF-16；请先另存为 UTF-8 再回写");

        try
        {
            return new Content(new UTF8Encoding(false, true).GetString(bytes), "utf-8", false);
        }
        catch (DecoderFallbackException) { /* 不是合法 UTF-8，继续试 GB18030 */ }

        try
        {
            var gb = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return new Content(gb.GetString(bytes), "gb18030", false);
        }
        catch (Exception) { /* 也不是 GB18030 */ }

        throw new InvalidDataException("无法安全识别文件编码（既不是 UTF-8 也不是 GB18030），已拒绝回写");
    }

    /// <summary>按读入时的编码写回；先写临时文件再替换，避免半截文件。</summary>
    public static void Write(string file, string text, string encodingName, bool hasBom)
    {
        EnsureProvider();
        var enc = GetEncoding(encodingName);
        byte[] content = enc.GetBytes(text);
        if (hasBom)
        {
            byte[] preamble = encodingName switch
            {
                "utf-8" => new UTF8Encoding(true).GetPreamble(),
                "utf-16le" => new UnicodeEncoding(false, true, true).GetPreamble(),
                "utf-16be" => new UnicodeEncoding(true, true, true).GetPreamble(),
                _ => enc.GetPreamble(),
            };
            content = preamble.Concat(content).ToArray();
        }

        string tmp = file + ".qscope_tmp_" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(content, 0, content.Length);
            File.Move(tmp, file, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 残留临时文件不影响结果 */ }
        }
    }

    private static string Decode(byte[] bytes, int offset, Encoding enc)
        => enc.GetString(bytes, offset, bytes.Length - offset);

    private static Encoding GetEncoding(string name)
    {
        EnsureProvider();
        return name switch
        {
            "utf-8" => new UTF8Encoding(false, true),
            "utf-16le" => new UnicodeEncoding(false, false, true),
            "utf-16be" => new UnicodeEncoding(true, false, true),
            _ => Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        };
    }
}
