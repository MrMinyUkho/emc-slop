using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Emc.Host.Plugins;

/// Просмотрщик или редактор, который открывается в области файлов панели.
///
/// Как добавить свой:
///   1. Класс-наследник FilePlugin: Accepts решает по расширению, размеру или первым байтам,
///      OpenAsync читает файл (тяжёлое — в Task.Run) и возвращает FileView.
///   2. Строка в списке Registry.Viewers (F3) или Registry.Editors (F4).
/// Клавиши, фокус, путь в шапке, закрытие по Esc и строку состояния берёт на себя панель.
abstract class FilePlugin
{
    public abstract bool Accepts(FileSample file);

    /// null — файл всё-таки не подошёл, попробовать следующий плагин. Вызывается в потоке интерфейса.
    public abstract Task<FileView?> OpenAsync(FileSample file);
}

/// Открытый файл на экране. Dispose вызывается при закрытии.
abstract class FileView : ContentControl, IDisposable
{
    string _status = "";

    /// Текст в нижней полосе панели.
    public string Status
    {
        get => _status;
        protected set { _status = value; StatusChanged?.Invoke(); }
    }
    public event Action? StatusChanged;

    protected FileView()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public abstract void TakeFocus();

    /// Редактору достаются Tab и F2, которые иначе забирает окно.
    public virtual bool IsEditor => false;

    /// Есть несохранённые правки.
    public virtual bool IsDirty => false;

    /// Спросить про несохранённое; false — пользователь передумал закрывать.
    public virtual bool ConfirmClose() => true;

    /// Этот же файл только что был открыт в previous: можно перенять позицию.
    public virtual void Continue(FileView previous) { }

    public virtual void Dispose() { }
}

/// Что известно о файле до открытия; Head — первые 8 КБ.
sealed record FileSample(string Path, long Length, byte[] Head)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension { get; } = System.IO.Path.GetExtension(Path).ToLowerInvariant();

    public static Task<FileSample> ReadAsync(string path) => Task.Run(() =>
    {
        using var file = OpenShared(path);
        byte[] head = new byte[8192];
        int read = file.ReadAtLeast(head, head.Length, false);
        return new FileSample(path, file.Length, head[..read]);
    });

    public FileStream Open() => OpenShared(Path);

    public byte[] Read(int limit)
    {
        using var file = Open();
        byte[] data = new byte[(int)Math.Min(file.Length, limit)];
        int read = file.ReadAtLeast(data, data.Length, false);
        return read == data.Length ? data : data[..read];
    }

    public string SizeText => Length switch
    {
        < 1024 => $"{Length} Б",
        < 1024 * 1024 => $"{Length / 1024.0:0.#} КБ",
        < 1L << 30 => $"{Length / 1048576.0:0.#} МБ",
        _ => $"{Length / 1073741824.0:0.##} ГБ",
    };

    // Файл может быть открыт другой программой на запись — смотреть это не мешает
    static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}

static class Registry
{
    /// Порядок важен: берётся первый подходящий. Hex принимает всё, поэтому последний.
    public static readonly FilePlugin[] Viewers = [new ImageViewer(), new PdfViewer(), new TextViewer(), new HexViewer()];

    /// Встроенные редакторы для F4. Если ни один не взялся, открывается связанная с файлом программа.
    public static readonly FilePlugin[] Editors = [new TextEditorPlugin()];
}
