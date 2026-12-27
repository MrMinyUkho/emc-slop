using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Emc.Host;

sealed class App : Application
{
    /// EMC_INSTANCE изолирует тестовый экземпляр от рабочего.
    static readonly string Session = Process.GetCurrentProcess().SessionId + Environment.GetEnvironmentVariable("EMC_INSTANCE");
    static readonly bool Perf = Environment.GetEnvironmentVariable("EMC_PERF") == "1";
    /// EMC_HIDDEN=1: окна открываются под остальными и не забирают фокус (для автотестов).
    public static readonly bool Hidden = Environment.GetEnvironmentVariable("EMC_HIDDEN") == "1";
    MainWindow? _spare;
    DispatcherTimer? _themeDelay;
    volatile bool _quitting;
    volatile string? _reopen; // папку попросили открыть, когда мы уже завершались

    [STAThread]
    static void Main()
    {
        var mutex = new Mutex(true, $"emc-slop-host-{Session}", out bool first);
        // Прежний процесс мог получить «завершиться» и ещё закрывается: тогда ждём и занимаем его место
        try { if (!first && !mutex.WaitOne(5000)) return; }
        catch (AbandonedMutexException) { } // он упал, место свободно
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Apply(app);
        app.Startup += (_, _) =>
        {
            app.EnsureSpare();
            new Thread(app.Listen) { IsBackground = true }.Start();
        };
        app.SessionEnding += (_, e) =>
        {
            foreach (var window in app.Windows.OfType<MainWindow>()) window.Remember();
            e.Cancel = app.Windows.OfType<MainWindow>().Any(w => w.HasUnsaved); // Windows покажет, что держит выход
        };
        app.Run();
        if (app._reopen is not { } path || path == "!quit") return;
        mutex.ReleaseMutex();
        mutex.Dispose();
        Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "emc.exe"), $"\"{path}\"") { UseShellExecute = true });
    }

    void EnsureSpare()
    {
        if (_spare != null) return;
        var window = new MainWindow();
        window.Prewarm();
        _spare = window;
    }

    public void OpenWindow(string path)
    {
        EnsureSpare();
        var window = _spare!;
        _spare = null;
        window.Open(path);
        // Следующее окно готовим, когда пользователь уже смотрит на это
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { timer.Stop(); EnsureSpare(); };
        timer.Start();
    }

    /// Windows шлёт уведомление каждому окну и по нескольку раз — собираем в одно.
    public void ThemeMayHaveChanged()
    {
        _themeDelay ??= CreateThemeTimer();
        _themeDelay.Stop();
        _themeDelay.Start();
    }

    DispatcherTimer CreateThemeTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            bool before = Theme.Dark;
            Theme.Refresh(this);
            if (Theme.Dark != before) Retheme();
        };
        return timer;
    }

    void Retheme()
    {
        foreach (var window in Windows.OfType<MainWindow>().ToList()) window.Retheme();
    }

    public bool TryKeep(MainWindow window)
    {
        if (_spare != null) return false;
        _spare = window;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, window.Recycle);
        return true;
    }

    /// Окно закрылось насовсем; закрыть могут и заготовленное, скрытое.
    public void Forget(MainWindow window)
    {
        if (_spare == window) _spare = null;
    }

    void Listen()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream($"emc-slop-{Session}", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                string message = reader.ReadToEnd();
                // Диспетчер завершающегося приложения новое уже не выполнит
                if (_quitting) _reopen = message[(message.IndexOf('\n') + 1)..];
                else Dispatcher.BeginInvoke(DispatcherPriority.Send, () => Handle(message));
            }
            catch (IOException) { Thread.Sleep(50); }
        }
    }

    void Handle(string message)
    {
        if (message == "!quit")
        {
            var windows = Windows.OfType<MainWindow>().ToList();
            foreach (var window in windows) window.Remember();
            if (!windows.All(w => w.TryCloseFiles())) return;
            _quitting = true;
            Shutdown();
            return;
        }
        int split = message.IndexOf('\n');
        if (split < 0) return;
        if (_quitting) { _reopen = message[(split + 1)..]; return; }
        if (!Perf) { OpenWindow(message[(split + 1)..]); return; }

        // Все отметки — от создания процесса emc.exe
        long start = long.Parse(message[..split]);
        double Elapsed() => (DateTime.UtcNow.ToFileTimeUtc() - start) / 10000.0;
        double received = Elapsed();
        OpenWindow(message[(split + 1)..]);
        double shown = Elapsed();
        EventHandler? rendered = null;
        rendered = (_, _) =>
        {
            CompositionTarget.Rendering -= rendered;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                Native.DwmFlush();
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "emc-perf.log"), $"received {received:0} ms, shown {shown:0} ms, on screen {Elapsed():0} ms\n");
            });
        };
        CompositionTarget.Rendering += rendered;
    }
}
