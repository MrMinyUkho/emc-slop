using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Emc.Host.Plugins;

namespace Emc.Host;

/// Команды F-клавиш. source — активная панель, target — соседняя.
static class Commands
{
    public const string Help = """
        Tab — другая панель
        Enter, Ctrl+PgDn — войти в папку
        Ctrl+PgUp, Backspace — папка вверх
        Alt+← / Alt+→ — назад / вперёд

        F2, Shift+F6 — переименовать
        F3 — просмотр здесь же, F3 или Esc — закрыть
        F4 — редактировать здесь же; что не текст — в связанной программе
        Shift+F4 — всегда в связанной программе
        F2, Ctrl+S в редакторе — сохранить
        F5 — копировать в другую панель
        F6 — перенести в другую панель
        F7 — создать папку
        F8, Del — удалить в корзину
        F9 — меню отображения
        F10 — закрыть окно

        Insert — отметить и перейти ниже
        Num + / Num − — отметить / снять по маске
        Num * — обратить выделение

        В тексте: Ctrl+F — поиск, Ctrl+колесо — размер
        В картинке и PDF: Ctrl+колесо, + / − — масштаб, 0 — вписать, 1 — 100%
        В PDF: ← / → — страница назад / вперёд

        Alt+F1 / Alt+F2 — диск левой / правой панели
        Alt+I — открыть эту же папку в другой панели
        Alt+O — открыть папку под курсором в другой панели
        Ctrl+U — поменять панели местами
        Ctrl+R — обновить
        Ctrl+O — терминал в этой папке
        Ctrl+B — показать / скрыть быстрый доступ
        Ctrl+L — строка пути, Ctrl+F — фильтр
        Ctrl+N / Ctrl+W — новое окно / закрыть
        """;

    public static void Transfer(Window owner, ShellPane source, ShellPane target, bool move)
    {
        var items = source.Selection();
        if (items.Count == 0) return;
        bool started = false;
        try
        {
            string from = source.DiskPath;
            string what = Describe(items);
            string? input = Prompt.Ask(owner, move ? "Перенос" : "Копирование", $"{(move ? "Перенести" : "Копировать")} {what} в:",
                target.DiskPath, move ? "Перенести" : "Копировать", text => Resolve(text, from, items.Count, out _, out _));
            if (input == null) return;
            Resolve(input, from, items.Count, out string folder, out string? name);
            started = true;
            FileOps.Transfer(items, folder, name, move, SamePath(folder, from));
        }
        finally { if (!started) Free(items); }
    }

    /// Как в MC: существующая папка — цель; иначе последняя часть пути — новое имя (для одного объекта).
    static string? Resolve(string text, string from, int count, out string folder, out string? name)
    {
        folder = ""; name = null;
        if (text.Length == 0) return "Укажи папку назначения.";
        try
        {
            string full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(text.Trim('"')), from.Length > 0 ? from : @"C:\");
            if (Directory.Exists(full)) { folder = full; return null; }
            string? parent = Path.GetDirectoryName(full);
            if (count != 1 || parent == null || !Directory.Exists(parent) || text.EndsWith('\\')) return "Такой папки нет.";
            folder = parent;
            name = Path.GetFileName(full);
            return null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return "Неверный путь."; }
    }

    public static void Delete(Window owner, ShellPane source)
    {
        var items = source.Selection();
        if (items.Count == 0) return;
        if (Prompt.Confirm(owner, "Удаление", $"Удалить {Describe(items)} в корзину?", "Удалить")) FileOps.Recycle(items);
        else Free(items);
    }

    public static async void MakeFolder(Window owner, ShellPane source)
    {
        string parent = source.DiskPath;
        if (parent.Length == 0) return;
        string? name = Prompt.Ask(owner, "Новая папка", "Имя папки:", "", "Создать", text =>
            text.Length == 0 ? "Введи имя."
            : text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "В имени есть недопустимые символы."
            : Path.Exists(Path.Combine(parent, text)) ? "Такое имя уже занято." : null);
        if (name == null) return;
        try { Directory.CreateDirectory(Path.Combine(parent, name)); }
        catch (UnauthorizedAccessException) { FileOps.NewFolder(parent, name); return; } // спросит права администратора
        catch (IOException e) { MessageBox.Show(owner, e.Message, "emc"); return; }
        await Task.Delay(300); // список узнаёт о папке из уведомления оболочки
        if (SamePath(source.DiskPath, parent)) source.Select(Path.Combine(parent, name));
    }

    /// F3: открыть в области файлов, повторно — закрыть.
    public static async void View(Window owner, Pane pane)
    {
        if (pane.ViewedPath != null) { pane.Up(); return; }
        if (pane.Shell.FocusedPath() is not { } path) return;
        if (Directory.Exists(path)) { pane.Shell.EnterFocused(); return; }
        try { await pane.OpenFile(path, Registry.Viewers); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(owner, e.Message); }
    }

    /// Их «открытие» — это запуск, а не правка.
    static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".com", ".scr", ".msi", ".msix", ".appx", ".cpl", ".dll", ".lnk", ".url" };
    static readonly HashSet<string> Scripts = new(StringComparer.OrdinalIgnoreCase) { ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".reg", ".hta", ".py", ".pyw", ".inf", ".jar" };

    /// F4: встроенный редактор, если для файла он есть, иначе программа, связанная с этим типом.
    public static async void Edit(Window owner, Pane pane, bool external = false)
    {
        if (pane.Editing && !external) return;
        if ((pane.ViewedPath ?? pane.Shell.FocusedPath()) is not { } path || !File.Exists(path)) return;
        try
        {
            if (!external && await pane.OpenFile(path, Registry.Editors)) return;
            OpenExternally(owner, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(owner, e.Message); }
    }

    static void OpenExternally(Window owner, string path)
    {
        string extension = Path.GetExtension(path);
        if (Programs.Contains(extension)) { Warn(owner, "Это программа, а не документ: F4 её не запускает. Запустить можно клавишей Enter."); return; }
        var info = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
        if (info.Verbs.Contains("edit", StringComparer.OrdinalIgnoreCase)) info.Verb = "edit";
        else if (Scripts.Contains(extension)) info = new ProcessStartInfo("notepad.exe") { UseShellExecute = true, ArgumentList = { path } };
        try { Process.Start(info)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1155) // нет связанной программы
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "openas" })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { } // отмена
        catch (System.ComponentModel.Win32Exception e) { Warn(owner, e.Message); }
    }

    static void Warn(Window owner, string text) => MessageBox.Show(owner, text, "emc");

    public static void Terminal(ShellPane source)
    {
        string folder = source.DiskPath is { Length: > 0 } p ? p : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string shell in new[] { "wt.exe", "powershell.exe" })
        {
            try
            {
                var info = new ProcessStartInfo(shell) { UseShellExecute = true, WorkingDirectory = folder };
                if (shell == "wt.exe") { info.ArgumentList.Add("-d"); info.ArgumentList.Add(folder.TrimEnd('\\') + "\\."); }
                Process.Start(info)?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    public static void Mark(Window owner, ShellPane source, bool select)
    {
        string? mask = Prompt.Ask(owner, select ? "Отметить" : "Снять отметку", "Маска файлов:", "*", select ? "Отметить" : "Снять");
        if (!string.IsNullOrEmpty(mask)) source.Mark(name => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(mask, name), select);
    }

    static string Describe(List<nint> items) => items.Count == 1
        ? $"«{Native.NameOf(items[0], Native.SIGDN_NORMALDISPLAY)}»"
        : $"объекты ({items.Count})";

    static bool SamePath(string a, string b) => a.TrimEnd('\\').Equals(b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    static void Free(List<nint> items) { foreach (nint p in items) Marshal.FreeCoTaskMem(p); }
}
