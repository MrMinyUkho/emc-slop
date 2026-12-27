using System.Text;

namespace Emc.Host.Plugins;

/// Определение кодировки, общее для просмотра и правки.
static class TextFile
{
    static TextFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static bool LooksLikeText(FileSample file) => HasUtf16Mark(file.Head) || !file.Head.Contains((byte)0);

    /// Encoding пишет ту же метку порядка байтов, что была в файле; при записи непредставимых символов бросает исключение.
    public static (Encoding Encoding, string Name) Detect(ReadOnlySpan<byte> d)
    {
        if (d.StartsWith((byte[])[0xFF, 0xFE])) return (new UnicodeEncoding(false, true, true), "UTF-16 LE");
        if (d.StartsWith((byte[])[0xFE, 0xFF])) return (new UnicodeEncoding(true, true, true), "UTF-16 BE");
        if (d.StartsWith((byte[])[0xEF, 0xBB, 0xBF])) return (new UTF8Encoding(true, true), "UTF-8 BOM");
        // Лимит размера мог разрезать последний символ — допускаем до трёх лишних байтов
        for (int cut = 0; cut <= 3 && cut <= d.Length; cut++)
            if (System.Text.Unicode.Utf8.IsValid(d[..^cut])) return (new UTF8Encoding(false), "UTF-8");
        return (Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback), "Windows-1251");
    }

    public static byte[] Encode(string text, Encoding encoding) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    static bool HasUtf16Mark(byte[] d) => d.Length >= 2 && (d[0], d[1]) is (0xFF, 0xFE) or (0xFE, 0xFF);
}
