using System.Globalization;
using System.Runtime.InteropServices;

namespace Emc.Host;

/// Вид одной панели, общий для всех её папок. Хранится в settings.json.
sealed class PanelLayout
{
    public uint Mode { get; set; } = 4; // FVM_DETAILS
    public int IconSize { get; set; } = 16;
    public string? Group { get; set; }
    public bool GroupDescending { get; set; }
    /// null — пользователь не менял: у папки остаются её собственные колонки и порядок.
    public List<LayoutColumn>? Columns { get; set; }
    public List<LayoutSort>? Sort { get; set; }
}

/// Key — «GUID номер», как свойства называет Windows; ширина в единицах 96 DPI.
sealed record LayoutColumn(string Key, int Width);
sealed record LayoutSort(string Key, bool Descending);

/// Снимок вида из живого представления Explorer. Сравнивая два снимка, узнаём, что поменял пользователь:
/// он может делать это и нашими кнопками, и заголовком таблицы, и контекстным меню.
sealed record ViewState(uint Mode, int IconSize, string? Group, bool GroupDescending, List<LayoutColumn> Columns, List<LayoutSort> Sort)
{
    const uint CM_ENUM_VISIBLE = 2, CM_MASK_WIDTH = 1;
    static readonly PROPERTYKEY NoGroup = new("00000000-0000-0000-0000-000000000000", 0);

    public static ViewState Read(IFolderView2 view, double scale)
    {
        view.GetViewModeAndIconSize(out uint mode, out int icon);
        view.GetGroupBy(out var group, out bool ascending);
        bool grouped = group.Id != Guid.Empty;

        var columns = new List<LayoutColumn>();
        if (view is IColumnManager manager && manager.GetColumnCount(CM_ENUM_VISIBLE, out int count) == 0 && count > 0)
        {
            var keys = new PROPERTYKEY[count];
            if (manager.GetColumns(CM_ENUM_VISIBLE, keys, count) == 0)
                foreach (var key in keys)
                {
                    var info = CM_COLUMNINFO.For(CM_MASK_WIDTH);
                    int width = manager.GetColumnInfo(key, ref info) == 0 ? (int)Math.Round(info.Width / scale) : 0;
                    columns.Add(new(Format(key), width));
                }
        }

        view.GetSortColumnCount(out int sorts);
        var order = new SORTCOLUMN[Math.Max(sorts, 0)];
        if (order.Length > 0) view.GetSortColumns(order, order.Length);
        return new(mode, icon, grouped ? Format(group) : null, grouped && !ascending, columns,
            [.. order.Select(s => new LayoutSort(Format(s.Key), s.Direction < 0))]);
    }

    /// Колонки и порядок ставятся только обычным папкам: у «Этого компьютера» и корзины они свои.
    public static void Apply(PanelLayout layout, IFolderView2 view, bool diskFolder, double scale)
    {
        view.SetViewModeAndIconSize(Math.Clamp(layout.Mode, 1, 8), Math.Clamp(layout.IconSize, 16, 256));
        view.SetGroupBy(Parse(layout.Group) ?? NoGroup, !layout.GroupDescending);
        if (!diskFolder) return;
        if (layout.Columns is { Count: > 0 } columns && view is IColumnManager manager)
        {
            var known = columns.Select(c => (Key: Parse(c.Key), c.Width)).Where(c => c.Key != null).ToList();
            if (known.Count > 0 && manager.SetColumns([.. known.Select(c => c.Key!.Value)], known.Count) == 0)
                foreach (var (key, width) in known)
                {
                    if (width <= 0) continue;
                    var info = CM_COLUMNINFO.For(CM_MASK_WIDTH);
                    info.Width = (uint)Math.Round(Math.Min(width, 4000) * scale);
                    manager.SetColumnInfo(key!.Value, info);
                }
        }
        if (layout.Sort is { Count: > 0 } sort)
        {
            var order = sort.Select(s => (Key: Parse(s.Key), s.Descending)).Where(s => s.Key != null)
                .Select(s => new SORTCOLUMN { Key = s.Key!.Value, Direction = s.Descending ? -1 : 1 }).ToArray();
            if (order.Length > 0) view.SetSortColumns(order, order.Length);
        }
    }

    /// Переносит в layout только отличия от before; true — что-то поменялось.
    public bool Store(PanelLayout layout, ViewState before, bool diskFolder)
    {
        bool changed = false;
        if ((Mode, IconSize) != (before.Mode, before.IconSize)) { (layout.Mode, layout.IconSize) = (Mode, IconSize); changed = true; }
        if ((Group, GroupDescending) != (before.Group, before.GroupDescending)) { (layout.Group, layout.GroupDescending) = (Group, GroupDescending); changed = true; }
        if (!diskFolder) return changed;
        if (!Columns.SequenceEqual(before.Columns)) { layout.Columns = Columns; changed = true; }
        if (!Sort.SequenceEqual(before.Sort)) { layout.Sort = Sort; changed = true; }
        return changed;
    }

    public static string Format(PROPERTYKEY key) => $"{key.Id} {key.Pid}";

    static PROPERTYKEY? Parse(string? text) =>
        text?.Split(' ') is [var id, var pid] && Guid.TryParse(id, out var guid) && uint.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out uint number)
            ? new PROPERTYKEY { Id = guid, Pid = number } : null;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)] struct SORTCOLUMN { public PROPERTYKEY Key; public int Direction; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct CM_COLUMNINFO
{
    public int Size; public uint Mask, State, Width, DefaultWidth, IdealWidth;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Name;
    public static CM_COLUMNINFO For(uint mask) => new() { Size = Marshal.SizeOf<CM_COLUMNINFO>(), Mask = mask, Name = "" };
}

[ComImport, Guid("d8ec27bb-3f3b-4042-b10a-4acfd924d453"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IColumnManager
{
    [PreserveSig] int SetColumnInfo(in PROPERTYKEY key, in CM_COLUMNINFO info);
    [PreserveSig] int GetColumnInfo(in PROPERTYKEY key, ref CM_COLUMNINFO info);
    [PreserveSig] int GetColumnCount(uint flags, out int count);
    [PreserveSig] int GetColumns(uint flags, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] PROPERTYKEY[] keys, int count);
    [PreserveSig] int SetColumns([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] PROPERTYKEY[] keys, int count);
}
