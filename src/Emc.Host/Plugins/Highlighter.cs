using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using TextMateSharp.Grammars;
using TextMateSharp.Themes;

namespace Emc.Host.Plugins;

/// Подсветка грамматиками и темами VS Code (TextMate). Разбор идёт в фоне порциями сверху вниз: текст виден
/// сразу, цвета догоняют. После правки разбор начинается с изменённой строки и заканчивается, как только
/// состояние грамматики совпало с прежним: дальше ничего не изменилось.
sealed class Highlighter : DocumentColorizingTransformer, IDisposable
{
    readonly record struct Span(int Start, int End, Style Style);
    sealed record Entry(Span[] Spans, IStateStack End);
    sealed record Style(Brush? Foreground, bool Italic, bool Bold);

    /// Имена, которые VS Code узнаёт сам, а набор грамматик — только по расширению.
    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Dockerfile"] = ".dockerfile", ["Makefile"] = ".mak", ["CMakeLists.txt"] = ".cmake",
        [".csproj"] = ".xml", [".props"] = ".xml", [".targets"] = ".xml", [".slnx"] = ".xml", [".manifest"] = ".xml", [".resx"] = ".xml", [".xaml"] = ".xml", [".config"] = ".xml",
        [".ino"] = ".cpp", [".gitconfig"] = ".ini", [".editorconfig"] = ".ini", [".gitignore"] = ".ini", [".cfg"] = ".ini", [".conf"] = ".ini",
        [".jsonl"] = ".json", [".webmanifest"] = ".json", [".mjs"] = ".js", [".cjs"] = ".js", [".mts"] = ".ts",
    };

    // Грамматики загружаются долго, поэтому живут, пока жив процесс; доступ только под замком
    static readonly Lock Gate = new();
    static (bool Dark, RegistryOptions Options, TextMateSharp.Registry.Registry Registry, TextMateSharp.Themes.Theme Theme, Dictionary<string, Style> Styles)? _shared;

    readonly TextEditor _editor;
    readonly TextDocument _document;
    readonly string _name;
    readonly bool _dark = Emc.Host.Theme.Dark;

    // Всё ниже трогает только поток интерфейса
    readonly List<Entry?> _entries;
    int _next;    // первая строка, которую надо разобрать
    int _known;   // столько строк от начала уже разбиралось
    int _suspect; // до этой строки прежним состояниям верить нельзя
    int _version;
    bool _running, _closed;

    Highlighter(TextEditor editor, string name)
    {
        (_editor, _document, _name) = (editor, editor.Document, name);
        _entries = [.. new Entry?[_document.LineCount]];
        _document.Changed += Changed;
        editor.TextArea.TextView.LineTransformers.Add(this);
    }

    public static Highlighter Attach(TextEditor editor, string fileName)
    {
        var result = new Highlighter(editor, fileName);
        result.Pump();
        return result;
    }

    public void Dispose()
    {
        _closed = true;
        _document.Changed -= Changed;
    }

    void Changed(object? sender, DocumentChangeEventArgs e)
    {
        int first = _document.GetLineByOffset(e.Offset).LineNumber - 1;
        int last = _document.GetLineByOffset(e.Offset + e.InsertionLength).LineNumber - 1;
        int added = last - first + 1, removed = added - (_document.LineCount - _entries.Count);
        // Крайние строки сохраняют прежний разбор: первая — чтобы не мигали цвета, последняя — чтобы сравнить состояние
        Entry? head = _entries[first], tail = _entries[first + removed - 1];
        _entries.RemoveRange(first, removed);
        _entries.InsertRange(first, new Entry?[added]);
        _entries[first] = head;
        _entries[last] = tail;

        int shift = added - removed;
        if (_known > first) _known = Math.Max(_known + shift, last + 1);
        if (_next < _known || _suspect > 0) _suspect = Math.Max(_suspect, _next) + Math.Max(shift, 0);
        _suspect = Math.Min(Math.Max(_suspect, last), _entries.Count);
        _next = Math.Min(_next, first);
        _version++;
        Pump();
    }

    async void Pump()
    {
        if (_running) return;
        _running = true;
        try
        {
            int batch = 100;
            while (!_closed && _next < _entries.Count)
            {
                int version = _version, start = _next;
                var state = start == 0 ? null : _entries[start - 1]?.End;
                var lines = new string[Math.Min(batch, _entries.Count - start)];
                for (int i = 0; i < lines.Length; i++) lines[i] = _document.GetText(_document.GetLineByNumber(start + i + 1));
                var parsed = await Task.Run(() => Parse(lines, state));
                if (parsed == null) return; // для такого файла грамматики нет
                if (_closed) return;
                if (version != _version) { batch = 100; continue; } // пока разбирали, текст поменяли

                int done = start;
                bool settled = false;
                foreach (var entry in parsed)
                {
                    var before = _entries[done];
                    _entries[done] = entry;
                    done++;
                    if (done - 1 >= _suspect && done <= _known && before != null && before.End.Equals(entry.End)) { settled = true; break; }
                }
                Repaint(start, done - 1);
                _known = Math.Max(_known, done);
                _next = settled ? _known : done;
                if (settled || done >= _known) _suspect = 0;
                batch = 1000;
            }
        }
        // Ошибка в чужой грамматике — не повод терять текст: он остаётся одноцветным
        catch (Exception e) when (e is not OutOfMemoryException) { System.Diagnostics.Debug.WriteLine(e); }
        finally { _running = false; }
    }

    List<Entry>? Parse(string[] lines, IStateStack? state)
    {
        lock (Gate)
        {
            if (_shared?.Dark != _dark)
            {
                var options = new RegistryOptions(_dark ? ThemeName.DarkPlus : ThemeName.LightPlus);
                var registry = new TextMateSharp.Registry.Registry(options);
                _shared = (_dark, options, registry, registry.GetTheme(), []);
            }
            var shared = _shared!.Value;
            if (Grammar(shared.Options, shared.Registry, _name) is not { } grammar) return null;
            var result = new List<Entry>(lines.Length);
            foreach (string line in lines)
            {
                if (_closed) break;
                // Очень длинную строку, вставленную в редактор, не раскрашиваем
                if (line.Length > 5000 && state != null) { result.Add(new Entry([], state)); continue; }
                var tokens = grammar.TokenizeLine(line, state, TimeSpan.FromMilliseconds(200));
                state = tokens.RuleStack;
                result.Add(new Entry(Spans(tokens.Tokens, line.Length, shared.Theme, shared.Styles), state));
            }
            return result;
        }
    }

    static IGrammar? Grammar(RegistryOptions options, TextMateSharp.Registry.Registry registry, string name)
    {
        string extension = Aliases.GetValueOrDefault(name) ?? Path.GetExtension(name).ToLowerInvariant();
        extension = Aliases.GetValueOrDefault(extension) ?? extension;
        if (extension.Length == 0 || options.GetLanguageByExtension(extension) is not { } language) return null;
        return registry.LoadGrammar(options.GetScopeByLanguageId(language.Id));
    }

    static Span[] Spans(IToken[] tokens, int length, TextMateSharp.Themes.Theme theme, Dictionary<string, Style> styles)
    {
        var result = new List<Span>(tokens.Length);
        foreach (var token in tokens)
        {
            int start = Math.Min(token.StartIndex, length), end = Math.Min(token.EndIndex, length);
            if (start >= end) continue;
            string key = string.Join(' ', token.Scopes);
            if (!styles.TryGetValue(key, out var style)) styles[key] = style = Resolve(theme, token.Scopes);
            if (style.Foreground == null && !style.Italic && !style.Bold) continue;
            if (result.Count > 0 && result[^1] is var last && last.End == start && last.Style == style) result[^1] = last with { End = end };
            else result.Add(new Span(start, end, style));
        }
        return [.. result];
    }

    static Style Resolve(TextMateSharp.Themes.Theme theme, List<string> scopes)
    {
        int color = 0;
        var font = TextMateSharp.Themes.FontStyle.NotSet;
        foreach (var rule in theme.Match(scopes))
        {
            if (color == 0 && rule.foreground > 0) color = rule.foreground;
            if (font == TextMateSharp.Themes.FontStyle.NotSet) font = rule.fontStyle;
        }
        Brush? brush = null;
        if (color > 0)
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.GetColor(color)));
            brush.Freeze();
        }
        bool set = font != TextMateSharp.Themes.FontStyle.NotSet;
        return new Style(brush, set && font.HasFlag(TextMateSharp.Themes.FontStyle.Italic), set && font.HasFlag(TextMateSharp.Themes.FontStyle.Bold));
    }

    /// Перерисовываем, только если готовые строки сейчас на экране.
    void Repaint(int first, int last)
    {
        var view = _editor.TextArea.TextView;
        if (!view.VisualLinesValid || view.VisualLines.Count == 0) return; // нарисуется само
        if (view.VisualLines[^1].LastDocumentLine.LineNumber > first && view.VisualLines[0].FirstDocumentLine.LineNumber <= last + 1) view.Redraw(DispatcherPriority.Render);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        int index = line.LineNumber - 1;
        if (index >= _entries.Count || _entries[index]?.Spans is not { } spans) return;
        foreach (var span in spans)
        {
            if (span.Start >= line.Length) break;
            ChangeLinePart(line.Offset + span.Start, line.Offset + Math.Min(span.End, line.Length), element =>
            {
                if (span.Style.Foreground != null) element.TextRunProperties.SetForegroundBrush(span.Style.Foreground);
                if (!span.Style.Italic && !span.Style.Bold) return;
                var face = element.TextRunProperties.Typeface;
                element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily,
                    span.Style.Italic ? FontStyles.Italic : face.Style, span.Style.Bold ? FontWeights.Bold : face.Weight, face.Stretch));
            });
        }
    }
}
