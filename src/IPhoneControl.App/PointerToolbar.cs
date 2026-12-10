namespace IPhoneControl.App;

// Keep actions and calibration in separate wrapping rows. Auto-sized table rows
// grow vertically rather than adding scrollbars over a clipped Align button.
internal sealed class PointerToolbar : TableLayoutPanel
{
    private readonly FlowLayoutPanel actions = NewRow();
    private readonly FlowLayoutPanel calibration = NewRow();
    public PointerToolbar()
    {
        Dock = DockStyle.Fill;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ColumnCount = 1; RowCount = 2;
        Margin = Padding.Empty;
        Padding = new Padding(8, 4, 8, 4);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(actions, 0, 0);
        Controls.Add(calibration, 0, 1);
    }
    public void SetControls(Control[] actionControls, Control[] calibrationControls)
    {
        actions.Controls.AddRange(actionControls);
        calibration.Controls.AddRange(calibrationControls);
    }
    private static FlowLayoutPanel NewRow() => new()
    {
        Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = true, AutoScroll = false, Margin = Padding.Empty, Padding = Padding.Empty
    };
}
