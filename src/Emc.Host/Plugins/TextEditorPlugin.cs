using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;

namespace Emc.Host.Plugins;

/// F4: тот же вид, что у просмотра, но с правкой. Сохраняет кодировку и переводы строк файла.
sealed class TextEditorPlugin : FilePlugin
{
    const int SizeLimit = 8 << 20, LineLimit = 5000;

    // Формально текст, но править его как текст никто не хочет
    static readonly HashSet<string> Foreign = [".pdf", ".rtf", ".eps", ".ps", ".ai"];

    public override bool Accepts(FileSample file) =>
        file.Length <= SizeLimit && !Foreign.Contains(file.Extension) && TextFile.LooksLikeText(file);

    public override async Task<FileView?> OpenAsync(FileSample file)
    {
        var loaded = await Task.Run(() =>
        {
            var stamp = Stamp(file.Path);
            byte[] data = file.Read(int.MaxValue);
            var (encoding, name) = TextFile.Detect(data);
            string text;
            try
            {
                text = encoding.GetString(data.AsSpan(encoding.GetPreamble().Length));
                // Если файл не восстанавливается байт в байт, сохранение испортило бы его — пусть откроет другая программа
                if (!TextFile.Encode(text, encoding).AsSpan().SequenceEqual(data)) return null;
            }
            catch (ArgumentException) { return null; }
            foreach (var line in text.AsSpan().EnumerateLines())
                if (line.Length > LineLimit) return null;
            return new Loaded(text, encoding, name, stamp);
        });
        return loaded == null ? null : new EditView(file, loaded);
    }

    sealed record Loaded(string Text, Encoding Encoding, string EncodingName, (DateTime, long) Stamp);

    static (DateTime, long) Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
    }

    sealed class EditView : CodeView
    {
        readonly string _path;
        readonly Highlighter _highlighter;
        Encoding _encoding;
        string _encodingName;
        (DateTime, long) _stamp;

        public EditView(FileSample file, Loaded loaded) : base(loaded.Text, "", lineNumbers: true)
        {
            _path = file.Path;
            (_encoding, _encodingName, _stamp) = (loaded.Encoding, loaded.EncodingName, loaded.Stamp);
            Editor.IsReadOnly = false;
            Editor.Options.ConvertTabsToSpaces = UsesSpaces(loaded.Text);
            Editor.Document.UndoStack.ClearAll(); // загрузка текста — не правка
            Editor.Document.UndoStack.MarkAsOriginalFile();
            Editor.Document.UndoStack.PropertyChanged += (_, _) => UpdateStatus();
            _highlighter = Highlighter.Attach(Editor, file.Name);
            Editor.PreviewKeyDown += (_, e) =>
            {
                if (!(e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None || e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)) return;
                e.Handled = true;
                Save();
            };
            UpdateStatus();
        }

        public override bool IsEditor => true;
        public override bool IsDirty => !Editor.Document.UndoStack.IsOriginalFile;

        protected override string Info
        {
            get
            {
                if (_path == null) return ""; // вызов из базового конструктора
                string ending = Editor.Document.LineCount > 1 && Editor.Document.GetLineByNumber(1).DelimiterLength == 2 ? "CRLF" : "LF";
                return $"{_encodingName}   {ending}   {(IsDirty ? "● не сохранено" : "сохранено")}";
            }
        }

        public override bool ConfirmClose()
        {
            if (!IsDirty) return true;
            return Prompt.AskToSave(Window.GetWindow(this)!, Path.GetFileName(_path)) switch
            {
                true => Save(),
                false => true,
                null => false,
            };
        }

        bool Save()
        {
            var owner = Window.GetWindow(this)!;
            try
            {
                if (Stamp(_path) != _stamp && !Prompt.Confirm(owner, "Файл изменился",
                    "Пока файл был открыт, его изменила или удалила другая программа. Записать твою версию поверх?", "Записать")) return false;
                byte[] data;
                try { data = TextFile.Encode(Editor.Text, _encoding); }
                catch (EncoderFallbackException)
                {
                    if (!Prompt.Confirm(owner, "Кодировка", $"В тексте есть символы, которых нет в {_encodingName}. Сохранить файл в UTF-8?", "Сохранить в UTF-8")) return false;
                    (_encoding, _encodingName) = (new UTF8Encoding(false), "UTF-8");
                    data = TextFile.Encode(Editor.Text, _encoding);
                }
                // Пишем в тот же файл, а не подменяем его: так целы права, атрибуты и ссылки
                using (var file = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                {
                    file.Write(data);
                    file.SetLength(data.Length);
                }
                _stamp = Stamp(_path);
                Editor.Document.UndoStack.MarkAsOriginalFile();
                UpdateStatus();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Prompt.Show(owner, "Не удалось сохранить", e.Message);
                return false;
            }
        }

        static bool UsesSpaces(string text)
        {
            int spaces = 0, tabs = 0, seen = 0;
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                if (line.StartsWith("  ")) spaces++;
                else if (line.StartsWith("\t")) tabs++;
                if (++seen > 2000) break;
            }
            return spaces >= tabs;
        }

        public override void Dispose() => _highlighter.Dispose();
    }
}
