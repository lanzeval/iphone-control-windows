using IPhoneControl.App;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        int passed = 0;
        foreach (float fontSize in new[] { 10f, 12f })
        {
            using var form = new Form { Font = new Font("Segoe UI", fontSize), ClientSize = new Size(800, 500) };
            var host = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            host.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var toolbar = new PointerToolbar();
            Button Button(string text) { var b = new Button { Text = text, AutoSize = true }; AppTheme.StyleButton(b); return b; }
            var gain = new NumericUpDown { Minimum = 0.1m, Maximum = 8, Value = 1, DecimalPlaces = 2, Width = 74, Margin = new Padding(4, 8, 0, 0) };
            var align = Button("Align pointer");
            toolbar.SetControls([Button("Move pointer"), Button("Tap")], [new Label { Text = "Gain", AutoSize = true, Padding = new Padding(10, 10, 0, 0) }, gain, align]);
            host.Controls.Add(new Panel(), 0, 0); host.Controls.Add(toolbar, 0, 1); form.Controls.Add(host);
            // No Show, activation, screenshots, phone or controller instance.
            foreach (int width in new[] { 800, 480, 360, 280, 480, 800 })
            {
                form.ClientSize = new Size(width, 500);
                for (int i = 0; i < 4; i++) { form.PerformLayout(); host.PerformLayout(); toolbar.PerformLayout(); foreach (Control row in toolbar.Controls) row.PerformLayout(); }
                foreach (FlowLayoutPanel row in toolbar.Controls)
                {
                    Require(!row.HorizontalScroll.Visible && !row.VerticalScroll.Visible, "Unexpected toolbar scrollbar");
                    Require(row.Bottom <= toolbar.ClientSize.Height - toolbar.Padding.Bottom, "Row clipped vertically");
                    foreach (Control c in row.Controls)
                        Require(c.Left >= 0 && c.Top >= 0 && c.Right <= row.ClientSize.Width && c.Bottom <= row.ClientSize.Height,
                            $"Control {c.Text} clipped at width {width}, font {fontSize}: {c.Bounds} in {row.ClientSize}");
                }
                Require(align.Parent != null && gain.Parent == align.Parent, "Calibration controls split unexpectedly");
                Console.WriteLine($"PASS pointer toolbar fits width {width}, font {fontSize}, repeated layout without scrollbars"); passed++;
            }
        }
        Console.WriteLine($"All {passed} hidden layout checks passed. No windows were shown or user/phone input sent.");
        return 0;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
