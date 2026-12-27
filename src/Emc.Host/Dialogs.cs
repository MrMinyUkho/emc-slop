using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Emc.Host;

/// Общий вид вспомогательных окон.
class FluentWindow : Window
{
    protected FluentWindow(Window owner, string title)
    {
        Owner = owner;
        Title = title;
        ShowInTaskbar = false;
        ShowActivated = !App.Hidden;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Solid");
        SetResourceReference(ForegroundProperty, "Text");
        SourceInitialized += (_, _) => Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, Theme.Dark ? 1 : 0, 4);
    }
}

/// Диалог в духе MC: вопрос, необязательное поле, Enter — да, Esc — нет.
sealed class Prompt : FluentWindow
{
    readonly TextBox? _input;
    bool _alternative;

    Prompt(Window owner, string title, string text, string? initial, string ok, Func<string, string?>? validate, string? cancel = "Отмена", string? alternative = null) : base(owner, title)
    {
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 20), MinWidth = 420, MaxWidth = 640 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "Error");
        if (initial != null)
        {
            _input = new TextBox { Text = initial, Height = 32, Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(_input);
        }
        panel.Children.Add(error);

        void Accept()
        {
            if (validate?.Invoke(_input?.Text.Trim() ?? "") is { } problem)
            {
                error.Text = problem;
                error.Visibility = Visibility.Visible;
            }
            else DialogResult = true;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        foreach (var (name, action) in new (string?, Action)[] { (ok, Accept), (alternative, () => { _alternative = true; DialogResult = false; }), (cancel, () => DialogResult = false) })
        {
            if (name == null) continue;
            var button = new Button { Content = name, MinWidth = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
            button.SetResourceReference(BackgroundProperty, "Control");
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        Content = panel;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
            else if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
        };
        Loaded += (_, _) => { _input?.Focus(); _input?.SelectAll(); };
    }

    /// null — отмена. validate возвращает текст ошибки или null.
    public static string? Ask(Window owner, string title, string text, string initial, string ok, Func<string, string?>? validate = null)
    {
        var p = new Prompt(owner, title, text, initial, ok, validate);
        return p.ShowDialog() == true ? p._input!.Text.Trim() : null;
    }

    /// true — сохранить, false — не сохранять, null — отмена.
    public static bool? AskToSave(Window owner, string name)
    {
        var p = new Prompt(owner, "Несохранённые правки", $"Сохранить изменения в «{name}»?", null, "Сохранить", null, "Отмена", "Не сохранять");
        return p.ShowDialog() == true ? true : p._alternative ? false : null;
    }

    public static void Show(Window owner, string title, string text) => new Prompt(owner, title, text, null, "Понятно", null, null).ShowDialog();

    public static bool Confirm(Window owner, string title, string text, string ok) =>
        new Prompt(owner, title, text, null, ok, null).ShowDialog() == true;
}
