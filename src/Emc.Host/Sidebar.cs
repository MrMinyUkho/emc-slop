using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Emc.Host;

/// Быстрый доступ сверху, диски снизу. Иконки прижаты к внешнему краю окна.
sealed class Sidebar : DockPanel
{
    public const double Expanded = 170, Collapsed = 44;
    const double LabelThreshold = 120;

    /// Промежуточной ширины без подписей не бывает: либо подписи помещаются, либо остаются одни иконки.
    public static double Fit(double available) => available < LabelThreshold ? Collapsed : Math.Min(available, Expanded);

    readonly bool _mirrored;
    readonly StackPanel _places = new(), _drives = new() { Margin = new Thickness(4) };
    readonly List<(FrameworkElement Label, FrameworkElement? Initials)> _rows = [];
    readonly List<(string Path, Button Button, Border Pill)> _targets = [];
    string _selected = "";
    bool _labels = true;
    public event Action<string>? Chosen;

    public Sidebar(bool mirrored)
    {
        _mirrored = mirrored;
        var drives = new Border { Child = _drives, BorderThickness = new Thickness(0, 1, 0, 0) };
        drives.SetResourceReference(Border.BorderBrushProperty, "Line");
        SetDock(drives, Dock.Bottom);
        Children.Add(drives);
        Children.Add(new ScrollViewer { Content = _places, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Padding = new Thickness(4) });
        SizeChanged += (_, _) => UpdateLabels();
    }

    public void Fill(List<Place> places, List<Drive> drives)
    {
        _places.Children.Clear();
        _drives.Children.Clear();
        _rows.Clear();
        _targets.Clear();
        foreach (var p in places)
        {
            var icon = new Grid { Width = 24, Height = 24 };
            icon.Children.Add(new Image { Source = p.Icon, Width = p.Generic ? 20 : 16, Height = p.Generic ? 20 : 16 });
            TextBlock? initials = null;
            if (p.Generic)
            {
                initials = new TextBlock
                {
                    Text = Initials(p.Name), FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brushes.Black,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 0),
                };
                icon.Children.Add(initials);
            }
            _places.Children.Add(Row(icon, Text(p.Name), initials, p.Path, p.Name));
        }
        foreach (var d in drives)
        {
            double used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
            var letter = new StackPanel { Width = 24, VerticalAlignment = VerticalAlignment.Center };
            letter.Children.Add(new TextBlock { Text = d.Letter, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            var bar = new Border { Width = 24 * used, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.5) };
            bar.SetResourceReference(Border.BackgroundProperty, used > 0.9 ? "Error" : "Accent");
            var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 2, 0, 0), Child = bar };
            track.SetResourceReference(Border.BackgroundProperty, "Track");
            letter.Children.Add(track);
            string free = $"{Size(d.Free)} свободно";
            string name = d.Label.Length > 0 ? d.Label : "Локальный диск";
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(Text(name));
            var second = Text(free);
            second.FontSize = 10;
            second.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            label.Children.Add(second);
            _drives.Children.Add(Row(letter, label, null, d.Letter + "\\", $"{name} ({d.Letter})\n{free} из {Size(d.Total)}"));
        }
        _labels = true;
        UpdateLabels();
        Select(_selected);
    }

    public void Select(string path)
    {
        _selected = path;
        foreach (var (target, button, pill) in _targets)
        {
            bool match = target.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            pill.Visibility = match ? Visibility.Visible : Visibility.Hidden;
            if (match) button.SetResourceReference(Control.BackgroundProperty, "Hover");
            else button.ClearValue(Control.BackgroundProperty);
        }
    }

    Grid Row(FrameworkElement icon, FrameworkElement label, FrameworkElement? initials, string target, string tip)
    {
        var row = new DockPanel { MinHeight = 26 };
        SetDock(icon, _mirrored ? Dock.Right : Dock.Left);
        label.Margin = _mirrored ? new Thickness(0, 0, 6, 0) : new Thickness(6, 0, 0, 0);
        row.Children.Add(icon);
        row.Children.Add(label);
        if (initials != null) initials.Visibility = Visibility.Collapsed;
        _rows.Add((label, initials));
        var button = new Button
        {
            Content = row, ToolTip = tip, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0.5, 0, 0.5), FontSize = 12,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ToolTipService.SetPlacement(button, _mirrored ? PlacementMode.Left : PlacementMode.Right);
        ToolTipService.SetInitialShowDelay(button, 250);
        button.Click += (_, _) => Chosen?.Invoke(target);

        // Метка текущей папки, как в NavigationView
        var pill = new Border
        {
            Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), IsHitTestVisible = false, Visibility = Visibility.Hidden,
            HorizontalAlignment = _mirrored ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
        pill.SetResourceReference(Border.BackgroundProperty, "Accent");
        _targets.Add((target, button, pill));
        var cell = new Grid();
        cell.Children.Add(button);
        cell.Children.Add(pill);
        return cell;
    }

    void UpdateLabels()
    {
        bool show = ActualWidth >= LabelThreshold || ActualWidth == 0;
        if (show == _labels) return;
        _labels = show;
        foreach (var (label, initials) in _rows)
        {
            label.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (initials != null) initials.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    TextBlock Text(string s) => new()
    {
        Text = s, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = _mirrored ? TextAlignment.Right : TextAlignment.Left,
    };

    /// «emc-slop» → «ES», «Projects» → «Pr»
    static string Initials(string name)
    {
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 ? $"{char.ToUpper(words[0][0])}{char.ToUpper(words[1][0])}"
            : name.Length > 1 ? $"{char.ToUpper(name[0])}{char.ToLower(name[1])}" : name.ToUpper();
    }

    static string Size(long bytes) => bytes >= 1L << 40 ? $"{bytes / (double)(1L << 40):0.#} ТБ" : $"{bytes / (double)(1L << 30):0} ГБ";
}
