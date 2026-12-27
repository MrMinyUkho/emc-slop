using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Search;

namespace Emc.Host.Plugins;

/// Моноширинный текст в духе VS Code: номера строк, поиск (Ctrl+F), масштаб (Ctrl+колесо).
class CodeView : FileView
{
    const double DefaultSize = 14;
    static double _size = DefaultSize; // общий для всех открытых файлов
    readonly string _info;
    protected virtual string Info => _info;
    protected TextEditor Editor { get; }

    public CodeView(string text, string info, bool lineNumbers)
    {
        _info = info;
        Editor = new TextEditor
        {
            Text = text, IsReadOnly = true, ShowLineNumbers = lineNumbers, FontSize = _size, BorderThickness = default,
            FontFamily = new FontFamily("Cascadia Code, Cascadia Mono, Consolas"), Padding = new Thickness(lineNumbers ? 0 : 12, 6, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Editor.SetResourceReference(BackgroundProperty, "Files");
        Editor.SetResourceReference(ForegroundProperty, "Code");
        Editor.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "CodeGutter");
        Editor.Options.EnableHyperlinks = Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.AllowScrollBelowDocument = false;
        Editor.Options.HighlightCurrentLine = lineNumbers;

        var area = Editor.TextArea;
        area.SelectionBorder = null;
        area.SelectionForeground = null;
        area.SelectionCornerRadius = 2;
        area.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionBrushProperty, "CodeSelection");
        area.TextView.CurrentLineBackground = Brushes.Transparent;
        area.TextView.CurrentLineBorder = new Pen((Brush)Application.Current.Resources["Line"], 1);
        area.Caret.CaretBrush = (Brush)Application.Current.Resources["Code"];
        foreach (var margin in area.LeftMargins)
        {
            if (margin is ICSharpCode.AvalonEdit.Editing.LineNumberMargin numbers) numbers.Margin = new Thickness(16, 0, 8, 0);
            else if (margin is System.Windows.Shapes.Line line) line.Visibility = Visibility.Hidden; // пунктир у номеров
        }

        var search = SearchPanel.Install(Editor);
        search.Style = (Style)Application.Current.Resources["SearchPanel"];
        search.MarkerBrush = new SolidColorBrush(Color.FromArgb(0x60, 0xEA, 0x9A, 0x3C));

        area.Caret.PositionChanged += (_, _) => UpdateStatus();
        Editor.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Zoom(e.Delta > 0 ? 1 : -1);
        };
        Editor.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            int step = e.Key switch { Key.Add or Key.OemPlus => 1, Key.Subtract or Key.OemMinus => -1, Key.D0 or Key.NumPad0 => 0, _ => 99 };
            if (step == 99) return;
            e.Handled = true;
            Zoom(step);
        };
        Content = Editor;
        UpdateStatus();
    }

    void Zoom(int step) => Editor.FontSize = _size = step == 0 ? DefaultSize : Math.Clamp(_size + step, 8, 40);

    protected void UpdateStatus()
    {
        var caret = Editor.TextArea.Caret;
        Status = $"Стр {caret.Line}, стб {caret.Column}   {Info}";
    }

    /// F4 из просмотра: остаёмся на том же месте.
    public override void Continue(FileView previous)
    {
        if (previous is not CodeView view) return;
        Editor.CaretOffset = Math.Min(view.Editor.CaretOffset, Editor.Document.TextLength);
        UpdateLayout();
        Editor.ScrollToVerticalOffset(view.Editor.VerticalOffset);
        Editor.ScrollToHorizontalOffset(view.Editor.HorizontalOffset);
    }

    public override void TakeFocus() => Editor.TextArea.Focus();
}
