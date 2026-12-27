using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Emc.Host;

/// Generic — обычная жёлтая папка, которую по иконке не узнать.
record Place(string Name, string Path, ImageSource? Icon, bool Generic);
record Drive(string Letter, string Label, long Free, long Total);

static class Places
{
    static readonly PROPERTYKEY IsPinned = new("30C8EEF4-A832-41E2-AB32-E3C3CA28FD29", 2);

    /// Закреплённые папки быстрого доступа, как в Explorer. Вызывать из STA.
    public static List<Place> QuickAccess()
    {
        var result = new List<Place>();
        int generic = GenericFolderIcon();
        try
        {
            Native.SHCreateItemFromParsingName("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}", 0, typeof(IShellItem2).GUID, out object root);
            ((IShellItem2)root).BindToHandler(0, new Guid("94f60519-2850-4924-aa5a-d15e84868039"), typeof(IEnumShellItems).GUID, out object e);
            var items = (IEnumShellItems)e;
            while (items.Next(1, out var item, out uint n) == 0 && n == 1 && item != null)
            {
                item.GetAttributes(Native.SFGAO_FOLDER, out uint attributes);
                if ((attributes & Native.SFGAO_FOLDER) == 0 || item.GetBool(IsPinned, out int pinned) != 0 || pinned == 0) continue;
                if (Native.SHGetIDListFromObject(item, out nint pidl) != 0) continue;
                var (icon, index) = Icon(pidl);
                result.Add(new Place(Native.NameOf(pidl, Native.SIGDN_NORMALDISPLAY),
                    Native.PathOf(pidl, Native.SIGDN_DESKTOPABSOLUTEPARSING), icon, index == generic));
                Marshal.FreeCoTaskMem(pidl);
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException) { }
        return result;
    }

    /// Может ждать сетевые диски — вызывать в фоне.
    public static List<Drive> Drives()
    {
        var result = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady) result.Add(new Drive(d.Name[..2], d.VolumeLabel, d.AvailableFreeSpace, d.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    static int GenericFolderIcon()
    {
        var info = new SHFILEINFO();
        Native.SHGetFileInfoW("folder", 0x10, ref info, Marshal.SizeOf<SHFILEINFO>(), 0x4000 | 0x10); // SYSICONINDEX | USEFILEATTRIBUTES
        return info.IconIndex;
    }

    static (ImageSource?, int) Icon(nint pidl)
    {
        var info = new SHFILEINFO();
        Native.SHGetFileInfoW(pidl, 0, ref info, Marshal.SizeOf<SHFILEINFO>(), 0x8 | 0x100 | 0x4000); // PIDL | ICON | SYSICONINDEX
        if (info.Icon == 0) return (null, -1);
        var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        image.Freeze();
        Native.DestroyIcon(info.Icon);
        return (image, info.IconIndex);
    }
}
