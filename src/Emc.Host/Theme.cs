using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Emc.Host;

/// Цвета Fluent (WinUI 3). Кисти лежат в ресурсах приложения, поэтому тема меняется на лету.
static class Theme
{
    public static bool Dark { get; private set; }

    public static void Apply(Application app)
    {
        Refresh(app);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/emc-host;component/Styles.xaml", UriKind.Relative) });
    }

    public static void Refresh(Application app)
    {
        Dark = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        Native.SetPreferredAppMode(Dark ? 2 : 3); // ForceDark / ForceLight: область файлов и системные меню
        Native.RefreshImmersiveColorPolicyState();
        Native.FlushMenuThemes();

        Set("Files", Dark ? 0xFF191919u : 0xFFFFFFFFu);   // непрозрачный фон области файлов
        Set("Solid", Dark ? 0xFF202020u : 0xFFF3F3F3u);   // замена Mica там, где её нет
        Set("Text", Dark ? 0xFFFFFFFFu : 0xE4000000u);
        Set("Muted", Dark ? 0xC5FFFFFFu : 0x9E000000u);
        Set("Hint", Dark ? 0x87FFFFFFu : 0x72000000u);
        Set("Line", Dark ? 0x15FFFFFFu : 0x14000000u);
        Set("Control", Dark ? 0x0FFFFFFFu : 0xB3FFFFFFu);
        Set("ControlHover", Dark ? 0x15FFFFFFu : 0x80F9F9F9u);
        Set("ControlEdit", Dark ? 0xB31E1E1Eu : 0xFFFFFFFFu);
        Set("Hover", Dark ? 0x0FFFFFFFu : 0x0A000000u);
        Set("Pressed", Dark ? 0x0AFFFFFFu : 0x06000000u);
        Set("Track", Dark ? 0x30FFFFFFu : 0x24000000u);
        Set("Menu", Dark ? 0xFF2C2C2Cu : 0xFFF9F9F9u);
        Set("MenuLine", Dark ? 0x33000000u : 0x0F000000u);
        Set("Code", Dark ? 0xFFD4D4D4u : 0xFF000000u);  // цвета Dark+ / Light+ из VS Code
        Set("CodeGutter", Dark ? 0xFF858585u : 0xFF237893u);
        Set("CodeSelection", Dark ? 0xFF264F78u : 0xFFADD6FFu);
        Set("Error", Dark ? 0xFFFF99A4u : 0xFFC42B1Cu);
        app.Resources["Accent"] = Frozen(Accent());

        void Set(string key, uint argb) => app.Resources[key] = Frozen(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
    }

    /// Акцент с тем же оттенком, что берёт WinUI: светлее в тёмной теме, темнее в светлой.
    static Color Accent()
    {
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) is byte[] { Length: >= 32 } p)
        {
            int i = (Dark ? 1 : 4) * 4;
            return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
        }
        return SystemParameters.WindowGlassColor;
    }

    static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
