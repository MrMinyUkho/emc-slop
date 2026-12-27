using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Emc.Host.Plugins;

sealed class ImageViewer : FilePlugin
{
    // WebP, HEIC, AVIF и RAW читает системный кодек; если его нет, файл уйдёт следующему плагину
    static readonly HashSet<string> Extensions = [".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".ico", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".dng", ".cr2", ".nef", ".arw"];

    public override bool Accepts(FileSample file) => Extensions.Contains(file.Extension);

    public override async Task<FileView?> OpenAsync(FileSample file)
    {
        var image = await Task.Run(() => Decode(file));
        return image == null ? null : new ImageView(image, file.SizeText);
    }

    static BitmapSource? Decode(FileSample file)
    {
        try
        {
            using var stream = file.Open();
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames.MaxBy(f => f.PixelWidth)!; // в .ico лежит несколько размеров
            BitmapSource image = frame;
            if (Orientation(frame) is { } turn) image = new TransformedBitmap(frame, turn);
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException or ArgumentException or OverflowException or InvalidOperationException) { return null; }
    }

    /// Телефоны не поворачивают снимок, а пишут поворот в EXIF.
    static Transform? Orientation(BitmapFrame frame)
    {
        ushort value = 1;
        try { if (frame.Metadata is BitmapMetadata m && m.GetQuery("System.Photo.Orientation") is ushort v) value = v; }
        catch (Exception e) when (e is NotSupportedException or COMException or ArgumentException or InvalidOperationException) { }
        if (value is < 2 or > 8) return null;
        var group = new TransformGroup();
        if (value is 2 or 4 or 5 or 7) group.Children.Add(new ScaleTransform(-1, 1));
        int angle = value switch { 3 or 4 => 180, 5 or 8 => 270, 6 or 7 => 90, _ => 0 };
        if (angle != 0) group.Children.Add(new RotateTransform(angle));
        group.Freeze();
        return group;
    }
}

/// Колесо — прокрутка, Ctrl+колесо и +/− — масштаб, перетаскивание — сдвиг, двойной клик и 0/1 — вписать / 100%.
sealed class ImageView : FileView
{
    readonly BitmapSource _source;
    readonly string _size;
    readonly Image _image = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Focusable = true, FocusVisualStyle = null,
    };
    double _zoom = 1;
    bool _fit = true;

    public ImageView(BitmapSource source, string size)
    {
        _source = source;
        _size = size;
        _image.Source = source;
        _image.HorizontalAlignment = HorizontalAlignment.Center;
        _image.VerticalAlignment = VerticalAlignment.Center;
        _scroll.Content = _image;
        _scroll.SetResourceReference(BackgroundProperty, "Files");
        Content = _scroll;

        _scroll.SizeChanged += (_, _) => { if (_fit) Fit(); };
        PanScroll.Attach(_scroll, (factor, at) => ZoomAt(_zoom * factor, at), at => { if (_fit) ZoomAt(1, at); else Fit(); });
        _scroll.PreviewKeyDown += (_, e) =>
        {
            var center = new Point(_scroll.ViewportWidth / 2, _scroll.ViewportHeight / 2);
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus: ZoomAt(_zoom * 1.25, center); break;
                case Key.Subtract or Key.OemMinus: ZoomAt(_zoom / 1.25, center); break;
                case Key.D0 or Key.NumPad0: Fit(); break;
                case Key.D1 or Key.NumPad1: ZoomAt(1, center); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    /// Масштаб 1 = пиксель в пиксель при любом DPI экрана.
    double Unit => 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
    double FitZoom => Math.Min(1, Math.Min(_scroll.ActualWidth / (_source.PixelWidth * Unit), _scroll.ActualHeight / (_source.PixelHeight * Unit)));

    void Fit() { _fit = true; Apply(FitZoom); }

    void ZoomAt(double zoom, Point at)
    {
        _fit = false;
        // Точка картинки под курсором должна остаться под курсором
        var on = _scroll.TranslatePoint(at, _image);
        double x = on.X / _image.ActualWidth, y = on.Y / _image.ActualHeight;
        Apply(Math.Clamp(zoom, Math.Min(0.05, FitZoom), 32));
        _scroll.UpdateLayout();
        var moved = _image.TranslatePoint(new Point(x * _image.ActualWidth, y * _image.ActualHeight), _scroll);
        _scroll.ScrollToHorizontalOffset(_scroll.HorizontalOffset + moved.X - at.X);
        _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + moved.Y - at.Y);
    }

    void Apply(double zoom)
    {
        if (_scroll.ActualWidth == 0) return;
        _zoom = zoom;
        _image.Width = _source.PixelWidth * Unit * zoom;
        _image.Height = _source.PixelHeight * Unit * zoom;
        RenderOptions.SetBitmapScalingMode(_image, zoom >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        Status = $"{_source.PixelWidth} × {_source.PixelHeight}   {zoom:P0}   {_size}";
    }

    public override void TakeFocus() => _scroll.Focus();
    public override void Dispose() => _image.Source = null;
}
