using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Emc.Launcher;

/// Передаёт путь резидентному emc-host.exe и сразу завершается.
static unsafe partial class Program
{
    static int Main()
    {
        string arg = RawArgument();
        if (arg.StartsWith("--")) return Option(arg.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        // Относительный путь имеет смысл только в нашем рабочем каталоге
        if (arg.Length > 0 && !arg.StartsWith("::") && !arg.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string full = Path.GetFullPath(arg);
            if (Path.Exists(full)) arg = full;
        }

        GetProcessTimes(-1, out long created, out _, out _, out _);
        string message = created + "\n" + arg;
        if (Send(message)) return 0;

        string host = Path.Combine(AppContext.BaseDirectory, "emc-host.exe");
        // Через ShellExecute, чтобы резидент не унаследовал наши stdout/stderr и не держал чужой конвейер
        using var process = Process.Start(new ProcessStartInfo(host, "--background") { UseShellExecute = true });
        for (int i = 0; i < 1000; i++)
        {
            if (Send(message)) return 0;
            Thread.Sleep(10);
        }
        return 1;
    }

    const string Help = """
        emc [путь] — открыть окно
        emc --register — открывать папки, диски и Win+E через emc
        emc --unregister — вернуть системный Проводник
        emc --quit — завершить фоновый процесс

        С --quiet регистрация проходит без сообщений (код выхода 0 — успех).
        """;

    static int Option(string[] args)
    {
        bool quiet = args.Contains("--quiet");
        int Say(string text, int code = 0)
        {
            if (!quiet) MessageBoxW(0, text, "emc", code == 0 ? 0x40u : 0x30u); // значок: сведения или предупреждение
            return code;
        }
        try
        {
            switch (args[0])
            {
                case "--register":
                    if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "emc-host.exe"))) return Say("Рядом с emc.exe нет emc-host.exe, регистрировать нечего.", 1);
                    Registration.Install();
                    return Say($"Готово: папки, диски и Win+E теперь открывает emc.\n\nПеред тем как удалить или перенести папку программы, верни Проводник: emc --unregister");
                case "--unregister":
                    Registration.Remove();
                    return Say("Готово: папки, диски и Win+E снова открывает системный Проводник.");
                case "--quit": Send("!quit"); return 0;
                case "--help": return Say(Help);
                default: return Say($"Неизвестный параметр {args[0]}\n\n{Help}", 1);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return Say($"Windows не дала изменить реестр (0x{e.HResult:X8}). Повтори команду; откатить сделанное можно через emc --unregister", 1);
        }
    }

    /// Обычный разбор argv превращает "C:\" в C:" — поэтому берём сырую командную строку.
    static string RawArgument()
    {
        string line = Marshal.PtrToStringUni(GetCommandLineW())!;
        int end = line.StartsWith('"') ? line.IndexOf('"', 1) + 1 : line.IndexOf(' ');
        return end <= 0 ? "" : line[end..].Trim().Trim('"');
    }

    static bool Send(string message)
    {
        string name = $@"\\.\pipe\emc-slop-{Process.GetCurrentProcess().SessionId}{Environment.GetEnvironmentVariable("EMC_INSTANCE")}";
        nint pipe;
        while ((pipe = CreateFileW(name, 0x40000000, 0, 0, 3, 0, 0)) == -1)
            if (Marshal.GetLastPInvokeError() != 231 || !WaitNamedPipeW(name, 2000)) return false; // 231 = ERROR_PIPE_BUSY
        // Без этого Windows не даст фоновому процессу вывести окно на передний план
        if (GetNamedPipeServerProcessId(pipe, out uint pid)) AllowSetForegroundWindow(pid);
        byte[] data = Encoding.UTF8.GetBytes(message);
        bool ok;
        fixed (byte* p = data) ok = WriteFile(pipe, p, data.Length, out _, 0);
        CloseHandle(pipe);
        return ok;
    }

    [LibraryImport("kernel32")] private static partial nint GetCommandLineW();
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string name, uint access, uint share, nint sa, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WaitNamedPipeW(string name, uint timeout);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint pid);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(nint file, byte* data, int length, out int written, nint overlapped);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial int MessageBoxW(nint owner, string text, string title, uint type);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AllowSetForegroundWindow(uint pid);
}
