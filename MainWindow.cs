using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GPTAM;

internal sealed class MainWindow : Form
{
    private readonly AccountStore store;
    private readonly TabControl views = new() { Dock = DockStyle.Fill };
    private readonly TabPage activePage = new("账号");
    private readonly TabPage archivePage = new("已归档");
    private readonly TabPage financePage = new("财务统计");
    private readonly FinanceView finance = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel accountPanel = new() { Dock = DockStyle.Fill, Padding = new Padding(8) };
    private readonly ListView accounts = new()
    {
        Name = "Accounts", AccessibleName = "已保存账号", Dock = DockStyle.Fill, View = View.Details,
        FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable
    };
    private readonly Label status = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label archiveNotice = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button add = new() { Text = "新增账号", AutoSize = true };
    private readonly Button settings = new() { Text = "设置", AutoSize = true };
    private readonly Button archive = new() { Text = "归档", AutoSize = true };
    private readonly Button restore = new() { Text = "移出归档", AutoSize = true };
    private readonly Button delete = new() { Text = "删除", AutoSize = true };
    private readonly Button details = new() { Text = "查看详情", AutoSize = true };
    private readonly Icon appIcon;
    private readonly Bitmap githubIcon;
    private readonly ToolTip toolTip = new();

    internal MainWindow(AccountStore store)
    {
        this.store = store;
        Text = "GPTAM";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(790, 540);
        MinimumSize = new Size(660, 390);

        var assembly = typeof(MainWindow).Assembly;
        using (var iconStream = assembly.GetManifestResourceStream("GPTAM.Icon")!)
            appIcon = new Icon(iconStream);
        using (var imageStream = assembly.GetManifestResourceStream("GPTAM.GitHubMark")!)
        using (var mark = new Bitmap(imageStream))
        {
            githubIcon = new Bitmap(20, 20);
            using var graphics = Graphics.FromImage(githubIcon);
            using var colors = new System.Drawing.Imaging.ImageAttributes();
            colors.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix
            {
                Matrix00 = 0, Matrix11 = 0, Matrix22 = 0,
                Matrix40 = SystemColors.ControlText.R / 255f,
                Matrix41 = SystemColors.ControlText.G / 255f,
                Matrix42 = SystemColors.ControlText.B / 255f
            });
            graphics.DrawImage(mark, new Rectangle(0, 0, 20, 20), 0, 0, mark.Width, mark.Height,
                GraphicsUnit.Pixel, colors);
        }
        Icon = appIcon;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 6), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var header = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Label { Text = "账号管理器", AutoSize = true, Anchor = AnchorStyles.Left,
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold) }, 0, 0);
        header.Controls.Add(ButtonRow(add, settings), 1, 0);
        layout.Controls.Add(header, 0, 0);

        accounts.Columns.Add("账号/备注");
        accounts.Columns.Add("类型", 112);
        accounts.SizeChanged += (_, _) => SizeAccountColumns();
        accounts.SelectedIndexChanged += (_, _) => EnableAccountActions();
        accounts.ItemActivate += (_, _) => OpenSelectedAccount();
        accountPanel.ColumnCount = 1;
        accountPanel.RowCount = 3;
        accountPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accountPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        accountPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        accountPanel.Controls.Add(archiveNotice, 0, 0);
        accountPanel.Controls.Add(accounts, 0, 1);
        var actions = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.Controls.Add(status, 0, 0);
        actions.Controls.Add(ButtonRow(details, delete, restore, archive), 1, 0);
        accountPanel.Controls.Add(actions, 0, 2);
        activePage.Controls.Add(accountPanel);
        financePage.Controls.Add(finance);
        views.TabPages.AddRange([activePage, archivePage, financePage]);
        views.SelectedIndex = 0;
        layout.Controls.Add(views, 0, 1);

        var github = new Button
        {
            AccessibleName = "GitHub 项目仓库", Image = githubIcon, Size = new Size(30, 28), Cursor = Cursors.Hand,
            FlatStyle = FlatStyle.Flat, Margin = Padding.Empty
        };
        github.FlatAppearance.BorderSize = 0;
        github.Click += (_, _) => OpenGitHub();
        toolTip.SetToolTip(github, "GitHub 项目仓库");
        var footer = ButtonRow(github, new Label
        {
            Text = "Copyright(C) 2026 Alex Niu", AutoSize = true, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 4, 0)
        });
        footer.Anchor = AnchorStyles.Right;
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);

        details.Click += (_, _) => OpenSelectedAccount();
        add.Click += (_, _) => ShowEditor();
        settings.Click += (_, _) => OpenSettings();
        archive.Click += (_, _) => ArchiveSelected();
        restore.Click += (_, _) =>
        {
            if (ShowingArchive && SelectedAccount is { } account)
                UpdateAccount(() => store.Restore(account.Id), "已移出归档，可在「账号」中查看。");
        };
        delete.Click += (_, _) => DeleteSelectedArchive();

        try
        {
            store.Initialize(DateOnly.FromDateTime(DateTime.Today));
            SwitchAccountView();
            views.SelectedIndexChanged += (_, _) => SwitchAccountView();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            add.Enabled = settings.Enabled = views.Enabled = false;
            status.Text = "无法打开本地账号数据库。请检查文件权限后重新启动。";
        }
    }

    private bool ShowingArchive => views.SelectedTab == archivePage;
    private AccountSummary? SelectedAccount => accounts.SelectedItems.Count == 1 ? accounts.SelectedItems[0].Tag as AccountSummary : null;

    private static FlowLayoutPanel ButtonRow(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = Padding.Empty
        };
        row.Controls.AddRange(controls);
        return row;
    }

    private void SizeAccountColumns()
    {
        int typeWidth = LogicalToDeviceUnits(112);
        accounts.Columns[0].Width = Math.Max(80, accounts.ClientSize.Width - typeWidth - SystemInformation.VerticalScrollBarWidth);
        accounts.Columns[1].Width = typeWidth;
    }

    private void SwitchAccountView()
    {
        var page = views.SelectedTab;
        if (page is null)
            return;
        add.Visible = page == activePage;
        if (page == financePage)
        {
            finance.Refresh(store);
            return;
        }

        if (accountPanel.Parent != page)
            page.Controls.Add(accountPanel);
        archive.Visible = !ShowingArchive;
        restore.Visible = delete.Visible = ShowingArchive;
        archiveNotice.Text = ShowingArchive ? GetArchiveNotice() : "双击列表中的条目查看详情。";
        RefreshAccounts();
    }

    private string GetArchiveNotice()
    {
        try
        {
            int days = store.ArchiveRetentionDays();
            return days == 0 ? "已关闭归档自动删除。" : $"归档超过 {days} 天的账号会在当天首次启动时删除。";
        }
        catch (SqliteException)
        {
            return "无法读取归档设置。";
        }
    }

    private bool RefreshAccounts(long? selectedId = null)
    {
        accounts.BeginUpdate();
        try
        {
            accounts.Items.Clear();
            var entries = store.List(ShowingArchive);
            foreach (var entry in entries)
            {
                var row = new ListViewItem([entry.Name, entry.KindName]) { Tag = entry };
                accounts.Items.Add(row);
                if (entry.Id == selectedId)
                {
                    row.Selected = row.Focused = true;
                    row.EnsureVisible();
                }
            }
            status.Text = entries.Count == 0
                ? ShowingArchive ? "还没有已归档账号" : "还没有保存账号"
                : $"共 {entries.Count} 条{(ShowingArchive ? "已归档" : "")}账号";
            return true;
        }
        catch (SqliteException)
        {
            status.Text = "无法读取账号列表。";
            return false;
        }
        finally
        {
            accounts.EndUpdate();
            EnableAccountActions();
        }
    }

    private void EnableAccountActions() => details.Enabled = archive.Enabled = restore.Enabled = delete.Enabled = SelectedAccount is not null;

    private void OpenSelectedAccount()
    {
        if (SelectedAccount is { } account)
            ShowEditor(account);
    }

    private void ShowEditor(AccountSummary? account = null)
    {
        try
        {
            var record = account is null ? null : store.Read(account.Id);
            if (account is not null && record is null)
            {
                RefreshAccounts();
                status.Text = "这条账号已不存在。";
                return;
            }

            using var editor = new AccountWindow(store, account?.Id, record?.Details, record?.Purchase ?? default, record?.Note ?? "");
            if (editor.ShowDialog(this) == DialogResult.OK)
                RefreshAccounts(editor.SavedId);
        }
        catch (Exception ex) when (ex is SqliteException or CryptographicException or JsonException)
        {
            status.Text = "无法读取账号。请确认当前 Windows 用户可以访问此数据库。";
        }
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsWindow(store);
        dialog.ShowDialog(this);
        if (dialog.DatabaseDeleted)
            Close();
        else if (ShowingArchive)
            archiveNotice.Text = GetArchiveNotice();
    }

    private void ArchiveSelected()
    {
        if (!ShowingArchive && SelectedAccount is { } account && Confirm("归档账号", $"确定将「{account.Name}」移到已归档？"))
            UpdateAccount(() => store.Archive(account.Id, DateOnly.FromDateTime(DateTime.Today)), "已归档，可在「已归档」中查看。");
    }

    private void DeleteSelectedArchive()
    {
        if (ShowingArchive && SelectedAccount is { } account && Confirm("删除归档账号", $"确定永久删除「{account.Name}」？此操作不可回退。"))
            UpdateAccount(() => store.DeleteArchived(account.Id), "已删除归档账号。");
    }

    private bool Confirm(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.OK;

    private void UpdateAccount(Func<bool> change, string success)
    {
        try
        {
            bool changed = change();
            if (RefreshAccounts())
                status.Text = changed ? success : "这条账号的状态已变更，请查看当前列表。";
        }
        catch (SqliteException)
        {
            status.Text = "无法更新账号列表。请切换视图后重试。";
        }
    }

    private void OpenGitHub()
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo("https://github.com/1847bell/GPTAM") { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "无法打开默认浏览器。", "GPTAM", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            toolTip.Dispose();
            appIcon.Dispose();
            githubIcon.Dispose();
        }
    }
}
