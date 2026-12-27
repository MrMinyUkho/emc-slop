using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Emc.Host.Plugins;

/// Общая мышь для картинок и PDF: колесо — прокрутка, Shift — вбок, Ctrl — масштаб, перетаскивание — сдвиг.
static class PanScroll
{
    /// zoom получает множитель и точку, которая должна остаться на месте.
    public static void Attach(ScrollViewer scroll, Action<double, Point> zoom, Action<Point> doubleClick)
    {
        Point? drag = null;
        Point origin = default;
        scroll.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (Keyboard.Modifiers == ModifierKeys.Control) zoom(Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(scroll));
            else if (Keyboard.Modifiers == ModifierKeys.Shift) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
            else scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
        };
        scroll.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var at = e.GetPosition(scroll);
            if (at.X > scroll.ViewportWidth || at.Y > scroll.ViewportHeight) return; // полосы прокрутки
            e.Handled = true;
            scroll.Focus();
            if (e.ClickCount == 2) { doubleClick(at); return; }
            drag = at;
            origin = new Point(scroll.HorizontalOffset, scroll.VerticalOffset);
            scroll.CaptureMouse();
            if (scroll.ScrollableWidth > 0 || scroll.ScrollableHeight > 0) scroll.Cursor = Cursors.SizeAll;
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (drag is not { } from) return;
            var moved = e.GetPosition(scroll) - from;
            scroll.ScrollToHorizontalOffset(origin.X - moved.X);
            scroll.ScrollToVerticalOffset(origin.Y - moved.Y);
        };
        scroll.PreviewMouseLeftButtonUp += (_, _) => { if (drag != null) scroll.ReleaseMouseCapture(); };
        scroll.LostMouseCapture += (_, _) => { drag = null; scroll.Cursor = null; };
    }
}
