using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;

namespace GPTAccountManager;

public sealed partial class MainWindow : Window
{
    private readonly AccountStore store;

    internal MainWindow(AccountStore store)
    {
        this.store = store;
        InitializeComponent();
        try
        {
            store.Initialize(DateTimeOffset.Now);
            RefreshAccounts();
            AccountViews.SelectionChanged += SwitchAccountView;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            AddButton.IsEnabled = false;
            AccountViews.IsEnabled = false;
            EmptyState.IsVisible = false;
            StatusText.Text = "无法打开本地账号数据库。请检查文件权限后重新启动。";
        }
    }

    private bool ShowingArchive => AccountViews.SelectedIndex == 1;

    private void RefreshAccounts(long? selectedId = null)
    {
        var entries = store.List(ShowingArchive);
        Accounts.ItemsSource = entries;
        Accounts.SelectedItem = selectedId is null ? null : entries.Find(entry => entry.Id == selectedId);
        EmptyState.IsVisible = entries.Count == 0;
        StatusText.Text = ShowingArchive ? $"共 {entries.Count} 条已归档账号" : $"共 {entries.Count} 条账号";
    }

    private void SwitchAccountView(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != AccountViews)
            return;

        bool archived = ShowingArchive;
        AddButton.IsVisible = !archived;
        ArchiveButton.IsVisible = !archived;
        ArchiveNotice.IsVisible = archived;
        EmptyTitle.Text = archived ? "还没有已归档账号" : "还没有保存账号";
        EmptyHint.IsVisible = !archived;

        try
        {
            RefreshAccounts();
        }
        catch (SqliteException)
        {
            Accounts.ItemsSource = null;
            EmptyState.IsVisible = false;
            StatusText.Text = "无法读取账号列表。";
        }
    }

    private void ArchiveSelectedAccount(object? sender, RoutedEventArgs e)
    {
        if (ShowingArchive || Accounts.SelectedItem is not AccountSummary account)
            return;

        try
        {
            bool archived = store.Archive(account.Id, DateTimeOffset.UtcNow);
            RefreshAccounts();
            StatusText.Text = archived ? "已归档，可在「已归档」中查看。" : "这条账号已归档或已删除。";
        }
        catch (SqliteException)
        {
            StatusText.Text = "无法更新账号列表。请切换视图后重试。";
        }
    }

    private async void AddAccount(object? sender, RoutedEventArgs e) => await ShowEditor();

    private async void OpenSelectedAccount(object? sender, RoutedEventArgs e)
    {
        if (Accounts.SelectedItem is AccountSummary account)
            await ShowEditor(account);
    }

    private async void OpenAccountFromRow(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source &&
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is AccountSummary account)
        {
            e.Handled = true;
            await ShowEditor(account);
        }
    }

    private async void OpenAccountFromKeyboard(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Accounts.SelectedItem is AccountSummary account)
        {
            e.Handled = true;
            await ShowEditor(account);
        }
    }

    private async Task ShowEditor(AccountSummary? account = null)
    {
        try
        {
            var details = account is null ? null : store.Read(account.Id);
            if (account is not null && details is null)
            {
                RefreshAccounts();
                StatusText.Text = "这条账号已不存在。";
                return;
            }

            var savedId = await new AccountWindow(store, account?.Id, details).ShowDialog<long?>(this);
            if (savedId is not null)
                RefreshAccounts(savedId);
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or JsonException)
        {
            StatusText.Text = "无法读取账号。请确认当前 Windows 用户可以访问此数据库。";
        }
    }
}
