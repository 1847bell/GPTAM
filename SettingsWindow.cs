using System.Globalization;
using Microsoft.Data.Sqlite;

namespace GPTAM;

internal sealed class SettingsWindow : Form
{
    private readonly AccountStore store;
    private readonly TextBox retention = new() { Name = "RetentionDays", AccessibleName = "归档保留天数", Width = 130 };
    private readonly Label status = new() { AutoSize = true, ForeColor = Color.Firebrick };

    internal SettingsWindow(AccountStore store)
    {
        this.store = store;
        Text = "设置";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            ColumnCount = 1, MinimumSize = new Size(380, 0), Padding = new Padding(18)
        };
        var label = new Label { Text = "归档保留天数", AutoSize = true };
        layout.Controls.Add(label);
        layout.Controls.Add(retention);
        layout.Controls.Add(new Label { Text = "设为 0 可关闭归档自动删除。", AutoSize = true });
        layout.Controls.Add(status);

        var save = new Button { Text = "保存设置", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        var delete = new Button { Text = "删除数据库文件", AutoSize = true };
        var actions = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0)
        };
        actions.Controls.AddRange([save, cancel, delete]);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) => SaveSettings();
        delete.Click += (_, _) => DeleteDatabase();
        retention.TextChanged += (_, _) => status.Text = "";

        try
        {
            retention.Text = store.ArchiveRetentionDays().ToString(CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            retention.Enabled = save.Enabled = false;
            status.Text = "无法读取归档设置。";
        }
    }

    internal bool DatabaseDeleted { get; private set; }

    private void SaveSettings()
    {
        if (!int.TryParse(retention.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days))
        {
            status.Text = "请输入大于或等于 0 的整数天数。";
            return;
        }

        try
        {
            store.SetArchiveRetentionDays(days);
            DialogResult = DialogResult.OK;
        }
        catch (SqliteException)
        {
            status.Text = "无法保存设置，请检查数据库是否可写。";
        }
    }

    private void DeleteDatabase()
    {
        if (MessageBox.Show(this, "删除数据库文件并退出程序，此操作方便您卸载软件或初始化数据库，该操作不可回退",
                "删除数据库文件", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            != DialogResult.OK)
            return;

        try
        {
            store.DeleteDatabase();
            DatabaseDeleted = true;
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = "无法删除数据库，请关闭正在使用该文件的程序并检查权限。";
        }
    }
}
