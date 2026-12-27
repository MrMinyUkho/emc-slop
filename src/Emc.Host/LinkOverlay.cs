using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Emc.Host;

/// Твик «убрать стрелки с ярлыков» (Shell Icons\29) подставляет пустую иконку, у которой нет альфа-канала,
/// и в крупных значках она рисуется чёрным квадратом. Меняем её на прозрачную в списках иконок
/// нашего процесса; ни реестр, ни другие программы это не затрагивает.
static class LinkOverlay
{
    /// Вызывать, когда оболочка уже загрузила свои наложения: до этого номер картинки другой.
    public static void Fix()
    {
        if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons", "29", null) == null) return;
        int overlay = SHGetIconOverlayIndexW(null, 0x0FFFFFFE); // IDO_SHGIOI_LINK
        if (overlay <= 0) return;
        for (int size = 0; size <= 4; size++) // SHIL_LARGE … SHIL_JUMBO
        {
            if (SHGetImageList(size, typeof(IImageList).GUID, out var list) != 0) continue;
            if (list.GetOverlayImage(overlay, out int image) != 0 || image < 0 || list.GetIconSize(out int w, out int h) != 0) continue;
            nint icon = Transparent(w, h);
            list.ReplaceIcon(image, icon, out _);
            Native.DestroyIcon(icon);
        }
    }

    /// Полностью нулевую альфу Windows считает её отсутствием, поэтому берём 1/255 — на глаз это прозрачность.
    static nint Transparent(int w, int h)
    {
        byte[] mask = new byte[(w + 15) / 16 * 2 * h], color = new byte[w * h * 4];
        Array.Fill(mask, (byte)0xFF);
        for (int i = 3; i < color.Length; i += 4) color[i] = 1;
        return CreateIcon(0, w, h, 1, 32, mask, color);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHGetIconOverlayIndexW(string? path, int index);
    [DllImport("shell32", EntryPoint = "#727")] static extern int SHGetImageList(int size, in Guid iid, out IImageList list);
    [DllImport("user32")] static extern nint CreateIcon(nint inst, int w, int h, byte planes, byte bits, byte[] and, byte[] xor);

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        void Add(); // неиспользуемые методы держат порядок таблицы
        [PreserveSig] int ReplaceIcon(int i, nint icon, out int index);
        void SetOverlayImage(); void Replace(); void AddMasked(); void Draw(); void Remove(); void GetIcon();
        void GetImageInfo(); void Copy(); void Merge(); void Clone(); void GetImageRect();
        [PreserveSig] int GetIconSize(out int w, out int h);
        void SetIconSize(); void GetImageCount(); void SetImageCount(); void SetBkColor(); void GetBkColor();
        void BeginDrag(); void EndDrag(); void DragEnter(); void DragLeave(); void DragMove(); void DragShowNolock();
        void SetDragCursorImage(); void GetDragImage(); void GetItemFlags();
        [PreserveSig] int GetOverlayImage(int overlay, out int image);
    }
}
