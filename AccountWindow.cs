using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Data.Sqlite;
using OtpNet;

namespace GPTAM;

internal sealed class AccountWindow : Form
{
    private const int CaptionColumnWidth = 148;

    private readonly AccountStore store;
    private readonly long? id;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 200 };
    private readonly TableLayoutPanel credentialsFields = CreateFields("CredentialsFields");
    private readonly TableLayoutPanel extractionFields = CreateFields("ExtractionFields");
    private readonly TextBox noteInput = CreateInput("NoteInput", "备注（必填）");
    private readonly TextBox username = CreateInput("Username", "账号", "邮箱或用户名");
    private readonly TextBox password = CreateInput("Password", "密码", masked: true);
    private readonly TextBox totpSecret = CreateInput("TotpSecret", "2FA 密钥", "Base32 共享密钥", masked: true);
    private readonly TextBox extractionCode = CreateInput("ExtractionCode", "提取码");
    private readonly TextBox extractionUrl = CreateInput("ExtractionUrl", "提取网址", "https://example.com/");
    private readonly CalendarPicker purchaseDatePicker = new("购买日期", "未填写") { Name = "PurchaseDatePicker" };
    private readonly TextBox purchaseAmountInput = CreateInput("PurchaseAmountInput", "购买金额", "最多两位小数");
    private readonly Label liveCode = new()
    {
        Name = "LiveCode", AccessibleName = "2FA 验证码", AutoSize = true,
        Anchor = AnchorStyles.Left, Margin = Padding.Empty,
        ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.Firebrick
    };
    private readonly Label codeStatus = new()
    {
        Name = "CodeStatus", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0)
    };
    private readonly Button copyCodeButton;
    private readonly Label feedback = new() { Name = "Feedback", AutoSize = true, Dock = DockStyle.Fill };
    private AccountKind kind;
    private Totp? totp;
    private long lastSecond = long.MinValue;
    private long lastStep = long.MinValue;
    private bool feedbackIsError;
    private bool noteManuallyEdited;
    private bool settingDefaultNote;

    internal AccountWindow(AccountStore store, long? id, AccountDetails? details, PurchaseInfo purchase, string note)
    {
        this.store = store;
        this.id = id;
        kind = details is Extraction ? AccountKind.Extraction : AccountKind.Credentials;
        switch (details)
        {
            case Credentials credentials:
                username.Text = credentials.Username;
                password.Text = credentials.Password;
                totpSecret.Text = credentials.TotpSecret;
                break;
            case Extraction extraction:
                extractionCode.Text = extraction.Code;
                extractionUrl.Text = extraction.Url;
                break;
        }
        noteInput.Text = note;
        purchaseDatePicker.SelectedDate = id is null ? DateOnly.FromDateTime(DateTime.Today) : purchase.Date;
        purchaseAmountInput.Text = purchase.Amount?.ToString("0.00", CultureInfo.CurrentCulture) ?? "";

        Name = nameof(AccountWindow);
        Text = id is null ? "新增账号" : "账号详情";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(550, 415);
        MinimumSize = new Size(540, 320);
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        var fields = CreateFields("AccountFields");
        scroll.Controls.Add(fields);
        root.Controls.Add(scroll, 0, 0);

        if (id is null)
        {
            var typePicker = new ComboBox
            {
                Name = "TypePicker",
                AccessibleName = "账号类型",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 155,
                Anchor = AnchorStyles.Left
            };
            typePicker.Items.Add("账号密码");
            typePicker.Items.Add("反代");
            typePicker.SelectedIndex = (int)kind - 1;
            typePicker.SelectedIndexChanged += (_, _) =>
            {
                kind = typePicker.SelectedIndex == 0 ? AccountKind.Credentials : AccountKind.Extraction;
                SwitchFields();
            };
            AddRow(fields, "账号类型", typePicker);
        }
        else
        {
            AddRow(fields, "账号类型", new Label
            {
                Name = "SavedType",
                AutoSize = true,
                Text = kind == AccountKind.Credentials ? "账号密码" : "反代",
                Anchor = AnchorStyles.Left
            });
        }
        fields.RowStyles[0].SizeType = SizeType.Absolute;
        fields.RowStyles[0].Height = 32;
        AddRow(fields, "备注（必填）", noteInput);

        AddRow(credentialsFields, "账号", username,
            CreateButton("CopyUsernameButton", "复制账号", (_, _) => Copy(username.Text.Trim(), "账号")));
        AddRow(credentialsFields, "密码", password,
            CreateButton("CopyPasswordButton", "复制密码", (_, _) => Copy(password.Text, "密码")));
        AddRow(credentialsFields, "2FA 密钥", totpSecret);
        var revealSecrets = new CheckBox { Name = "RevealSecrets", Text = "显示密码和 2FA 密钥", AutoSize = true };
        revealSecrets.CheckedChanged += (_, _) =>
            password.UseSystemPasswordChar = totpSecret.UseSystemPasswordChar = !revealSecrets.Checked;
        AddRow(credentialsFields, null, revealSecrets);

        var codeDisplay = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        codeDisplay.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        codeDisplay.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        codeDisplay.Controls.Add(liveCode, 0, 0);
        codeDisplay.Controls.Add(codeStatus, 1, 0);
        copyCodeButton = CreateButton("CopyCodeButton", "复制验证码", CopyTotp);
        AddRow(credentialsFields, "2FA 验证码", codeDisplay, copyCodeButton);

        AddRow(extractionFields, "提取码", extractionCode,
            CreateButton("CopyExtractionCodeButton", "复制提取码", (_, _) => Copy(extractionCode.Text.Trim(), "提取码")));
        AddRow(extractionFields, "提取网址", extractionUrl);
        var websiteActions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = Padding.Empty
        };
        websiteActions.Controls.Add(CreateButton("OpenWebsiteButton", "打开提取网址 ↗", OpenWebsite));
        websiteActions.Controls.Add(CreateButton("CopyWebsiteButton", "复制网址", (_, _) => Copy(extractionUrl.Text.Trim(), "网址")));
        AddRow(extractionFields, null, websiteActions);

        AddSection(fields, credentialsFields);
        AddSection(fields, extractionFields);
        AddRow(fields, "购买日期（可空）", purchaseDatePicker);
        AddRow(fields, "购买金额（可空）", purchaseAmountInput);
        root.Controls.Add(feedback, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            WrapContents = false,
            Margin = Padding.Empty
        };
        var cancel = CreateButton("CancelButton", "取消");
        cancel.DialogResult = DialogResult.Cancel;
        var save = CreateButton("SaveButton", "保存", Save);
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        root.Controls.Add(buttons, 0, 2);
        AcceptButton = save;
        CancelButton = cancel;

        foreach (var input in new[] { noteInput, username, password, totpSecret, extractionCode, extractionUrl, purchaseAmountInput })
            input.TextChanged += (_, _) => ClearError();
        noteInput.TextChanged += (_, _) =>
        {
            if (!settingDefaultNote)
                noteManuallyEdited = true;
        };
        extractionUrl.TextChanged += (_, _) => RefreshDefaultNote();
        purchaseDatePicker.SelectedDateChanged += (_, _) => ClearError();
        totpSecret.TextChanged += (_, _) => RefreshTotp();
        timer.Tick += (_, _) => UpdateTotp();
        SwitchFields();
    }

    internal long? SavedId { get; private set; }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
    }

    private static TableLayoutPanel CreateFields(string name)
    {
        var fields = new TableLayoutPanel
        {
            Name = name,
            ColumnCount = 3,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CaptionColumnWidth));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return fields;
    }

    private static void AddRow(TableLayoutPanel fields, string? caption, Control input, Control? action = null)
    {
        var row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (caption is not null)
        {
            fields.Controls.Add(new Label
            {
                Text = caption,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 3, 9, 3)
            }, 0, row);
        }
        input.Margin = new Padding(3, input.Margin.Top, input.Margin.Right, input.Margin.Bottom);
        fields.Controls.Add(input, 1, row);
        if (action is null)
            fields.SetColumnSpan(input, 2);
        else
            fields.Controls.Add(action, 2, row);
    }

    private static void AddSection(TableLayoutPanel fields, TableLayoutPanel section)
    {
        var row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(section, 0, row);
        fields.SetColumnSpan(section, 3);
    }

    private static TextBox CreateInput(string name, string accessibleName, string placeholder = "", bool masked = false) => new()
    {
        Name = name,
        AccessibleName = accessibleName,
        PlaceholderText = placeholder,
        UseSystemPasswordChar = masked,
        Anchor = AnchorStyles.Left | AnchorStyles.Right
    };

    private static Button CreateButton(string name, string text, EventHandler? click = null)
    {
        var button = new Button
        {
            Name = name,
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left,
            Padding = new Padding(6, 1, 6, 1)
        };
        if (click is not null)
            button.Click += click;
        return button;
    }

    private void SwitchFields()
    {
        credentialsFields.Visible = kind == AccountKind.Credentials;
        extractionFields.Visible = kind == AccountKind.Extraction;
        RefreshDefaultNote();
        SetFeedback("");
        RefreshTotp();
    }

    private void RefreshDefaultNote()
    {
        if (id is not null || noteManuallyEdited)
            return;

        var website = kind == AccountKind.Extraction ? Extraction.ParseWebsite(extractionUrl.Text.Trim()) : null;
        settingDefaultNote = true;
        noteInput.Text = website?.Host.Trim('[', ']') ?? "";
        settingDefaultNote = false;
    }

    private void RefreshTotp()
    {
        var secret = totpSecret.Text;
        totp = kind == AccountKind.Credentials ? TwoFactor.ParseSecret(secret) : null;
        lastSecond = lastStep = long.MinValue;
        copyCodeButton.Enabled = totp is not null;
        if (totp is null)
        {
            timer.Stop();
            liveCode.Text = "------";
            codeStatus.Text = string.IsNullOrWhiteSpace(secret) ? "输入密钥后自动生成" : "Base32 密钥格式无效";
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
            liveCode.Text = totp.ComputeTotp(now.UtcDateTime);
        }
        codeStatus.Text = $"{totp.RemainingSeconds(now.UtcDateTime)} 秒后刷新";
    }

    private void Save(object? sender, EventArgs e)
    {
        var note = noteInput.Text.Trim();
        if (note.Length == 0)
        {
            SetFeedback("请输入备注。", error: true);
            noteInput.Focus();
            return;
        }

        AccountDetails details;
        if (kind == AccountKind.Credentials)
        {
            var user = username.Text.Trim();
            var secret = totpSecret.Text.Trim();
            if (user.Length == 0 || password.Text.Length == 0)
            {
                SetFeedback("请输入账号和密码。", error: true);
                (user.Length == 0 ? username : password).Focus();
                return;
            }
            if (totp is null)
            {
                SetFeedback("请输入有效的 Base32 2FA 密钥。", error: true);
                totpSecret.Focus();
                return;
            }

            details = new Credentials(user, password.Text, secret);
        }
        else
        {
            var code = extractionCode.Text.Trim();
            var url = extractionUrl.Text.Trim();
            if (code.Length == 0 || Extraction.ParseWebsite(url) is null)
            {
                SetFeedback("请输入提取码和完整的 HTTP 或 HTTPS 网址。", error: true);
                (code.Length == 0 ? extractionCode : extractionUrl).Focus();
                return;
            }

            details = new Extraction(code, url);
        }

        decimal? purchaseAmount = null;
        var amountText = purchaseAmountInput.Text.Trim();
        if (amountText.Length > 0)
        {
            if (!decimal.TryParse(amountText, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount)
                || amount > PurchaseInfo.MaxAmount || decimal.Round(amount, 2) != amount)
            {
                SetFeedback("购买金额请输入非负数字，最多 13 位整数和 2 位小数，或留空。", error: true);
                purchaseAmountInput.Focus();
                return;
            }
            purchaseAmount = amount;
        }

        try
        {
            SavedId = store.Save(id, details, new PurchaseInfo(purchaseDatePicker.SelectedDate, purchaseAmount), note);
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or InvalidOperationException)
        {
            SetFeedback("保存失败。请检查本地数据库是否可写，已有账号请重新打开后再试。", error: true);
        }
    }

    private void CopyTotp(object? sender, EventArgs e)
    {
        UpdateTotp();
        if (totp is not null)
            Copy(liveCode.Text, "验证码");
    }

    private void Copy(string text, string field)
    {
        if (text.Length == 0)
        {
            SetFeedback($"没有可复制的{field}。", error: true);
            return;
        }

        try
        {
            Clipboard.SetText(text);
            SetFeedback($"已复制{field}。");
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            SetFeedback("无法写入剪贴板，请重试。", error: true);
        }
    }

    private void OpenWebsite(object? sender, EventArgs e)
    {
        var uri = Extraction.ParseWebsite(extractionUrl.Text.Trim());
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

    private void ClearError()
    {
        if (feedbackIsError)
            SetFeedback("");
    }

    private void SetFeedback(string text, bool error = false)
    {
        feedbackIsError = error;
        feedback.ForeColor = error && !SystemInformation.HighContrast ? Color.Firebrick : SystemColors.ControlText;
        feedback.Text = text;
    }
}
