using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Emc.Host;

/// Настоящая файловая область Explorer (IExplorerBrowser) внутри WPF.
sealed class ShellPane(PanelLayout layout) : HwndHost, IExplorerBrowserEvents, IServiceProviderCom, ICommDlgBrowser
{
    const uint EBO_NOBORDER = 0x40, EBO_NOPERSISTVIEWSTATE = 0x80;
    const uint SBSP_ABSOLUTE = 0, SBSP_BACK = 0x4000, SBSP_FORWARD = 0x8000;
    const uint FolderFlags = 0x1 | 0x8 | 0x01000000; // FWF_AUTOARRANGE | FWF_SHOWSELALWAYS | FWF_NOHEADERINALLVIEWS

    IExplorerBrowser? _browser;
    nint _hwnd, _current;
    uint _cookie;
    string _filter = "";
    string? _selectAfter;
    ViewState? _applied; // каким вид был, когда мы его поставили
    bool _onDisk;

    public PanelLayout View => layout;
    public event Action? Navigated;
    public event Action? NavigationFailed;
    public string PathText => _current == 0 ? "" : Native.PathOf(_current, Native.SIGDN_DESKTOPABSOLUTEEDITING);
    /// Пусто для виртуальных папок.
    public string DiskPath => _current == 0 ? "" : Native.NameOf(_current, Native.SIGDN_FILESYSPATH);
    public string FolderName => _current == 0 ? "" : Native.NameOf(_current, Native.SIGDN_NORMALDISPLAY);

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
        _hwnd = Native.CreateWindowExW(0, "static", null, WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, 100, 100, parent.Handle, 0, 0, 0);
        CreateBrowser();
        return new HandleRef(this, _hwnd);
    }

    void CreateBrowser()
    {
        Native.GetClientRect(_hwnd, out RECT client);
        _browser = (IExplorerBrowser)new ExplorerBrowserClass();
        ((IObjectWithSite)_browser).SetSite(this);
        _browser.SetOptions(EBO_NOBORDER | EBO_NOPERSISTVIEWSTATE);
        _browser.Initialize(_hwnd, client, new FOLDERSETTINGS { ViewMode = layout.Mode, Flags = FolderFlags });
        _browser.Advise(this, out _cookie);
    }

    void DestroyBrowser()
    {
        if (_browser == null) return;
        _browser.Unadvise(_cookie);
        ((IObjectWithSite)_browser).SetSite(null);
        _browser.Destroy();
        Marshal.ReleaseComObject(_browser);
        _browser = null;
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyBrowser();
        Native.DestroyWindow(_hwnd);
        Marshal.FreeCoTaskMem(_current);
        _current = 0;
    }

    protected override void OnWindowPositionChanged(Rect r)
    {
        base.OnWindowPositionChanged(r);
        if (_browser != null && Native.GetClientRect(_hwnd, out RECT client)) _browser.SetRect(0, client);
    }

    // ── Навигация ────────────────────────────────────────────────
    public bool Navigate(string text)
    {
        text = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (text.Length == 2 && text[1] == ':') text += "\\";
        if (System.IO.File.Exists(text) && !text.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            text = System.IO.Path.GetDirectoryName(text)!;
        if (text.Length == 0 || Native.SHParseDisplayName(text, 0, out nint pidl, 0, out _) != 0) return false;
        bool ok = Navigate(pidl);
        Marshal.FreeCoTaskMem(pidl);
        return ok;
    }

    public bool Navigate(nint pidl) => _browser?.BrowseToIDList(pidl, SBSP_ABSOLUTE) >= 0;
    const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    /// Список дисков — верх иерархии.
    public bool CanGoUp => _current != 0 && Native.NameOf(_current, Native.SIGDN_DESKTOPABSOLUTEPARSING) != ThisPC;

    /// cd .. — по пути на диске, а не по пространству имён оболочки (там родитель «Загрузок» — не профиль).
    /// Курсор остаётся на папке, из которой вышли.
    public void Up()
    {
        if (!CanGoUp) return;
        string path = DiskPath;
        _selectAfter = path.Length > 0 ? path : null;
        if (path.Length > 0)
        {
            string? parent = System.IO.Path.GetDirectoryName(path.TrimEnd('\\'));
            if (path.TrimEnd('\\').EndsWith(':')) { Navigate(ThisPC); return; }
            if (parent != null && Navigate(parent)) return;
        }
        nint up = Native.ILClone(_current); // сеть, телефон, архив и прочее без обычного пути
        bool ok = Native.ILRemoveLastID(up) && Marshal.ReadInt16(up) != 0 && Navigate(up);
        Marshal.FreeCoTaskMem(up);
        if (!ok) Navigate(ThisPC);
    }
    public void Back() => _browser?.BrowseToIDList(0, SBSP_BACK);
    public void Forward() => _browser?.BrowseToIDList(0, SBSP_FORWARD);

    // ── Отображение ──────────────────────────────────────────────
    T? CurrentView<T>() where T : class =>
        _browser != null && _browser.GetCurrentView(typeof(T).GUID, out object v) == 0 ? (T)v : null;

    public void SetView(uint mode, int iconSize)
    {
        CurrentView<IFolderView2>()?.SetViewModeAndIconSize(mode, iconSize);
        Remember();
    }

    public void SetGroup(PROPERTYKEY key)
    {
        CurrentView<IFolderView2>()?.SetGroupBy(key, true);
        Remember();
    }

    double Scale => Native.GetDpiForWindow(_hwnd) / 96.0;

    void ApplyLayout(IFolderView2 view)
    {
        _onDisk = DiskPath is { Length: > 0 } path && System.IO.Directory.Exists(path);
        _browser!.SetFolderSettings(new FOLDERSETTINGS { ViewMode = layout.Mode, Flags = FolderFlags });
        ViewState.Apply(layout, view, _onDisk, Scale);
        _applied = ViewState.Read(view, Scale);
    }

    /// Запоминает то, что пользователь поменял в виде этой папки. Вызывается, когда вид вот-вот исчезнет или окно теряет фокус.
    public void Remember()
    {
        if (_applied == null || CurrentView<IFolderView2>() is not { } view) return;
        try
        {
            var now = ViewState.Read(view, Scale);
            if (now.Store(layout, _applied, _onDisk)) Settings.Current.Save();
            _applied = now;
        }
        catch (COMException) { } // представление уже разбирается
    }

    public void SetFilter(string filter)
    {
        if (filter == _filter) return;
        _filter = filter;
        CurrentView<IShellView>()?.Refresh();
    }

    // ── Выделение ────────────────────────────────────────────────
    const uint SVSI_SELECT = 1, SVSI_DESELECTOTHERS = 4, SVSI_ENSUREVISIBLE = 8, SVSI_FOCUSED = 0x10;

    public void Refresh() => CurrentView<IShellView>()?.Refresh();
    public void Rename() => CurrentView<IFolderView2>()?.DoRename();

    public void Select(string path)
    {
        if (Native.SHParseDisplayName(path, 0, out nint pidl, 0, out _) != 0) return;
        CurrentView<IShellView>()?.SelectItem(Native.ILFindLastID(pidl), SVSI_SELECT | SVSI_DESELECTOTHERS | SVSI_ENSUREVISIBLE | SVSI_FOCUSED);
        Marshal.FreeCoTaskMem(pidl);
    }

    /// Запасной путь: у папок вроде профиля внутренний идентификатор не совпадает с тем, что даёт разбор пути.
    void SelectByPath(string path)
    {
        if (CurrentView<IFolderView2>() is not { } view) return;
        view.ItemCount(2, out int total);
        for (int i = 0; i < total; i++)
        {
            nint pidl = PidlAt(view, i);
            bool match = Native.NameOf(pidl, Native.SIGDN_FILESYSPATH).Equals(path, StringComparison.OrdinalIgnoreCase);
            Marshal.FreeCoTaskMem(pidl);
            if (!match) continue;
            view.SelectItem(i, SVSI_SELECT | SVSI_DESELECTOTHERS | SVSI_ENSUREVISIBLE | SVSI_FOCUSED);
            return;
        }
    }

    nint PidlAt(IFolderView2 view, int index)
    {
        if (view.Item(index, out nint child) != 0) return 0;
        nint full = Native.ILCombine(_current, child);
        Marshal.FreeCoTaskMem(child);
        return full;
    }

    static int Focused(IFolderView2 view) => view.GetFocusedItem(out int i) == 0 && i >= 0 ? i : 0;

    /// Выделенное, а если ничего не выделено — объект под курсором. Освобождает вызывающий.
    public List<nint> Selection()
    {
        var result = new List<nint>();
        if (CurrentView<IFolderView2>() is not { } view) return result;
        if (view.GetSelection(false, out var items) == 0 && items != null)
        {
            items.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                items.GetItemAt(i, out var item);
                if (Native.SHGetIDListFromObject(item, out nint pidl) == 0) result.Add(pidl);
            }
        }
        if (result.Count == 0 && PidlAt(view, Focused(view)) is var focused and not 0) result.Add(focused);
        return result;
    }

    nint FocusedPidl() => CurrentView<IFolderView2>() is { } view ? PidlAt(view, Focused(view)) : 0;

    public string? FocusedPath()
    {
        nint pidl = FocusedPidl();
        string path = pidl == 0 ? "" : Native.NameOf(pidl, Native.SIGDN_FILESYSPATH);
        Marshal.FreeCoTaskMem(pidl);
        return path.Length > 0 ? path : null;
    }

    public void EnterFocused() => OpenFocusedIn(this);

    public void OpenFocusedIn(ShellPane target)
    {
        nint pidl = FocusedPidl();
        if (pidl == 0) return;
        if (Native.SHCreateItemFromIDList(pidl, typeof(IShellItem2).GUID, out object item) == 0)
        {
            ((IShellItem2)item).GetAttributes(Native.SFGAO_FOLDER, out uint attributes);
            if ((attributes & Native.SFGAO_FOLDER) != 0) target.Navigate(pidl);
        }
        Marshal.FreeCoTaskMem(pidl);
    }

    static bool IsSelected(IFolderView2 view, int index)
    {
        if (view.Item(index, out nint child) != 0) return false;
        bool selected = view.GetSelectionState(child, out uint state) == 0 && (state & SVSI_SELECT) != 0;
        Marshal.FreeCoTaskMem(child);
        return selected;
    }

    /// Insert. Единственный выделенный файл — это просто курсор, его не снимаем, а отмечаем.
    public void ToggleMark()
    {
        if (CurrentView<IFolderView2>() is not { } view) return;
        view.ItemCount(2, out int total);   // SVGIO_ALLVIEW
        view.ItemCount(1, out int selected); // SVGIO_SELECTION
        if (total == 0) return;
        int index = Focused(view), next = Math.Min(index + 1, total - 1);
        view.SelectItem(index, IsSelected(view, index) && selected > 1 ? 0 : SVSI_SELECT);
        if (next != index) view.SelectItem(next, (IsSelected(view, next) ? SVSI_SELECT : 0) | SVSI_FOCUSED | SVSI_ENSUREVISIBLE);
    }

    public void Mark(Func<string, bool> match, bool select) => ForEach((view, i, name) => { if (match(name)) view.SelectItem(i, select ? SVSI_SELECT : 0); });
    public void InvertMarks() => ForEach((view, i, _) => view.SelectItem(i, IsSelected(view, i) ? 0 : SVSI_SELECT));

    void ForEach(Action<IFolderView2, int, string> action)
    {
        if (CurrentView<IFolderView2>() is not { } view) return;
        view.ItemCount(2, out int total);
        for (int i = 0; i < total; i++)
        {
            nint pidl = PidlAt(view, i);
            action(view, i, Native.NameOf(pidl, Native.SIGDN_NORMALDISPLAY));
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    // ── Фокус и клавиатура ───────────────────────────────────────
    public bool Owns(nint hwnd) => hwnd == _hwnd || Native.IsChild(_hwnd, hwnd);

    public void FocusView()
    {
        var view = CurrentView<IShellView>();
        if (view == null) return;
        view.UIActivate(2); // SVUIA_ACTIVATE_FOCUS
        if (Owns(Native.GetFocus())) return;
        view.GetWindow(out nint h);
        Native.SetFocus(h);
    }

    public bool TranslateKey(ref MSG msg) => CurrentView<IShellView>()?.TranslateAccelerator(ref msg) == 0;

    /// Представление берёт цвета при создании, поэтому для новой темы пересоздаём его.
    /// SetWindowTheme здесь не нужен: он ломает рамки выделения.
    public void Recreate()
    {
        if (_browser == null) return;
        nint folder = _current == 0 ? 0 : Native.ILClone(_current);
        Remember();
        _applied = null;
        DestroyBrowser();
        CreateBrowser();
        if (folder != 0) Navigate(folder);
        Marshal.FreeCoTaskMem(folder);
    }

    // ── IExplorerBrowserEvents ───────────────────────────────────
    int IExplorerBrowserEvents.OnNavigationPending(nint pidl) { Remember(); return 0; }
    int IExplorerBrowserEvents.OnViewCreated(nint view) { _applied = null; return 0; } // до ApplyLayout сравнивать не с чем

    int IExplorerBrowserEvents.OnNavigationComplete(nint pidl)
    {
        Marshal.FreeCoTaskMem(_current);
        _current = Native.ILClone(pidl);
        if (CurrentView<IFolderView2>() is { } view) ApplyLayout(view);
        if (_selectAfter is { } previous)
        {
            _selectAfter = null;
            Select(previous);
            // Список читается в фоне: если объекта ещё не было, повторяем чуть позже
            var retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            string here = PathText;
            retry.Tick += (_, _) =>
            {
                retry.Stop();
                if (PathText == here && CurrentView<IFolderView2>() is { } v && v.ItemCount(1, out int selected) == 0 && selected == 0) SelectByPath(previous);
            };
            retry.Start();
        }
        Navigated?.Invoke();
        return 0;
    }

    int IExplorerBrowserEvents.OnNavigationFailed(nint pidl)
    {
        _selectAfter = null;
        if (CurrentView<IFolderView2>() is { } view) _applied = ViewState.Read(view, Scale); // остались в прежней папке
        NavigationFailed?.Invoke();
        return 0;
    }

    // ── Сайт: перехват двойного клика и фильтр ───────────────────
    int IServiceProviderCom.QueryService(in Guid service, in Guid iid, out nint v)
    {
        v = 0;
        if (service != typeof(ICommDlgBrowser).GUID || iid != typeof(ICommDlgBrowser).GUID) return unchecked((int)0x80004002);
        v = Marshal.GetComInterfaceForObject(this, typeof(ICommDlgBrowser));
        return 0;
    }

    /// Папки открываем сами: когда emc зарегистрирован глаголом по умолчанию,
    /// стандартная обработка запустила бы новое окно вместо перехода.
    int ICommDlgBrowser.OnDefaultCommand(nint _)
    {
        if (CurrentView<IFolderView2>() is not { } view || view.GetSelection(false, out var items) != 0 || items == null) return 1;
        items.GetCount(out int count);
        if (count != 1) return 1;
        items.GetItemAt(0, out var item);
        item.GetAttributes(Native.SFGAO_FOLDER | Native.SFGAO_STREAM, out uint attributes);
        if ((attributes & (Native.SFGAO_FOLDER | Native.SFGAO_STREAM)) != Native.SFGAO_FOLDER) return 1;
        if (Native.SHGetIDListFromObject(item, out nint pidl) != 0) return 1;
        // Не меняем папку изнутри обработчика самого представления
        Dispatcher.BeginInvoke(() => { Navigate(pidl); Marshal.FreeCoTaskMem(pidl); });
        return 0;
    }

    int ICommDlgBrowser.OnStateChange(nint view, uint change) => 0;

    int ICommDlgBrowser.IncludeObject(nint view, nint child)
    {
        string filter = _filter;
        if (filter.Length == 0 || _current == 0) return 0;
        nint full = Native.ILCombine(_current, child);
        string name = Native.NameOf(full, Native.SIGDN_NORMALDISPLAY);
        Marshal.FreeCoTaskMem(full);
        bool match = filter.AsSpan().IndexOfAny('*', '?') >= 0
            ? System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(filter, name)
            : name.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        return match ? 0 : 1;
    }
}
