using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Emc.Launcher;

/// Открытие папок, дисков и Win+E через emc. Только HKCU, без прав администратора, полностью обратимо:
/// то, что стояло до нас, лежит в HKCU\Software\emc-slop и возвращается при снятии.
static partial class Registration
{
    /// С EMC_INSTANCE всё пишется в отдельную ветку: так проверяется логика, не трогая систему.
    static readonly string Root = Environment.GetEnvironmentVariable("EMC_INSTANCE") is { Length: > 0 } instance
        ? $@"Software\emc-slop-sandbox{instance}\" : @"Software\";
    static readonly string Classes = Root + @"Classes\";
    static readonly string WinE = Classes + @"CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";
    static readonly string Run = Root + @"Microsoft\Windows\CurrentVersion\Run";
    static readonly string State = Root + "emc-slop";
    static readonly string[] Types = ["Directory", "Drive"];

    public static void Install()
    {
        string exe = Environment.ProcessPath!;
        using var state = Registry.CurrentUser.CreateSubKey(State);
        foreach (string type in Types)
        {
            using var shell = Registry.CurrentUser.CreateSubKey(Classes + type + @"\shell");
            // При повторной регистрации (папку перенесли) запомненное уже есть
            if (shell.GetValue(null) is string previous && previous != "emc") state.SetValue(type, previous);
            using (var verb = shell.CreateSubKey("emc")) verb.SetValue(null, "Открыть в emc");
            using (var command = shell.CreateSubKey(@"emc\command")) command.SetValue(null, $"\"{exe}\" \"%1\"");
            shell.SetValue(null, "emc");
        }
        using (var command = Registry.CurrentUser.CreateSubKey(WinE))
        {
            if (command.GetValue(null) is string previous && !IsOurs(previous))
            {
                state.SetValue("WinE", previous);
                if (command.GetValue("DelegateExecute") is string handler) state.SetValue("WinE.DelegateExecute", handler);
            }
            command.SetValue(null, $"\"{exe}\"");
            command.SetValue("DelegateExecute", ""); // перекрывает системный обработчик из HKLM
        }
        using (var run = Registry.CurrentUser.CreateSubKey(Run))
            run.SetValue("emc-slop", $"\"{Path.Combine(AppContext.BaseDirectory, "emc-host.exe")}\" --background");
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED: Explorer перечитает связи без перезахода
    }

    public static void Remove()
    {
        using (var state = Registry.CurrentUser.OpenSubKey(State))
        {
            foreach (string type in Types)
            {
                using (var shell = Registry.CurrentUser.OpenSubKey(Classes + type + @"\shell", true))
                {
                    if (shell == null) continue;
                    if (shell.GetValue(null) as string == "emc")
                    {
                        if (state?.GetValue(type) is string previous) shell.SetValue(null, previous);
                        else shell.DeleteValue("", false);
                    }
                    shell.DeleteSubKeyTree("emc", false);
                }
                Prune(Classes + type + @"\shell", 2);
            }
            using (var command = Registry.CurrentUser.OpenSubKey(WinE, true))
            {
                // Если Win+E после нас забрала другая программа, это уже её запись
                if (command?.GetValue(null) is string current && IsOurs(current))
                {
                    command.DeleteValue("", false);
                    command.DeleteValue("DelegateExecute", false);
                    if (state?.GetValue("WinE") is string previous) command.SetValue(null, previous);
                    if (state?.GetValue("WinE.DelegateExecute") is string handler) command.SetValue("DelegateExecute", handler);
                }
            }
            Prune(WinE, 4);
        }
        using (var run = Registry.CurrentUser.OpenSubKey(Run, true)) run?.DeleteValue("emc-slop", false);
        Registry.CurrentUser.DeleteSubKeyTree(State, false);
        SHChangeNotify(0x08000000, 0, 0, 0);
    }

    static bool IsOurs(string command) => command.Trim().Trim('"').EndsWith(@"\emc.exe", StringComparison.OrdinalIgnoreCase);

    /// Убирает за собой пустые ключи: сам ключ и до levels-1 родителей.
    static void Prune(string path, int levels)
    {
        for (; levels > 0; levels--, path = path[..path.LastIndexOf('\\')])
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path))
            {
                if (key == null) continue;
                if (key.SubKeyCount > 0 || key.ValueCount > 0) return;
            }
            Registry.CurrentUser.DeleteSubKey(path, false);
        }
    }

    [LibraryImport("shell32")] private static partial void SHChangeNotify(int e, uint flags, nint a, nint b);
}
