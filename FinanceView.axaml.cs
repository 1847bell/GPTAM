using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

namespace GPTAM;

public sealed partial class FinanceView : UserControl
{
    private AccountStore? store;
    private IReadOnlyList<PurchaseEntry> rows = [];
    private bool exporting;

    public FinanceView()
    {
        InitializeComponent();
        var calendarCulture = CultureInfo.GetCultureInfo("zh-CN");
        FromDate.Culture = ThroughDate.Culture = calendarCulture;
        FromDate.SelectedDateChanged += (_, _) => LoadRows();
        ThroughDate.SelectedDateChanged += (_, _) => LoadRows();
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
        rows = purchases;
        Purchases.ItemsSource = rows;
        EmptyPurchases.IsVisible = rows.Count == 0 && error is null;
        Totals.Text = error is null ? $"共 {rows.Count} 条购买记录    合计 {rows.Sum(row => row.Amount ?? 0):0.00}" : null;
        ExportButton.IsEnabled = rows.Count > 0 && !exporting;
        SetError(error);
    }

    private void SetError(string? message)
    {
        FinanceError.Text = message;
        FinanceError.IsVisible = message is not null;
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        var exportRows = rows;
        exporting = true;
        ExportButton.IsEnabled = false;
        SetError(null);
        try
        {
            var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出财务统计",
                SuggestedFileName = $"GPTAM-财务统计-{DateTime.Today.ToString(PurchaseInfo.DateFormat, CultureInfo.InvariantCulture)}.xlsx",
                DefaultExtension = "xlsx",
                FileTypeChoices = [new FilePickerFileType("Excel 工作簿") { Patterns = ["*.xlsx"] }]
            });
            if (file is null)
                return;

            using (file)
            await using (var stream = await file.OpenWriteAsync())
                WriteWorkbook(stream, exportRows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetError("无法保存 Excel 文件，请检查路径权限，或关闭已打开的同名文件。");
        }
        finally
        {
            exporting = false;
            ExportButton.IsEnabled = rows.Count > 0;
        }
    }

    private static void WriteWorkbook(Stream output, IReadOnlyList<PurchaseEntry> purchases)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("财务统计");
        string[] headings = ["账号 / 网站", "类型", "购买日期", "购买金额", "状态"];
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
