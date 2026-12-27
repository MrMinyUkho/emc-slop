using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Emc.Host.Plugins;

sealed class PdfViewer : FilePlugin
{
    public override bool Accepts(FileSample file) =>
        file.Extension == ".pdf" || file.Head.AsSpan(0, Math.Min(file.Head.Length, 1024)).IndexOf("%PDF-"u8) >= 0;

    public override async Task<FileView?> OpenAsync(FileSample file)
    {
        string? password = null;
        while (true)
        {
            var (document, locked) = await Task.Run(() => (PdfDocument.Open(file, password, out bool needs), needs));
            if (document != null)
            {
                if (document.Pages.Count > 0) return new PdfView(document, file.SizeText);
                document.Dispose();
                return null;
            }
            if (!locked) return null;
            var owner = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsActive) ?? Application.Current.Windows.OfType<MainWindow>().First(w => w.IsVisible);
            password = Prompt.Ask(owner, "PDF под паролем", password == null ? $"Пароль к «{file.Name}»:" : "Пароль не подошёл. Ещё раз:", "", "Открыть");
            if (password == null) throw new OperationCanceledException();
        }
    }
}

/// Страницы одной лентой. Рисуются только видимые, в фоне и сразу в пикселях экрана.
sealed class PdfView : FileView
{
    const double Gap = 12, PointsToUnits = 96.0 / 72;
    const double MaxPixels = 32e6; // на большом масштабе страница дальше растягивается

    readonly PdfDocument _document;
    readonly string _size;
    readonly Canvas _canvas = new();
    readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
        Focusable = true, FocusVisualStyle = null,
    };
    readonly double[] _tops;
    readonly double _widest;
    readonly Dictionary<int, (Image Image, int Width)> _shown = [];
    double _zoom = 1;
    bool _fit = true, _rendering, _closed;

    public PdfView(PdfDocument document, string size)
    {
        _document = document;
        _size = size;
        _tops = new double[document.Pages.Count + 1];
        _widest = document.Pages.Max(p => p.Width) * PointsToUnits;
        _scroll.Content = _canvas;
        _scroll.SetResourceReference(BackgroundProperty, "Files");
        Content = _scroll;
        // Размер видимой области известен только здесь: SizeChanged приходит раньше, чем он обновится
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange == 0) Refresh();
            else if (_fit) Fit();
            else Layout();
        };
        PanScroll.Attach(_scroll, (factor, at) => ZoomAt(_zoom * factor, at), at => { if (_fit) ZoomAt(1, at); else Fit(); });
        _scroll.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Control)) return;
            var center = new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 2);
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus: ZoomAt(_zoom * 1.25, center); break;
                case Key.Subtract or Key.OemMinus: ZoomAt(_zoom / 1.25, center); break;
                case Key.D0 or Key.NumPad0: Fit(); break;
                case Key.D1 or Key.NumPad1: ZoomAt(1, center); break;
                case Key.Right: GoTo(Top + 1); break;
                case Key.Left: GoTo(_scroll.VerticalOffset > _tops[Top] + 1 ? Top : Top - 1); break;
                case Key.Home: _scroll.ScrollToTop(); break;
                case Key.End: _scroll.ScrollToBottom(); break;
                case Key.Space: _scroll.PageDown(); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    double Unit => PointsToUnits * _zoom;

    int PageAt(double y)
    {
        int i = Array.BinarySearch(_tops, y);
        return Math.Clamp(i >= 0 ? i : ~i - 1, 0, _document.Pages.Count - 1);
    }

    /// Страница, которую сейчас читают.
    int Current => PageAt(_scroll.VerticalOffset + _scroll.ViewportHeight / 3);

    /// Страница у верхнего края.
    int Top => PageAt(_scroll.VerticalOffset + Gap);

    void GoTo(int page) => _scroll.ScrollToVerticalOffset(_tops[Math.Clamp(page, 0, _document.Pages.Count - 1)] - Gap / 2);

    /// По ширине страницы.
    void Fit()
    {
        if (_scroll.ViewportWidth <= 0) return;
        double place = _tops[^1] > 0 ? _scroll.VerticalOffset / _tops[^1] : 0;
        _fit = true;
        _zoom = Math.Clamp((_scroll.ViewportWidth - 2 * Gap) / _widest, 0.1, 5);
        Layout();
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(place * _tops[^1]);
    }

    void ZoomAt(double zoom, Point at)
    {
        _fit = false;
        // Запоминаем место на странице под курсором: поля между страницами не масштабируются
        double y = _scroll.VerticalOffset + at.Y, x = _scroll.HorizontalOffset + at.X;
        int page = PageAt(y);
        double inPage = (y - _tops[page]) / Unit, fromCenter = (x - _canvas.Width / 2) / Unit;
        _zoom = Math.Clamp(zoom, 0.1, 5);
        Layout();
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(_tops[page] + inPage * Unit - at.Y);
        _scroll.ScrollToHorizontalOffset(_canvas.Width / 2 + fromCenter * Unit - at.X);
    }

    void Layout()
    {
        double y = Gap;
        for (int i = 0; i < _document.Pages.Count; i++)
        {
            _tops[i] = y;
            y += _document.Pages[i].Height * Unit + Gap;
        }
        _tops[^1] = y;
        _canvas.Width = Math.Max(_scroll.ViewportWidth, _widest * _zoom + 2 * Gap);
        _canvas.Height = y;
        foreach (var (index, shown) in _shown) Put(index, shown.Image);
        Refresh();
    }

    void Put(int index, Image image)
    {
        image.Width = _document.Pages[index].Width * Unit;
        image.Height = _document.Pages[index].Height * Unit;
        Canvas.SetLeft(image, Math.Round((_canvas.Width - image.Width) / 2));
        Canvas.SetTop(image, _tops[index]);
    }

    async void Refresh()
    {
        if (_closed || _scroll.ViewportHeight <= 0 || _tops[^1] == 0) return;
        Status = $"Стр {Current + 1} из {_document.Pages.Count}   {_zoom:P0}   {_size}";
        if (_rendering) return; // текущий цикл сам увидит новое положение
        _rendering = true;
        try
        {
            while (!_closed)
            {
                int first = PageAt(_scroll.VerticalOffset), last = PageAt(_scroll.VerticalOffset + _scroll.ViewportHeight);
                foreach (int far in _shown.Keys.Where(i => i < first - 2 || i > last + 2).ToList())
                {
                    _canvas.Children.Remove(_shown[far].Image);
                    _shown.Remove(far);
                }
                // Сначала видимые страницы, потом соседние про запас
                var wanted = Enumerable.Range(first, last - first + 1).Append(last + 1).Append(first - 1).Where(i => i >= 0 && i < _document.Pages.Count);
                int next = wanted.Select(i => (int?)i).FirstOrDefault(i => !_shown.TryGetValue(i!.Value, out var s) || s.Width != PixelSize(i.Value).Width) ?? -1;
                if (next < 0) return;
                var (width, height) = PixelSize(next);
                var bitmap = await Task.Run(() => _document.Render(next, width, height));
                if (_closed) return;
                if (!_shown.TryGetValue(next, out var shown))
                {
                    shown.Image = new Image { Stretch = Stretch.Fill };
                    RenderOptions.SetBitmapScalingMode(shown.Image, BitmapScalingMode.HighQuality);
                    _canvas.Children.Add(shown.Image);
                    Put(next, shown.Image);
                }
                if (bitmap != null) shown.Image.Source = bitmap;
                _shown[next] = (shown.Image, width);
            }
        }
        finally { _rendering = false; }
    }

    (int Width, int Height) PixelSize(int index)
    {
        double scale = Unit * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (w, h) = _document.Pages[index];
        double pixels = w * h * scale * scale;
        if (pixels > MaxPixels) scale *= Math.Sqrt(MaxPixels / pixels);
        return (Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    public override void TakeFocus() => _scroll.Focus();

    public override void Dispose()
    {
        _closed = true;
        _canvas.Children.Clear();
        Task.Run(_document.Dispose); // может ждать, пока дорисуется страница
    }
}
