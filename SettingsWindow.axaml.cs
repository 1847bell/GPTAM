using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Data.Sqlite;

namespace GPTAM;

public sealed partial class SettingsWindow : Window
{
    private readonly AccountStore store;

    internal SettingsWindow(AccountStore store)
    {
        this.store = store;
        InitializeComponent();
        try
        {
            RetentionDays.Text = store.ArchiveRetentionDays().ToString(CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            RetentionDays.IsEnabled = SaveButton.IsEnabled = false;
            SettingsError.Text = "无法读取归档设置。";
        }
    }

    private void SaveSettings(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(RetentionDays.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days))
        {
            SettingsError.Text = "请输入大于或等于 0 的整数天数。";
            return;
        }

        try
        {
            store.SetArchiveRetentionDays(days);
            Close(false);
        }
        catch (SqliteException)
        {
            SettingsError.Text = "无法保存设置，请检查数据库是否可写。";
        }
    }

    private async void DeleteDatabase(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmWindow.Ask(this, "删除数据库文件",
                "删除数据库文件并退出程序，此操作方便您卸载软件或初始化数据库，该操作不可回退",
                "删除并退出", danger: true))
            return;

        try
        {
            store.DeleteDatabase();
            Close(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SettingsError.Text = "无法删除数据库，请关闭正在使用该文件的程序并检查权限。";
        }
    }
}
