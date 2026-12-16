using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using OtpNet;

namespace GPTAM;

public sealed partial class AccountWindow : Window
{
    private readonly AccountStore store;
    private readonly long? id;
    private readonly DispatcherTimer timer;
    private bool noteEdited;
    private bool updatingNote;
    private Totp? totp;
    private long lastSecond = long.MinValue;
    private long lastStep = long.MinValue;

    internal AccountWindow(AccountStore store, long? id, AccountDetails? details, PurchaseInfo purchase, string? note)
    {
        this.store = store;
        this.id = id;
        InitializeComponent();
        Heading.Text = Title = id is null ? "新增账号" : "账号详情";
        TypePicker.IsVisible = id is null;
        SavedType.IsVisible = id is not null;
        SavedType.Text = details is Extraction ? "反代" : "账号密码";
        PurchaseDatePicker.Culture = CultureInfo.GetCultureInfo("zh-CN");
        PurchaseDatePicker.SelectedDate = id is null ? DateOnly.FromDateTime(DateTime.Today) : purchase.Date;
        PurchaseAmountInput.Text = purchase.Amount?.ToString("0.00", CultureInfo.CurrentCulture);
        NoteInput.Text = note;

        switch (details)
        {
            case Credentials credentials:
                Username.Text = credentials.Username;
                Password.Text = credentials.Password;
                TotpSecret.Text = credentials.TotpSecret;
                break;
            case Extraction extraction:
                TypePicker.SelectedIndex = 1;
                ExtractionCode.Text = extraction.Code;
                ExtractionUrl.Text = extraction.Url;
                break;
        }

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => UpdateTotp();
        Closed += (_, _) => timer.Stop();
        TypePicker.SelectionChanged += (_, _) => SwitchFields();
        TotpSecret.TextChanged += (_, _) => RefreshTotp();
        if (id is null)
        {
            NoteInput.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty && !updatingNote)
                    noteEdited = true;
            };
            ExtractionUrl.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                    UpdateDefaultNote();
            };
        }
        AddHandler(TextBox.TextChangedEvent, (_, _) => Error.Text = null);
        RevealSecrets.IsCheckedChanged += (_, _) =>
            Password.RevealPassword = TotpSecret.RevealPassword = RevealSecrets.IsChecked == true;
        SwitchFields();
    }

    private bool HasCredentials => TypePicker.SelectedIndex == 0;

    private void SwitchFields()
    {
        CredentialsFields.IsVisible = HasCredentials;
        ExtractionFields.IsVisible = !HasCredentials;
        UpdateDefaultNote();
        SetFeedback(null);
        RefreshTotp();
    }

    private void UpdateDefaultNote()
    {
        if (id is not null || noteEdited)
            return;

        var host = HasCredentials ? null : Extraction.ParseWebsite(ExtractionUrl.Text?.Trim() ?? "")?.IdnHost;
        updatingNote = true;
        NoteInput.Text = host;
        updatingNote = false;
    }

    private void RefreshTotp()
    {
        var secret = TotpSecret.Text ?? "";
        totp = HasCredentials ? TwoFactor.ParseSecret(secret) : null;
        lastSecond = lastStep = long.MinValue;
        CopyCodeButton.IsEnabled = totp is not null;
        if (totp is null)
        {
            timer.Stop();
            LiveCode.Text = "------";
            CodeStatus.Text = string.IsNullOrWhiteSpace(secret) ? "输入密钥后自动生成" : "Base32 密钥格式无效";
            return;
        }

        UpdateTotp();
        timer.Start();
    }

    private void UpdateTotp()
    {
        if (totp is null)
            return;

        var now = DateTimeOffset.UtcNow;
        var second = now.ToUnixTimeSeconds();
        if (second == lastSecond)
            return;

        lastSecond = second;
        var step = second / totp.Step;
        if (step != lastStep)
        {
            lastStep = step;
            LiveCode.Text = totp.ComputeTotp(now.UtcDateTime);
        }
        CodeStatus.Text = $"{totp.RemainingSeconds(now.UtcDateTime)} 秒后刷新";
    }

    private void Save(object? sender, RoutedEventArgs e)
    {
        AccountDetails details;
        if (HasCredentials)
        {
            var username = Username.Text?.Trim();
            var password = Password.Text;
            var secret = TotpSecret.Text?.Trim();
            if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            {
                SetFeedback("请输入账号和密码。", error: true);
                return;
            }
            if (string.IsNullOrEmpty(secret) || TwoFactor.ParseSecret(secret) is null)
            {
                SetFeedback("请输入有效的 Base32 2FA 密钥。", error: true);
                return;
            }

            details = new Credentials(username, password, secret);
        }
        else
        {
            var code = ExtractionCode.Text?.Trim();
            var url = ExtractionUrl.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(code) || Extraction.ParseWebsite(url) is null)
            {
                SetFeedback("请输入提取码和完整的 HTTP 或 HTTPS 网址。", error: true);
                return;
            }

            details = new Extraction(code, url);
        }

        var note = NoteInput.Text?.Trim();
        if (string.IsNullOrEmpty(note))
        {
            SetFeedback("请输入备注。", error: true);
            NoteInput.Focus();
            return;
        }

        decimal? purchaseAmount = null;
        if (PurchaseAmountInput.Text?.Trim() is { Length: > 0 } amountText)
        {
            if (!decimal.TryParse(amountText, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount)
                || amount > PurchaseInfo.MaxAmount || decimal.Round(amount, 2) != amount)
            {
                SetFeedback("购买金额请输入非负数字，最多 13 位整数和 2 位小数，或留空。", error: true);
                return;
            }
            purchaseAmount = amount;
        }

        try
        {
            Close(store.Save(id, details, new PurchaseInfo(PurchaseDatePicker.SelectedDate, purchaseAmount), note));
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidOperationException)
        {
            SetFeedback("保存失败。请检查本地数据库是否可写，已有账号请重新打开后再试。", error: true);
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close();

    private async void CopyUsername(object? sender, RoutedEventArgs e) => await Copy(Username.Text?.Trim(), "账号");
    private async void CopyPassword(object? sender, RoutedEventArgs e) => await Copy(Password.Text, "密码");
    private async void CopyExtractionCode(object? sender, RoutedEventArgs e) => await Copy(ExtractionCode.Text?.Trim(), "提取码");
    private async void CopyWebsite(object? sender, RoutedEventArgs e) => await Copy(ExtractionUrl.Text?.Trim(), "网址");

    private async void CopyTotp(object? sender, RoutedEventArgs e)
    {
        UpdateTotp();
        if (totp is not null)
            await Copy(LiveCode.Text, "验证码");
    }

    private async Task Copy(string? text, string field)
    {
        if (string.IsNullOrEmpty(text))
        {
            SetFeedback($"没有可复制的{field}。", error: true);
            return;
        }

        try
        {
            await Clipboard!.SetTextAsync(text);
            SetFeedback($"已复制{field}。");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            SetFeedback("无法写入剪贴板，请重试。", error: true);
        }
    }

    private void OpenWebsite(object? sender, RoutedEventArgs e)
    {
        var uri = Extraction.ParseWebsite(ExtractionUrl.Text?.Trim() ?? "");
        if (uri is null)
        {
            SetFeedback("请输入完整的 HTTP 或 HTTPS 网址。", error: true);
            return;
        }

        try
        {
            using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            SetFeedback("已将网址交给默认浏览器。");
        }
        catch (Win32Exception)
        {
            SetFeedback("无法打开默认浏览器。可复制网址后手动打开。", error: true);
        }
    }

    private void SetFeedback(string? text, bool error = false)
    {
        Feedback.Text = error ? null : text;
        Error.Text = error ? text : null;
    }
}
