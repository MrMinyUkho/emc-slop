using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using Emc.Host.Plugins;

namespace Emc.Host;

/// Половина окна: путь, быстрый доступ, файлы, панель отображения.
sealed class Pane : Grid
{
    static readonly (string Name, uint Mode, int IconSize)[] Views =
    [
        new("Огромные значки", 1, 256), new("Крупные значки", 1, 96), new("Обычные значки", 1, 48),
        new("Список", 3, 16), new("Таблица", 4, 16), new("Плитка", 6, 48),
    ];
    static readonly (string Name, PROPERTYKEY Key)[] Groups =
    [
        ("Без группировки", default),
        ("По типу", new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 4)),
        ("По дате изменения", new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 14)),
        ("По размеру", new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 12)),
        ("По имени", new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 10)),
    ];

    readonly ColumnDefinition _side = new() { Width = new GridLength(Sidebar.Expanded) };
    readonly TextBox _path = new() { Height = 32, Margin = new Thickness(4, 0, 4, 0) };
    readonly DockPanel _top = new();
    readonly Button _up;
    Point _pressed;
    readonly TextBox _filter = new() { Width = 150, Height = 28 };
    readonly DispatcherTimer _filterDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly Action _viewMenu;
    readonly Border _viewHost = new() { Visibility = Visibility.Collapsed };
    readonly StackPanel _tools;
    readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
    FileView? _view;
    int _opening;

    public ShellPane Shell { get; }
    public Sidebar Side { get; }
    public event Action? Activated;
    public event Action? SidebarToggled;
    public double SideWidth { set => _side.Width = new GridLength(value); }
    public bool Active { set => _path.Tag = value ? "active" : null; }
    public const double TopHeight = 44, BottomHeight = 40, CaptionButtons = 150;

    /// Место под системные кнопки окна у панели, которая касается правого края.
    public bool UnderCaption { set => _top.Margin = new Thickness(6, 0, value ? CaptionButtons : 6, 0); }

    static bool Same(string? layoutKey, PROPERTYKEY key) => layoutKey == null ? key.Id == Guid.Empty : layoutKey == ViewState.Format(key);

    public Pane(bool mirrored)
    {
        Shell = new ShellPane(mirrored ? Settings.Current.Right : Settings.Current.Left);
        Side = new Sidebar(mirrored);

        RowDefinitions.Add(new RowDefinition { Height = new GridLength(TopHeight) });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(BottomHeight) });
        var files = new ColumnDefinition();
        ColumnDefinitions.Add(mirrored ? files : _side);
        ColumnDefinitions.Add(mirrored ? _side : files);
        int sideColumn = mirrored ? 1 : 0, filesColumn = 1 - sideColumn;

        // Шапка окна: «вверх» у центрального разделителя, путь — всё остальное
        var up = _up = new Button { Content = Glyph("\uE74A"), Width = 40, Height = 32, ToolTip = "Папка вверх (Ctrl+PgUp)" };
        up.Click += (_, _) => { Activated?.Invoke(); Up(); };
        DockPanel.SetDock(up, mirrored ? Dock.Left : Dock.Right);
        _top.Children.Add(up);
        _top.Children.Add(_path);
        WindowChrome.SetIsHitTestVisibleInChrome(up, true);
        WindowChrome.SetIsHitTestVisibleInChrome(_path, true);
        ToolTipService.SetShowOnDisabled(up, true);
        Place(Lined(_top, new Thickness(0, 0, 0, 1)), 0, 0, columns: 2);

        Place(Lined(Side, mirrored ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0)),
            1, sideColumn, rows: 2);
        Place(Shell, 1, filesColumn);
        _viewHost.SetResourceReference(Border.BackgroundProperty, "Files");
        _viewHost.PreviewMouseDown += (_, _) => Activated?.Invoke();
        _viewHost.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; if (TryCloseView()) FocusFiles(); } };
        Place(_viewHost, 1, filesColumn);

        // Низ: прижат к центральному разделителю
        var bottom = _tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = mirrored ? HorizontalAlignment.Left : HorizontalAlignment.Right,
        };
        var filterBox = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        var hint = new TextBlock { Text = "Фильтр", Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Hint");
        filterBox.Children.Add(_filter);
        filterBox.Children.Add(hint);
        var viewButton = MenuButton("\uE8A9", "Отображение (F9)", Views.Select(v => v.Name), 
            () => Array.FindIndex(Views, v => v.Mode == Shell.View.Mode && (v.Mode != 1 || v.IconSize == Shell.View.IconSize)), i => Shell.SetView(Views[i].Mode, Views[i].IconSize));
        _viewMenu = () => viewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UIElement[] tools =
        [
            viewButton,
            MenuButton("\uF168", "Группировка", Groups.Select(g => g.Name), () => Array.FindIndex(Groups, g => Same(Shell.View.Group, g.Key)), i => Shell.SetGroup(Groups[i].Key)),
            filterBox,
        ];
        foreach (var tool in mirrored ? tools : tools.Reverse()) bottom.Children.Add(tool);
        _status.HorizontalAlignment = bottom.HorizontalAlignment;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var bottomRow = new Grid();
        bottomRow.Children.Add(bottom);
        bottomRow.Children.Add(_status);
        var toggle = new Button
        {
            Content = Glyph(mirrored ? "\uE90D" : "\uE90C"), ToolTip = "Быстрый доступ (Ctrl+B)", Width = 36, Height = 28, Margin = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = mirrored ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        toggle.Click += (_, _) => { Activated?.Invoke(); SidebarToggled?.Invoke(); };
        bottomRow.Children.Add(toggle);
        _status.Margin = mirrored ? new Thickness(12, 0, 48, 0) : new Thickness(48, 0, 12, 0);
        Place(Lined(bottomRow, new Thickness(0, 1, 0, 0)), 2, filesColumn);

        Side.Chosen += target => { Activated?.Invoke(); Go(target); FocusFiles(); };
        Shell.Navigated += () =>
        {
            if (_view?.IsDirty != true) CloseView(); // папку мог сменить не пользователь: вынули диск, поменялась тема
            ShowPath();
            if (_filter.Text.Length > 0) _filter.Clear();
        };
        Shell.NavigationFailed += ShowPath;
        // Путь занял место заголовка, поэтому за него можно таскать окно; клик без движения — правка
        _path.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_path.IsKeyboardFocused) return;
            e.Handled = true;
            Activated?.Invoke();
            if (e.ClickCount == 2)
            {
                var window = Window.GetWindow(this)!;
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                return;
            }
            _pressed = e.GetPosition(this);
            _path.CaptureMouse();
        };
        _path.PreviewMouseMove += (_, e) =>
        {
            if (!_path.IsMouseCaptured || _path.IsKeyboardFocused) return;
            e.Handled = true;
            var moved = e.GetPosition(this) - _pressed;
            if (Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4) return;
            _path.ReleaseMouseCapture();
            DragWindow();
        };
        _path.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_path.IsMouseCaptured || _path.IsKeyboardFocused) return;
            e.Handled = true;
            _path.ReleaseMouseCapture();
            _path.Focus();
        };
        _path.GotKeyboardFocus += (_, _) => { Activated?.Invoke(); _path.SelectAll(); };
        _path.SizeChanged += (_, _) => ShowPathEnd();
        _path.LostKeyboardFocus += (_, _) => ShowPath();
        _path.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; if (Go(_path.Text)) FocusFiles(); else _path.SetResourceReference(Control.BorderBrushProperty, "Error"); }
            else if (e.Key == Key.Escape) { e.Handled = true; FocusFiles(); }
            else _path.ClearValue(Control.BorderBrushProperty);
        };
        _filter.GotKeyboardFocus += (_, _) => Activated?.Invoke();
        _filter.TextChanged += (_, _) =>
        {
            hint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            _filterDelay.Stop();
            _filterDelay.Start();
        };
        _filterDelay.Tick += (_, _) => { _filterDelay.Stop(); Shell.SetFilter(_filter.Text.Trim()); };
        _filter.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _filter.Clear(); Shell.FocusView(); e.Handled = true; }
            else if (e.Key == Key.Enter) { Shell.FocusView(); e.Handled = true; }
        };
    }

    /// Отдаём перетаскивание системе: так работают Snap и вытягивание из развёрнутого состояния.
    void DragWindow() => Native.SendMessageW(new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)!).Handle, 0xA1, 2, 0);

    public void OpenViewMenu() => _viewMenu();

    public void OpenDriveMenu(IEnumerable<Drive> drives)
    {
        var menu = new ContextMenu { PlacementTarget = _path, Placement = PlacementMode.Bottom };
        foreach (var d in drives)
        {
            string label = d.Label.Length > 0 ? d.Label : "Локальный диск";
            var item = new MenuItem { Header = $"_{d.Letter}  {label.Replace("_", "__")}" };
            item.Click += (_, _) => { Activated?.Invoke(); Go(d.Letter + "\\"); FocusFiles(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
        if (menu.Items.Count > 0) menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ((MenuItem)menu.Items[0]).Focus());
    }

    public bool Go(string target)
    {
        if (!TryCloseView() || !Shell.Navigate(target)) return false;
        CloseView(); // переход в ту же папку события не даёт
        return true;
    }

    // ── Просмотр и правка в области файлов ───────────────────────
    public string? ViewedPath { get; private set; }
    public bool Editing => _view?.IsEditor == true;
    public bool HasUnsaved => _view?.IsDirty == true;

    /// false — в файле несохранённые правки, и пользователь решил остаться.
    public bool TryCloseView()
    {
        if (_view?.ConfirmClose() == false) return false;
        CloseView();
        return true;
    }

    /// Показывает файл первым подходящим плагином. false — никто не взялся.
    public async Task<bool> OpenFile(string path, FilePlugin[] plugins)
    {
        int ticket = ++_opening;
        var sample = await FileSample.ReadAsync(path);
        foreach (var plugin in plugins)
        {
            if (!plugin.Accepts(sample) || await plugin.OpenAsync(sample) is not { } view) continue;
            if (ticket != _opening) { view.Dispose(); return true; } // пока читали, ушли в другое место
            var previous = ViewedPath == path ? _view : null;
            _view?.Dispose();
            _view = view;
            ViewedPath = path;
            _viewHost.Child = view;
            view.StatusChanged += () => _status.Text = view.Status;
            _status.Text = view.Status;
            ShowViewer(true);
            view.UpdateLayout();
            if (previous != null) view.Continue(previous);
            view.TakeFocus();
            return true;
        }
        return false;
    }

    public void CloseView()
    {
        _opening++;
        if (_view == null) return;
        _view.Dispose();
        _view = null;
        ViewedPath = null;
        _viewHost.Child = null;
        ShowViewer(false);
    }

    void ShowViewer(bool on)
    {
        // Hidden, а не Collapsed: нативный список сохраняет размер и прокрутку
        Shell.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        _viewHost.Visibility = _status.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _tools.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        ShowPath();
    }

    /// Фокус туда, что сейчас видно: в открытый файл или в список.
    public void FocusFiles() { if (_view != null) _view.TakeFocus(); else Shell.FocusView(); }

    /// Из открытого файла «вверх» — это обратно в его папку.
    public void Up()
    {
        if (_view == null) Shell.Up();
        else if (TryCloseView()) FocusFiles();
    }

    public void EditPath() => _path.Focus();
    public void EditFilter() { _filter.Focus(); _filter.SelectAll(); }

    /// У длинного пути важнее конец.
    void ShowPathEnd() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (!_path.IsKeyboardFocused) _path.ScrollToHorizontalOffset(double.MaxValue);
    });

    void ShowPath()
    {
        _path.ClearValue(Control.BorderBrushProperty);
        _path.Text = ViewedPath ?? Shell.PathText;
        ShowPathEnd();
        _up.IsEnabled = ViewedPath != null || Shell.CanGoUp;
        Side.Select(Shell.PathText);
    }

    static Border Lined(UIElement child, Thickness sides)
    {
        var border = new Border { Child = child, BorderThickness = sides };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        return border;
    }

    void Place(UIElement e, int row, int column, int columns = 1, int rows = 1)
    {
        SetRow(e, row); SetColumn(e, column); SetColumnSpan(e, columns); SetRowSpan(e, rows);
        Children.Add(e);
    }

    Button MenuButton(string glyph, string tip, IEnumerable<string> names, Func<int> selected, Action<int> choose)
    {
        var button = new Button { Content = Glyph(glyph), ToolTip = tip, Width = 36, Height = 28 };
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top };
        foreach (var (i, name) in names.Index())
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => choose(i);
            menu.Items.Add(item);
        }
        button.Click += (_, _) =>
        {
            Activated?.Invoke();
            for (int i = 0; i < menu.Items.Count; i++) ((MenuItem)menu.Items[i]).IsChecked = i == selected();
            menu.IsOpen = true;
            menu.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ((MenuItem)menu.Items[Math.Max(0, selected())]).Focus());
        };
        return button;
    }

    static TextBlock Glyph(string s) => new() { Text = s, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 };
}
