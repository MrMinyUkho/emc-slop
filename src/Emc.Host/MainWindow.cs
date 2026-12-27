using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Emc.Host;

sealed class MainWindow : Window
{
    const double MinFiles = 400, TwoPanes = 760;
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    readonly WindowChrome _chrome = new() { CaptionHeight = Pane.TopHeight, CornerRadius = default, UseAeroCaptionButtons = true };
    readonly Grid _frame = new();
    readonly Pane _left = new(false), _right = new(true);
    readonly Grid _root = new();
    readonly Border _divider = new() { Width = 1 };
    readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    Pane _active;
    nint _handle;
    bool _two = true;
    double _side = Sidebar.Expanded;

    public MainWindow()
    {
        Title = "emc";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 1280; Height = 760; MinWidth = 380; MinHeight = 300;
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "Text");
        WindowChrome.SetWindowChrome(this, _chrome);
        FontFamily = new("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;

        _root.ColumnDefinitions.Add(new ColumnDefinition());
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _root.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_right, 2);
        _root.Children.Add(_left);
        _root.Children.Add(_right);
        // Полоса между панелями попадает в непрозрачную часть окна
        var gap = new Border { Child = _divider };
        gap.SetResourceReference(Border.BackgroundProperty, "Files");
        _divider.SetResourceReference(Border.BackgroundProperty, "Line");
        Grid.SetColumn(gap, 1);
        _root.Children.Add(gap);

        _frame.Children.Add(_root);
        Content = _frame;
        Deactivated += (_, _) => Remember();
        StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateGlass);

        _active = _left;
        foreach (var pane in new[] { _left, _right })
        {
            pane.Activated += () => SetActive(pane);
            pane.Shell.Navigated += UpdateTitle;
            pane.SidebarToggled += ToggleSidebar;
        }
        SetActive(_left);
        _root.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        _refresh.Tick += (_, _) => { _refresh.Stop(); RefreshPlaces(); };
    }

    // ── Жизненный цикл: окно создаётся заранее и переиспользуется ──
    /// Полностью создаёт окно, не показывая его: DWM держит его скрытым (cloak).
    public void Prewarm()
    {
        _handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_handle)!.AddHook(Hook);
        HwndSource.FromHwnd(_handle)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
        Native.DwmSetWindowAttribute(_handle, 20, Theme.Dark ? 1 : 0, 4); // тёмный заголовок
        if (Native.DwmSetWindowAttribute(_handle, 38, 2, 4) != 0)         // Mica; до Windows 11 22H2 её нет
            SetResourceReference(BackgroundProperty, "Solid");
        Native.DwmSetWindowAttribute(_handle, 3, 1, 4);                   // без анимации открытия
        Native.DwmSetWindowAttribute(_handle, 13, 1, 4);                  // cloak
        ShowActivated = false;
        Show();
        ComponentDispatcher.ThreadFilterMessage += FilterMessage;
        RefreshPlaces();
        _left.Go(Home);
        _right.Go("shell:Downloads");
        UpdateLayout();
        Hide();
        Native.DwmSetWindowAttribute(_handle, 13, 0, 4);
    }

    public void Open(string path)
    {
        LinkOverlay.Fix();
        SetActive(_left);
        if (path.Length > 0) _left.Go(path);
        if (App.Hidden)
        {
            Native.SetWindowPos(_handle, 1, 0, 0, 0, 0, 0x13); // HWND_BOTTOM, без перемещения и активации
            Show();
            return;
        }
        ShowActivated = true;
        Show();
        Native.SetForegroundWindow(_handle);
        Activate();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, _left.FocusFiles);
        _refresh.Start();
    }

    /// Последнее закрытое окно прячется и становится запасным.
    public void Recycle()
    {
        WindowState = WindowState.Normal;
        _left.Go(Home);
        _right.Go("shell:Downloads");
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!TryCloseFiles()) { e.Cancel = true; return; }
        Remember();
        if (!((App)Application.Current).TryKeep(this)) return;
        e.Cancel = true;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        ComponentDispatcher.ThreadFilterMessage -= FilterMessage;
        ((App)Application.Current).Forget(this);
        base.OnClosed(e);
    }

    // ── Адаптивность: сначала сужаются боковые полосы, потом уходит вторая панель ──
    void Arrange(double width)
    {
        _two = width >= TwoPanes;
        _left.SideWidth = _right.SideWidth = _side = Settings.Current.SidebarHidden ? 0 : Sidebar.Fit(width / (_two ? 2 : 1) - MinFiles);
        ShowPanes();
    }

    void ToggleSidebar()
    {
        Settings.Current.SidebarHidden = !Settings.Current.SidebarHidden;
        Settings.Current.Save();
        foreach (var window in Application.Current.Windows.OfType<MainWindow>()) window.Arrange(window._root.ActualWidth);
    }

    /// Вид папок меняют и мимо нас (заголовок таблицы, контекстное меню), поэтому забираем его при удобном случае.
    public void Remember()
    {
        _left.Shell.Remember();
        _right.Shell.Remember();
    }

    public bool HasUnsaved => _left.HasUnsaved || _right.HasUnsaved;
    public bool TryCloseFiles() => _left.TryCloseView() && _right.TryCloseView();

    /// Mica живёт только в «стеклянных» полях окна: заголовок, путь, боковые и нижняя полосы.
    /// Середина обязана быть непрозрачной, иначе нативный список файлов рисуется с дырами.
    void UpdateGlass()
    {
        double edge = 0;
        if (WindowState == WindowState.Maximized) // развёрнутое окно вылезает за экран на толщину рамки
        {
            uint dpi = Native.GetDpiForWindow(_handle);
            edge = (Native.GetSystemMetricsForDpi(32, dpi) + Native.GetSystemMetricsForDpi(92, dpi)) * 96.0 / dpi;
        }
        _frame.Margin = new Thickness(edge);
        bool left = _left.Visibility == Visibility.Visible, right = _right.Visibility == Visibility.Visible;
        _chrome.GlassFrameThickness = new Thickness(
            (left ? _side : 0) + edge, Pane.TopHeight + edge, (right ? _side : 0) + edge, Pane.BottomHeight + edge);
    }

    public void Retheme()
    {
        Native.DwmSetWindowAttribute(_handle, 20, Theme.Dark ? 1 : 0, 4);
        _left.Shell.Recreate();
        _right.Shell.Recreate();
    }

    void ShowPanes()
    {
        bool left = _two || _active == _left, right = _two || _active == _right;
        _left.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        _right.Visibility = right ? Visibility.Visible : Visibility.Collapsed;
        _divider.Visibility = _two ? Visibility.Visible : Visibility.Collapsed;
        _root.ColumnDefinitions[0].Width = new GridLength(left ? 1 : 0, GridUnitType.Star);
        _root.ColumnDefinitions[2].Width = new GridLength(right ? 1 : 0, GridUnitType.Star);
        _left.UnderCaption = left && !right;
        _right.UnderCaption = right;
        UpdateGlass();
    }

    void SetActive(Pane pane)
    {
        _active = pane;
        _left.Active = pane == _left;
        _right.Active = pane == _right;
        if (!_two) ShowPanes();
        UpdateTitle();
    }

    void UpdateTitle() => Title = _active.Shell.FolderName is { Length: > 0 } name ? name : "emc";

    async void RefreshPlaces()
    {
        var drives = await Task.Run(Places.Drives);
        var places = Places.QuickAccess();
        _left.Side.Fill(places, drives);
        _right.Side.Fill(places, drives);
    }

    nint Hook(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x1A && l != 0 && System.Runtime.InteropServices.Marshal.PtrToStringUni(l) == "ImmersiveColorSet") ((App)Application.Current).ThemeMayHaveChanged();
        if (msg == 0x219) { _refresh.Stop(); _refresh.Start(); } // WM_DEVICECHANGE: вставили или вынули диск
        return 0;
    }

    // ── Клавиатура: сообщения нативных панелей WPF сам не видит ──
    void FilterMessage(ref MSG msg, ref bool handled)
    {
        if (handled || !IsVisible) return;
        const int WM_KEYDOWN = 0x100, WM_KEYLAST = 0x109, WM_SYSKEYDOWN = 0x104;
        bool mouse = msg.message is 0x201 or 0x204 or 0x207 or 0x20B;
        if (!mouse && (msg.message is < WM_KEYDOWN or > WM_KEYLAST)) return;

        bool inside = Native.IsChild(_handle, msg.hwnd) || msg.hwnd == _handle;
        if (!inside) return;
        Pane? pane = _left.Shell.Owns(msg.hwnd) ? _left : _right.Shell.Owns(msg.hwnd) ? _right : null;
        if (mouse)
        {
            if (msg.message == 0x20B) // боковые кнопки мыши
            {
                var target = pane ?? _active;
                if (target.ViewedPath != null) target.Up();
                else if ((msg.wParam >> 16 & 0xFFFF) == 1) target.Shell.Back();
                else target.Shell.Forward();
                handled = true;
            }
            else if (pane != null && pane != _active) SetActive(pane);
            return;
        }

        bool editing = pane != null && Native.ClassOf(msg.hwnd) == "Edit"; // идёт переименование
        if (!editing && (msg.message is WM_KEYDOWN or WM_SYSKEYDOWN) && Shortcut(KeyInterop.KeyFromVirtualKey((int)msg.wParam), pane != null))
        {
            handled = true;
            return;
        }
        if (pane != null && pane.Shell.TranslateKey(ref msg)) handled = true;
    }

    static ModifierKeys Modifiers()
    {
        static bool Down(int vk) => Native.GetKeyState(vk) < 0;
        return (Down(0x11) ? ModifierKeys.Control : 0) | (Down(0x12) ? ModifierKeys.Alt : 0) | (Down(0x10) ? ModifierKeys.Shift : 0);
    }

    /// Раскладка Midnight Commander; полный список — Commands.Help (F1).
    bool Shortcut(Key key, bool inFiles)
    {
        const ModifierKeys None = ModifierKeys.None, Ctrl = ModifierKeys.Control, Alt = ModifierKeys.Alt, Shift = ModifierKeys.Shift;
        Pane pane = _active, other = pane == _left ? _right : _left;
        var shell = pane.Shell;
        var modifiers = Modifiers();
        // В открытом файле работают только общие клавиши; остальное (Ctrl+F, Ctrl+C, стрелки) получает сам просмотрщик,
        // а операции с невидимым выделением отключены
        if (pane.Editing && (modifiers, key) is (None, Key.Tab or Key.F2)) return false;
        if (pane.ViewedPath != null && (modifiers, key) is not ((None, Key.Tab or Key.F1 or Key.F3 or Key.F4 or Key.F10)
            or (Shift, Key.F4) or (Ctrl, Key.PageUp or Key.B or Key.L or Key.O or Key.W or Key.N) or (Alt, Key.Up or Key.D or Key.F1 or Key.F2)))
            return modifiers == None && key is Key.F2 or Key.F5 or Key.F6 or Key.F7 or Key.F8 or Key.F9;
        Action? command = (modifiers, key) switch
        {
            (None, Key.Tab) => () => { SetActive(other); UpdateLayout(); other.FocusFiles(); },
            (Ctrl, Key.PageUp) or (Alt, Key.Up) => pane.Up,
            (None, Key.Back) when inFiles => shell.Up,
            (Ctrl, Key.PageDown) => shell.EnterFocused,
            (Alt, Key.Left) => shell.Back,
            (Alt, Key.Right) => shell.Forward,

            (None, Key.F1) => () => Prompt.Show(this, "Клавиши", Commands.Help),
            (None, Key.F2) or (Shift, Key.F6) => () => { shell.FocusView(); shell.Rename(); },
            (None, Key.F3) => () => Commands.View(this, pane),
            (None, Key.F4) => () => Commands.Edit(this, pane),
            (Shift, Key.F4) => () => Commands.Edit(this, pane, external: true),
            (None, Key.F5) => () => Commands.Transfer(this, shell, other.Shell, move: false),
            (None, Key.F6) => () => Commands.Transfer(this, shell, other.Shell, move: true),
            (None, Key.F7) => () => Commands.MakeFolder(this, shell),
            (None, Key.F8) => () => Commands.Delete(this, shell),
            (None, Key.Delete) when inFiles => () => Commands.Delete(this, shell),
            (None, Key.F9) => pane.OpenViewMenu,
            (None, Key.F10) => pane.ViewedPath != null ? pane.Up : Close,
            (Alt, Key.F1) => () => ChooseDrive(_left),
            (Alt, Key.F2) => () => ChooseDrive(_right),

            (None, Key.Insert) when inFiles => shell.ToggleMark,
            (None, Key.Add) when inFiles => () => Commands.Mark(this, shell, select: true),
            (None, Key.Subtract) when inFiles => () => Commands.Mark(this, shell, select: false),
            (None, Key.Multiply) when inFiles => shell.InvertMarks,

            (Alt, Key.I) => () => other.Go(shell.PathText),
            (Alt, Key.O) => () => { if (other.TryCloseView()) shell.OpenFocusedIn(other.Shell); },
            (Ctrl, Key.U) when inFiles => () => { string mine = shell.PathText; pane.Go(other.Shell.PathText); other.Go(mine); },
            (Ctrl, Key.R) => shell.Refresh,
            (Ctrl, Key.B) => ToggleSidebar,
            (Ctrl, Key.O) => () => Commands.Terminal(shell),
            (Ctrl, Key.L) or (Alt, Key.D) => pane.EditPath,
            (Ctrl, Key.F) => pane.EditFilter,
            (Ctrl, Key.W) => Close,
            (Ctrl, Key.N) => () => ((App)Application.Current).OpenWindow(shell.PathText),
            _ => null,
        };
        if (command == null) return false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, command); // не открываем диалоги изнутри фильтра сообщений
        return true;
    }

    async void ChooseDrive(Pane pane)
    {
        if (!_two) SetActive(pane);
        pane.OpenDriveMenu(await Task.Run(Places.Drives));
    }
}
