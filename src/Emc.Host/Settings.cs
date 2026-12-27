using System.IO;
using System.Text.Json;

namespace Emc.Host;

/// То, что должно пережить перезапуск: %LOCALAPPDATA%\emc-slop\settings.json.
sealed class Settings
{
    public bool SidebarHidden { get; set; }
    public PanelLayout Left { get => field ??= new(); set; }
    public PanelLayout Right { get => field ??= new(); set; }

    static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "emc-slop" + Environment.GetEnvironmentVariable("EMC_INSTANCE"), "settings.json");
    static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    public static Settings Current { get; } = Load();

    static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Format));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // останется до закрытия программы
    }
}
