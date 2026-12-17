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

    internal static async Task<string?> AskArchive(Window owner, string name)
    {
        var dialog = new ConfirmWindow { Title = "归档账号" };
        dialog.Message.Text = $"确定将「{name}」移到已归档？";
        dialog.ConfirmButton.Content = "确认归档";
        dialog.ReasonPanel.IsVisible = true;
        dialog.ReasonPicker.ItemsSource = new[] { "到期", "封禁", "401", "其他" };
        dialog.ReasonPicker.SelectedIndex = 0;
        return await dialog.ShowDialog<bool>(owner) ? (string?)dialog.ReasonPicker.SelectedItem : null;
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(false);
    private void Confirm(object? sender, RoutedEventArgs e) => Close(true);
}
