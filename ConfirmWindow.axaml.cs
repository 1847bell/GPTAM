using Avalonia.Controls;
using Avalonia.Interactivity;
using TKCode.Arc;

namespace GPTAM;

public sealed partial class ConfirmWindow : Window
{
    public ConfirmWindow() => InitializeComponent();

    internal static Task<bool> Ask(Window owner, string title, string message, string action, bool danger = false)
    {
        var dialog = new ConfirmWindow { Title = title };
        dialog.Message.Text = message;
        dialog.ConfirmButton.Content = action;
        dialog.ConfirmButton.Variant = danger ? ButtonVariant.Danger : ButtonVariant.Primary;
        return dialog.ShowDialog<bool>(owner);
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);
}
