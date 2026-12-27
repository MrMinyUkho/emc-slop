using System.IO;
using System.Runtime.InteropServices;

namespace Emc.Host;

/// Копирование, перенос и удаление через IFileOperation: системный прогресс, конфликты, UAC, Ctrl+Z.
static class FileOps
{
    const uint AllowUndo = 0x40, NoConfirmation = 0x10, NoConfirmMkdir = 0x200, WantNukeWarning = 0x4000, RenameOnCollision = 0x8;
    const uint ShowElevation = 0x00040000, AddUndoRecord = 0x20000000, RecycleOnDelete = 0x00080000;

    /// newName != null — один объект под новым именем.
    public static void Transfer(List<nint> items, string folder, string? newName, bool move, bool sameFolder) => Run(items, op =>
    {
        op.SetOperationFlags(AllowUndo | NoConfirmMkdir | ShowElevation | AddUndoRecord | (sameFolder && !move && newName == null ? RenameOnCollision : 0));
        Native.SHCreateItemFromParsingName(folder, 0, typeof(IShellItem2).GUID, out object o);
        var target = (IShellItem2)o;
        foreach (var item in Items(items))
            if (move) op.MoveItem(item, target, newName, 0); else op.CopyItem(item, target, newName, 0);
    });

    /// В корзину. Если корзины у диска нет, Windows отдельно предупредит о безвозвратном удалении.
    public static void Recycle(List<nint> items) => Run(items, op =>
    {
        op.SetOperationFlags(AllowUndo | NoConfirmation | WantNukeWarning | ShowElevation | AddUndoRecord | RecycleOnDelete);
        foreach (var item in Items(items)) op.DeleteItem(item, 0);
    });

    public static void NewFolder(string parent, string name) => Run([], op =>
    {
        op.SetOperationFlags(AllowUndo | ShowElevation | AddUndoRecord);
        Native.SHCreateItemFromParsingName(parent, 0, typeof(IShellItem2).GUID, out object o);
        op.NewItem((IShellItem2)o, 0x10, name, null, 0);
    });

    static IEnumerable<IShellItem2> Items(List<nint> pidls)
    {
        foreach (nint pidl in pidls)
            if (Native.SHCreateItemFromIDList(pidl, typeof(IShellItem2).GUID, out object item) == 0) yield return (IShellItem2)item;
    }

    /// Отдельный STA-поток на операцию: окно не замирает. Поток не фоновый, чтобы
    /// выход из программы не оборвал копирование на середине. Забирает владение pidl.
    static void Run(List<nint> pidls, Action<IFileOperation> prepare)
    {
        var thread = new Thread(() =>
        {
            try
            {
                var op = (IFileOperation)new FileOperationClass();
                prepare(op);
                op.PerformOperations();
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // 0x80270000 / 0x800704C7 — отменил пользователь
                if ((uint)e.HResult is not (0x80270000 or 0x800704C7))
                    System.Windows.MessageBox.Show(e.Message, "emc", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            finally { foreach (nint p in pidls) Marshal.FreeCoTaskMem(p); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")] class FileOperationClass { }

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileOperation
{
    void Advise(nint sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    void SetProgressDialog(nint dialog);
    void SetProperties(nint properties);
    void SetOwnerWindow(nint owner);
    void ApplyPropertiesToItem(nint item);
    void ApplyPropertiesToItems(nint items);
    void RenameItem(nint item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
    void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem2 item, IShellItem2 folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
    void MoveItems(nint items, nint folder);
    void CopyItem(IShellItem2 item, IShellItem2 folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
    void CopyItems(nint items, nint folder);
    void DeleteItem(IShellItem2 item, nint sink);
    void DeleteItems(nint items);
    void NewItem(IShellItem2 folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
    void PerformOperations();
    void GetAnyOperationsAborted(out bool aborted);
}
