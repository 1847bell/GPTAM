using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

namespace GPTAM;

internal sealed class FinanceView : UserControl
{
    private const string AccountHeading = "账号/备注";

    private readonly CalendarPicker FromDate = new("开始日期", "不限") { Name = nameof(FromDate) };
    private readonly CalendarPicker ThroughDate = new("结束日期", "不限") { Name = nameof(ThroughDate) };
    private readonly Button ExportButton = new() { Name = nameof(ExportButton), Text = "导出 Excel", AutoSize = true, Enabled = false };
    private readonly DataGridView Purchases = new()
    {
        Name = nameof(Purchases),
        AccessibleName = "购买记录",
        Dock = DockStyle.Fill,
        BackgroundColor = SystemColors.Window,
        ReadOnly = true,
        VirtualMode = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false
    };
    private readonly Label EmptyPurchases = new()
    {
        Name = nameof(EmptyPurchases), Text = "没有符合条件的购买记录", AutoSize = true, Visible = false,
        BackColor = SystemColors.Window, ForeColor = SystemColors.GrayText
    };
    private readonly Label Totals = new() { Name = nameof(Totals), AutoSize = true, Dock = DockStyle.Fill };
    private readonly Label FinanceError = new()
    {
        Name = nameof(FinanceError), AutoSize = true, Dock = DockStyle.Fill, Visible = false,
        ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.Firebrick
    };

    private AccountStore? store;
    private IReadOnlyList<PurchaseEntry> rows = [];

    internal FinanceView()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;

        var filters = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
        filters.Controls.Add(CreateDateFilter("开始日期", FromDate));
        filters.Controls.Add(CreateDateFilter("结束日期", ThroughDate));
        filters.Controls.Add(ExportButton);

        Purchases.Columns.AddRange(
            CreateColumn(AccountHeading, 34, 92),
            CreateColumn("类型", 14, 66),
            CreateColumn("购买日期", 16, 96),
            CreateColumn("金额", 22, 96, DataGridViewContentAlignment.MiddleRight),
            CreateColumn("状态", 14, 58));
        Purchases.CellValueNeeded += PurchaseValueNeeded;

        var gridPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        gridPanel.Controls.Add(Purchases);
        gridPanel.Controls.Add(EmptyPurchases);
        EmptyPurchases.BringToFront();
        gridPanel.Layout += (_, _) =>
        {
            var size = EmptyPurchases.PreferredSize;
            EmptyPurchases.Location = new Point((gridPanel.ClientSize.Width - size.Width) / 2,
                (gridPanel.ClientSize.Height - size.Height) / 2);
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(filters, 0, 0);
        layout.Controls.Add(gridPanel, 0, 1);
        layout.Controls.Add(Totals, 0, 2);
        layout.Controls.Add(new Label
        {
            Text = "筛选包含起止日期。清除两端日期后，也会显示未填写购买日期的记录。",
            AutoSize = true,
            Dock = DockStyle.Fill
        }, 0, 3);
        layout.Controls.Add(FinanceError, 0, 4);
        Controls.Add(layout);

        FromDate.SelectedDateChanged += (_, _) => LoadRows();
        ThroughDate.SelectedDateChanged += (_, _) => LoadRows();
        ExportButton.Click += Export;
    }

    private static FlowLayoutPanel CreateDateFilter(string caption, CalendarPicker picker)
    {
        var filter = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        filter.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left });
        filter.Controls.Add(picker);
        return filter;
    }

    private static DataGridViewTextBoxColumn CreateColumn(string heading, float fillWeight, int minimumWidth,
        DataGridViewContentAlignment alignment = DataGridViewContentAlignment.MiddleLeft) => new()
    {
        HeaderText = heading,
        FillWeight = fillWeight,
        MinimumWidth = minimumWidth,
        SortMode = DataGridViewColumnSortMode.NotSortable,
        DefaultCellStyle = new DataGridViewCellStyle { Alignment = alignment }
    };

    private void PurchaseValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        var purchase = rows[e.RowIndex];
        e.Value = e.ColumnIndex switch
        {
            0 => purchase.Account.Name,
            1 => purchase.Account.KindName,
            2 => purchase.DateText,
            3 => purchase.AmountText,
            4 => purchase.StatusText,
            _ => null
        };
    }

    internal void Refresh(AccountStore accountStore)
    {
        if (store is null)
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            FromDate.SelectedDate = new DateOnly(today.Year, today.Month, 1);
            ThroughDate.SelectedDate = today;
        }

        store = accountStore;
        LoadRows();
    }

    private void LoadRows()
    {
        if (store is null)
            return;

        var from = FromDate.SelectedDate;
        var through = ThroughDate.SelectedDate;
        if (from > through)
        {
            DisplayRows([], "开始日期不能晚于结束日期。");
            return;
        }

        try
        {
            DisplayRows(store.ListPurchases(from, through));
        }
        catch (SqliteException)
        {
            DisplayRows([], "无法读取购买记录。");
        }
    }

    private void DisplayRows(IReadOnlyList<PurchaseEntry> purchases, string? error = null)
    {
        // WinForms can request the current cell's old value while clearing it.
        Purchases.CurrentCell = null;
        rows = purchases;
        Purchases.RowCount = rows.Count;
        Purchases.ClearSelection();
        Purchases.Invalidate();
        EmptyPurchases.Visible = rows.Count == 0 && error is null;
        Totals.Text = error is null ? $"共 {rows.Count} 条购买记录    合计 {rows.Sum(row => row.Amount ?? 0):0.00}" : "";
        Totals.Visible = error is null;
        ExportButton.Enabled = rows.Count > 0;
        SetError(error);
    }

    private void SetError(string? message)
    {
        FinanceError.Text = message ?? "";
        FinanceError.Visible = message is not null;
    }

    private void Export(object? sender, EventArgs e)
    {
        var exportRows = rows;
        ExportButton.Enabled = false;
        SetError(null);
        try
        {
            using var dialog = new SaveFileDialog
            {
                Title = "导出财务统计",
                FileName = $"GPTAM-财务统计-{DateTime.Today.ToString(PurchaseInfo.DateFormat, CultureInfo.InvariantCulture)}.xlsx",
                DefaultExt = "xlsx",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            using var stream = dialog.OpenFile();
            WriteWorkbook(stream, exportRows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetError("无法保存 Excel 文件，请检查路径权限，或关闭已打开的同名文件。");
        }
        finally
        {
            ExportButton.Enabled = rows.Count > 0;
        }
    }

    private static void WriteWorkbook(Stream output, IReadOnlyList<PurchaseEntry> purchases)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("财务统计");
        string[] headings = [AccountHeading, "类型", "购买日期", "购买金额", "状态"];
        for (int column = 0; column < headings.Length; column++)
            sheet.Cell(1, column + 1).Value = headings[column];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Column(1).Width = 34;
        sheet.Column(2).Width = 14;
        sheet.Column(3).Width = 15;
        sheet.Column(4).Width = 20;
        sheet.Column(5).Width = 12;
        sheet.Column(3).Style.DateFormat.Format = PurchaseInfo.DateFormat;
        sheet.Column(4).Style.NumberFormat.Format = "0.00";

        int row = 2;
        foreach (var purchase in purchases)
        {
            sheet.Cell(row, 1).Value = purchase.Account.Name;
            sheet.Cell(row, 2).Value = purchase.Account.KindName;
            if (purchase.Date is DateOnly date)
                sheet.Cell(row, 3).Value = date.Year >= 1900 ? (XLCellValue)date.ToDateTime(TimeOnly.MinValue) : purchase.DateText;
            if (purchase.Amount is decimal amount)
                sheet.Cell(row, 4).Value = (double)amount;
            sheet.Cell(row, 5).Value = purchase.StatusText;
            row++;
        }
        sheet.SheetView.FreezeRows(1);
        workbook.SaveAs(output);
    }
}
