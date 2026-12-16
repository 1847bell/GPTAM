namespace GPTAM;

internal sealed class CalendarPicker : FlowLayoutPanel
{
    private readonly Button select = new() { Width = 126, Height = 28, Margin = new Padding(0, 0, 4, 0) };
    private readonly Button clear = new() { Text = "清除", AutoSize = true, Height = 28, Margin = Padding.Empty };
    private readonly string emptyText;
    private DateOnly? selectedDate;
    private MonthCalendar? calendar;
    private ToolStripDropDown? popup;

    internal CalendarPicker(string accessibleName, string emptyText)
    {
        this.emptyText = emptyText;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = Padding.Empty;
        select.AccessibleName = accessibleName;
        select.Click += (_, _) => ShowCalendar();
        clear.AccessibleName = $"清除{accessibleName}";
        clear.Click += (_, _) => SelectedDate = null;
        Controls.Add(select);
        Controls.Add(clear);
        UpdateButtons();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal DateOnly? SelectedDate
    {
        get => selectedDate;
        set
        {
            if (selectedDate == value)
                return;
            selectedDate = value;
            UpdateButtons();
            SelectedDateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal event EventHandler? SelectedDateChanged;

    private void UpdateButtons()
    {
        select.Text = (selectedDate?.ToString(PurchaseInfo.DateFormat, System.Globalization.CultureInfo.InvariantCulture)
            ?? emptyText) + "  ▾";
        clear.Enabled = selectedDate.HasValue;
    }

    private void ShowCalendar()
    {
        if (popup is null)
        {
            var calendarControl = new MonthCalendar { MaxSelectionCount = 1 };
            var dropDown = new ToolStripDropDown { Padding = Padding.Empty };
            dropDown.Items.Add(new ToolStripControlHost(calendarControl)
                { Margin = Padding.Empty, Padding = Padding.Empty });
            calendarControl.DateSelected += (_, e) =>
            {
                SelectedDate = DateOnly.FromDateTime(e.Start);
                dropDown.Close();
                select.Focus();
            };
            calendar = calendarControl;
            popup = dropDown;
        }

        var initial = selectedDate?.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        if (initial < calendar!.MinDate || initial > calendar.MaxDate)
            initial = DateTime.Today;
        calendar.SetDate(initial);
        popup.Show(select, new Point(0, select.Height));
        calendar.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            popup?.Dispose();
        base.Dispose(disposing);
    }
}
