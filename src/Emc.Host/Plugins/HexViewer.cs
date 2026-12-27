using System.Text;

namespace Emc.Host.Plugins;

/// Запасной вариант для двоичных файлов.
sealed class HexViewer : FilePlugin
{
    const int Limit = 1 << 20;

    public override bool Accepts(FileSample file) => true;

    public override async Task<FileView?> OpenAsync(FileSample file)
    {
        string text = await Task.Run(() => Dump(file.Read(Limit)));
        string info = $"HEX   {file.SizeText}" + (file.Length > Limit ? "   показан первый 1 МБ" : "");
        return new CodeView(text, info, lineNumbers: false);
    }

    static string Dump(ReadOnlySpan<byte> d)
    {
        const string digits = "0123456789ABCDEF";
        var s = new StringBuilder(d.Length / 16 * 78 + 80);
        for (int i = 0; i < d.Length; i += 16)
        {
            var row = d.Slice(i, Math.Min(16, d.Length - i));
            s.Append(i.ToString("X8")).Append("  ");
            for (int j = 0; j < 16; j++)
            {
                if (j == 8) s.Append(' ');
                if (j < row.Length) s.Append(digits[row[j] >> 4]).Append(digits[row[j] & 15]).Append(' ');
                else s.Append("   ");
            }
            s.Append(' ');
            foreach (byte b in row) s.Append(b is >= 32 and < 127 ? (char)b : '·');
            s.Append('\n');
        }
        return s.ToString();
    }
}
