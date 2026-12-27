using System.Text;

namespace Emc.Host.Plugins;

sealed class TextViewer : FilePlugin
{
    const int SizeLimit = 32 << 20, HighlightLimit = 4 << 20, LineLimit = 5000;

    public override bool Accepts(FileSample file) => TextFile.LooksLikeText(file);

    public override async Task<FileView?> OpenAsync(FileSample file)
    {
        var (text, info, broken) = await Task.Run(() =>
        {
            byte[] data = file.Read(SizeLimit);
            var (encoding, name) = TextFile.Detect(data);
            string text = encoding is UTF8Encoding
                ? Encoding.UTF8.GetString(data.AsSpan(encoding.GetPreamble().Length)) // не падает на разрезанном символе
                : encoding.GetString(data.AsSpan(encoding.GetPreamble().Length, (data.Length - encoding.GetPreamble().Length) & (encoding is UnicodeEncoding ? ~1 : ~0)));
            string ending = text.Contains("\r\n") ? "CRLF" : "LF";
            bool broken = BreakLongLines(ref text);
            string info = $"{name}   {ending}   {file.SizeText}";
            if (file.Length > data.Length) info += $"   показаны первые {SizeLimit >> 20} МБ";
            if (broken) info += "   длинные строки разбиты";
            return (text, info, broken);
        });
        return new HighlightedView(text, info, text.Length <= HighlightLimit && !broken ? file.Name : null);
    }

    sealed class HighlightedView : CodeView
    {
        readonly Highlighter? _highlighter;

        public HighlightedView(string text, string info, string? name) : base(text, info, lineNumbers: true)
        {
            if (name != null) _highlighter = Highlighter.Attach(Editor, name);
        }

        public override void Dispose() => _highlighter?.Dispose();
    }

    /// Строка на мегабайт (минифицированный JS, JSON) надолго подвесила бы отрисовку.
    static bool BreakLongLines(ref string text)
    {
        int start = 0;
        bool found = false;
        foreach (var line in text.AsSpan().EnumerateLines())
            if (line.Length > LineLimit) { found = true; break; }
        if (!found) return false;
        var result = new StringBuilder(text.Length + text.Length / LineLimit + 16);
        for (int i = 0; i < text.Length; i++)
        {
            result.Append(text[i]);
            if (text[i] == '\n') start = i + 1;
            else if (i + 1 - start >= LineLimit && !char.IsHighSurrogate(text[i])) { result.Append('\n'); start = i + 1; }
        }
        text = result.ToString();
        return true;
    }
}
