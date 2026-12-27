using System.Runtime.InteropServices;
using System.Text;

namespace Emc.Host;

[StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
[StructLayout(LayoutKind.Sequential)] struct FOLDERSETTINGS { public uint ViewMode, Flags; }
[StructLayout(LayoutKind.Sequential, Pack = 4)] struct PROPERTYKEY(string id, uint pid) { public Guid Id = new(id); public uint Pid = pid; }
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct SHFILEINFO
{
    public nint Icon; public int IconIndex; public uint Attributes;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
}

static class Native
{
    public const uint SIGDN_NORMALDISPLAY = 0, SIGDN_FILESYSPATH = 0x80058000, SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000, SIGDN_DESKTOPABSOLUTEEDITING = 0x8004c000;
    public const uint SFGAO_FOLDER = 0x20000000, SFGAO_STREAM = 0x00400000;

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    public static extern int SHParseDisplayName(string name, nint ctx, out nint pidl, uint attrIn, out uint attrOut);
    [DllImport("shell32")] public static extern int SHGetNameFromIDList(nint pidl, uint sigdn, out nint name);
    [DllImport("shell32")] public static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object o, out nint pidl);
    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(string name, nint ctx, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    public static extern nint SHGetFileInfoW(nint pidl, uint attributes, ref SHFILEINFO info, int size, uint flags);
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    public static extern nint SHGetFileInfoW(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);
    [DllImport("shell32")] public static extern nint ILCombine(nint a, nint b);
    [DllImport("shell32")] public static extern nint ILClone(nint a);
    [DllImport("shell32")] public static extern nint ILFindLastID(nint a);
    [DllImport("shell32")] public static extern bool ILRemoveLastID(nint a);
    [DllImport("shell32")] public static extern int SHCreateItemFromIDList(nint pidl, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    [DllImport("user32")] public static extern nint SendMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32")] public static extern short GetKeyState(int key);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowExW(uint ex, string cls, string? name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32")] public static extern bool DestroyWindow(nint h);
    [DllImport("user32")] public static extern bool DestroyIcon(nint h);
    [DllImport("user32")] public static extern bool GetClientRect(nint h, out RECT r);
    [DllImport("user32")] public static extern bool IsChild(nint parent, nint child);
    [DllImport("user32")] public static extern nint GetFocus();
    [DllImport("user32")] public static extern nint SetFocus(nint h);
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint h, StringBuilder s, int max);
    [DllImport("user32")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int z, uint flags);
    [DllImport("user32")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32")] public static extern uint GetDpiForWindow(nint h);

    [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(nint h, int attr, in int value, int size);
    [DllImport("dwmapi")] public static extern int DwmFlush();
    // Недокументированные, но стабильные с Windows 10 1903 точки входа тёмной темы
    [DllImport("uxtheme", EntryPoint = "#135")] public static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme", EntryPoint = "#104")] public static extern void RefreshImmersiveColorPolicyState();
    [DllImport("uxtheme", EntryPoint = "#136")] public static extern void FlushMenuThemes();

    public static string NameOf(nint pidl, uint sigdn)
    {
        if (SHGetNameFromIDList(pidl, sigdn, out nint p) != 0) return "";
        string s = Marshal.PtrToStringUni(p) ?? "";
        Marshal.FreeCoTaskMem(p);
        return s;
    }

    /// Путь на диске, а для виртуальных папок — запасной вариант имени.
    public static string PathOf(nint pidl, uint fallback) =>
        NameOf(pidl, SIGDN_FILESYSPATH) is { Length: > 0 } path ? path : NameOf(pidl, fallback);

    public static string ClassOf(nint h)
    {
        var s = new StringBuilder(64);
        GetClassNameW(h, s, 64);
        return s.ToString();
    }
}

[ComImport, Guid("71f96385-ddd6-48d3-a0c1-ae06e8b055fb")] class ExplorerBrowserClass { }

[ComImport, Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IExplorerBrowser
{
    void Initialize(nint parent, in RECT rect, in FOLDERSETTINGS settings);
    void Destroy();
    void SetRect(nint hdwp, RECT rect);
    void SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string name);
    void SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
    void SetFolderSettings(in FOLDERSETTINGS settings);
    void Advise(IExplorerBrowserEvents events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    [PreserveSig] int BrowseToIDList(nint pidl, uint flags);
    [PreserveSig] int BrowseToObject([MarshalAs(UnmanagedType.IUnknown)] object o, uint flags);
    void FillFromObject([MarshalAs(UnmanagedType.IUnknown)] object o, uint flags);
    void RemoveAll();
    [PreserveSig] int GetCurrentView(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object view);
}

[ComImport, Guid("361bbdc7-e6ee-4e13-be58-58e2240c810f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IExplorerBrowserEvents
{
    [PreserveSig] int OnNavigationPending(nint pidl);
    [PreserveSig] int OnViewCreated(nint view);
    [PreserveSig] int OnNavigationComplete(nint pidl);
    [PreserveSig] int OnNavigationFailed(nint pidl);
}

[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellView
{
    void GetWindow(out nint h);
    void ContextSensitiveHelp(bool enter);
    [PreserveSig] int TranslateAccelerator(ref System.Windows.Interop.MSG msg);
    void EnableModeless(bool enable);
    [PreserveSig] int UIActivate(uint state);
    [PreserveSig] int Refresh();
    void CreateViewWindow(nint previous, nint settings, nint browser, nint rect, out nint hwnd);
    void DestroyViewWindow();
    void GetCurrentInfo(out FOLDERSETTINGS settings);
    void AddPropertySheetPages(uint reserved, nint add, nint param);
    void SaveViewState();
    [PreserveSig] int SelectItem(nint child, uint flags);
}

[ComImport, Guid("1af3a467-214f-4298-908e-06b03e0b39f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFolderView2
{
    void GetCurrentViewMode(out uint mode);
    void SetCurrentViewMode(uint mode);
    void GetFolder(in Guid iid, out nint folder);
    [PreserveSig] int Item(int index, out nint pidl);
    [PreserveSig] int ItemCount(uint flags, out int count);
    void Items(uint flags, in Guid iid, out nint items);
    void GetSelectionMarkedItem(out int item);
    [PreserveSig] int GetFocusedItem(out int item);
    void GetItemPosition(nint pidl, out long point);
    void GetSpacing(out long point);
    void GetDefaultSpacing(out long point);
    [PreserveSig] int GetAutoArrange();
    [PreserveSig] int SelectItem(int item, uint flags);
    void SelectAndPositionItems(uint count, nint pidls, nint points, uint flags);
    [PreserveSig] int SetGroupBy(in PROPERTYKEY key, [MarshalAs(UnmanagedType.Bool)] bool ascending);
    void GetGroupBy(out PROPERTYKEY key, [MarshalAs(UnmanagedType.Bool)] out bool ascending);
    void SetViewProperty(nint pidl, nint key, nint value);
    void GetViewProperty(nint pidl, nint key, nint value);
    void SetTileViewProperties(nint pidl, nint list);
    void SetExtendedTileViewProperties(nint pidl, nint list);
    void SetText(int type, nint text);
    void SetCurrentFolderFlags(uint mask, uint flags);
    void GetCurrentFolderFlags(out uint flags);
    void GetSortColumnCount(out int count);
    [PreserveSig] int SetSortColumns([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] SORTCOLUMN[] columns, int count);
    [PreserveSig] int GetSortColumns([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] SORTCOLUMN[] columns, int count);
    void GetItem(int item, in Guid iid, out nint v);
    void GetVisibleItem(int start, bool previous, out int item);
    void GetSelectedItem(int start, out int item);
    [PreserveSig] int GetSelection(bool noneImpliesFolder, out IShellItemArray? items);
    [PreserveSig] int GetSelectionState(nint pidl, out uint flags);
    void InvokeVerbOnSelection(nint verb);
    [PreserveSig] int SetViewModeAndIconSize(uint mode, int size);
    void GetViewModeAndIconSize(out uint mode, out int size);
    void SetGroupSubsetCount(uint count);
    void GetGroupSubsetCount(out uint count);
    void SetRedraw(bool on);
    void IsMoveInSameFolder();
    [PreserveSig] int DoRename();
}

[ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItemArray
{
    void BindToHandler(nint bc, in Guid bhid, in Guid iid, out nint v);
    void GetPropertyStore(int flags, in Guid iid, out nint v);
    void GetPropertyDescriptionList(nint key, in Guid iid, out nint v);
    void GetAttributes(int flags, uint mask, out uint attributes);
    void GetCount(out int count);
    void GetItemAt(int index, out IShellItem2 item);
}

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem2
{
    void BindToHandler(nint bc, in Guid bhid, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object v);
    void GetParent(out nint parent);
    void GetDisplayName(uint sigdn, out nint name);
    [PreserveSig] int GetAttributes(uint mask, out uint attributes);
    void Compare(nint other, uint hint, out int order);
    void GetPropertyStore(int flags, in Guid iid, out nint v);
    void GetPropertyStoreWithCreateObject(int flags, nint create, in Guid iid, out nint v);
    void GetPropertyStoreForKeys(nint keys, uint count, int flags, in Guid iid, out nint v);
    void Update(nint bc);
    void GetProperty(in PROPERTYKEY key, nint value);
    void GetCLSID(in PROPERTYKEY key, out Guid value);
    void GetFileTime(in PROPERTYKEY key, out long value);
    void GetInt32(in PROPERTYKEY key, out int value);
    void GetString(in PROPERTYKEY key, out nint value);
    void GetUInt32(in PROPERTYKEY key, out uint value);
    void GetUInt64(in PROPERTYKEY key, out ulong value);
    [PreserveSig] int GetBool(in PROPERTYKEY key, out int value);
}

[ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEnumShellItems
{
    [PreserveSig] int Next(uint count, out IShellItem2? item, out uint fetched);
}

[ComImport, Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IObjectWithSite
{
    void SetSite([MarshalAs(UnmanagedType.IUnknown)] object? site);
    void GetSite(in Guid iid, out nint site);
}

[ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IServiceProviderCom
{
    [PreserveSig] int QueryService(in Guid service, in Guid iid, out nint v);
}

[ComImport, Guid("000214F1-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICommDlgBrowser
{
    [PreserveSig] int OnDefaultCommand(nint view);
    [PreserveSig] int OnStateChange(nint view, uint change);
    [PreserveSig] int IncludeObject(nint view, nint pidl);
}
