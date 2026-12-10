using System.Runtime.CompilerServices;

namespace IPhoneControl.App;

/// <summary>Shared presentation only; no device, session or permission state.</summary>
internal static class AppTheme
{
    public static readonly Color Background = Color.FromArgb(16, 21, 29);
    public static readonly Color Surface = Color.FromArgb(24, 33, 44);
    public static readonly Color Raised = Color.FromArgb(32, 44, 58);
    public static readonly Color Border = Color.FromArgb(48, 64, 82);
    public static readonly Color Foreground = Color.FromArgb(237, 243, 250);
    public static readonly Color Muted = Color.FromArgb(167, 183, 202);
    public static readonly Color Accent = Color.FromArgb(128, 186, 255);
    public static readonly Color AccentText = Color.FromArgb(16, 34, 55);
    public static readonly Color Success = Color.FromArgb(142, 217, 177);

    private static readonly ConditionalWeakTable<TabControl, object> StyledTabs = new();
    private static readonly ConditionalWeakTable<Button, object> StyledButtons = new();
    private static readonly ConditionalWeakTable<CheckBox, object> StyledChecks = new();

    public static void StyleButton(Button button, bool primary = false, bool compact = false)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Accent : Raised;
        button.ForeColor = primary ? AccentText : Foreground;
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(159, 204, 255) : Color.FromArgb(43, 59, 78);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(99, 163, 237) : Color.FromArgb(51, 70, 93);
        button.MinimumSize = new Size(button.MinimumSize.Width, Math.Max(button.MinimumSize.Height, compact ? 32 : 36));
        if (!StyledButtons.TryGetValue(button, out _))
        {
            StyledButtons.Add(button, new object());
            button.Paint += PaintDisabledButton;
        }
    }

    private static void PaintDisabledButton(object? sender, PaintEventArgs e)
    {
        if (sender is not Button button || button.Enabled) return;
        // WinForms' native disabled text can become almost black on a dark flat
        // button. Repaint presentation only; Enabled and all input behavior stay
        // untouched. Disabled primary actions intentionally lose their accent.
        var bounds = button.ClientRectangle;
        using (var background = new SolidBrush(Surface)) e.Graphics.FillRectangle(background, bounds);
        if (bounds.Width < 2 || bounds.Height < 2) return;
        if (button.FlatAppearance.BorderSize > 0)
        {
            using var border = new Pen(Border, button.FlatAppearance.BorderSize);
            e.Graphics.DrawRectangle(border, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
        }
        var textBounds = new Rectangle(bounds.Left + button.Padding.Left + 6, bounds.Top + button.Padding.Top + 3,
            Math.Max(1, bounds.Width - button.Padding.Horizontal - 12),
            Math.Max(1, bounds.Height - button.Padding.Vertical - 6));
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping;
        flags |= button.TextAlign switch
        {
            ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => TextFormatFlags.HorizontalCenter,
            ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => TextFormatFlags.Right,
            _ => TextFormatFlags.Left
        };
        if (!button.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        else if (!SystemInformation.MenuAccessKeysUnderlined && (Control.ModifierKeys & Keys.Alt) == 0) flags |= TextFormatFlags.HidePrefix;
        if (button.RightToLeft == RightToLeft.Yes) flags |= TextFormatFlags.RightToLeft;
        int textHeight = Math.Min(textBounds.Height,
            TextRenderer.MeasureText(e.Graphics, button.Text, button.Font, new Size(textBounds.Width, int.MaxValue), flags).Height);
        textBounds.Y += button.TextAlign switch
        {
            ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight => (textBounds.Height - textHeight) / 2,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => textBounds.Height - textHeight,
            _ => 0
        };
        textBounds.Height = textHeight;
        TextRenderer.DrawText(e.Graphics, button.Text, button.Font, textBounds, Muted, flags);
    }

    private static void PaintDisabledCheckBox(object? sender, PaintEventArgs e)
    {
        if (sender is not CheckBox check || check.Enabled || check.Appearance != Appearance.Normal) return;
        var bounds = check.ClientRectangle;
        var backgroundColor = check.BackColor.A == 0 ? check.Parent?.BackColor ?? Surface : check.BackColor;
        using (var background = new SolidBrush(backgroundColor)) e.Graphics.FillRectangle(background, bounds);
        int glyphSize = Math.Max(10, (int)Math.Round(14 * check.DeviceDpi / 96f));
        int gap = Math.Max(5, (int)Math.Round(7 * check.DeviceDpi / 96f));
        int inset = Math.Max(1, (int)Math.Round(2 * check.DeviceDpi / 96f));
        bool right = check.CheckAlign is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight;
        if (check.RightToLeft == RightToLeft.Yes) right = !right;
        int glyphX = right ? bounds.Right - check.Padding.Right - glyphSize - inset : bounds.Left + check.Padding.Left + inset;
        int glyphY = check.CheckAlign switch
        {
            ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => bounds.Top + check.Padding.Top + inset,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => bounds.Bottom - check.Padding.Bottom - glyphSize - inset,
            _ => bounds.Top + (bounds.Height - glyphSize) / 2
        };
        var glyph = new Rectangle(glyphX, glyphY, glyphSize, glyphSize);
        using (var fill = new SolidBrush(Raised)) e.Graphics.FillRectangle(fill, glyph);
        using (var border = new Pen(Muted)) e.Graphics.DrawRectangle(border, glyph);
        if (check.CheckState == CheckState.Checked)
        {
            using var mark = new Pen(Muted, Math.Max(2, check.DeviceDpi / 48f))
            {
                StartCap = System.Drawing.Drawing2D.LineCap.Round,
                EndCap = System.Drawing.Drawing2D.LineCap.Round,
                LineJoin = System.Drawing.Drawing2D.LineJoin.Round
            };
            e.Graphics.DrawLines(mark, new[] { new Point(glyph.Left + glyphSize / 5, glyph.Top + glyphSize / 2),
                new Point(glyph.Left + glyphSize * 2 / 5, glyph.Top + glyphSize * 3 / 4),
                new Point(glyph.Left + glyphSize * 4 / 5, glyph.Top + glyphSize / 4) });
        }
        else if (check.CheckState == CheckState.Indeterminate)
        {
            using var mark = new SolidBrush(Muted);
            e.Graphics.FillRectangle(mark, Rectangle.Inflate(glyph, -glyphSize / 4, -glyphSize / 4));
        }
        var textBounds = new Rectangle(right ? bounds.Left + check.Padding.Left : glyph.Right + gap,
            bounds.Top + check.Padding.Top, Math.Max(1, bounds.Width - check.Padding.Horizontal - glyphSize - gap - inset),
            Math.Max(1, bounds.Height - check.Padding.Vertical));
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping;
        flags |= check.TextAlign switch
        {
            ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => TextFormatFlags.HorizontalCenter,
            ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => TextFormatFlags.Right,
            _ => TextFormatFlags.Left
        };
        if (!check.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
        else if (!SystemInformation.MenuAccessKeysUnderlined && (Control.ModifierKeys & Keys.Alt) == 0) flags |= TextFormatFlags.HidePrefix;
        if (check.RightToLeft == RightToLeft.Yes) flags |= TextFormatFlags.RightToLeft;
        int textHeight = Math.Min(textBounds.Height,
            TextRenderer.MeasureText(e.Graphics, check.Text, check.Font, new Size(textBounds.Width, int.MaxValue), flags).Height);
        textBounds.Y += check.TextAlign switch
        {
            ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight => (textBounds.Height - textHeight) / 2,
            ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => textBounds.Height - textHeight,
            _ => 0
        };
        textBounds.Height = textHeight;
        TextRenderer.DrawText(e.Graphics, check.Text, check.Font, textBounds, Muted, flags);
    }

    public static void StyleInput(Control control)
    {
        switch (control)
        {
            case TextBoxBase text:
                text.BackColor = Surface;
                text.ForeColor = Foreground;
                if (text.BorderStyle == BorderStyle.Fixed3D) text.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ComboBox combo:
                combo.BackColor = Raised;
                combo.ForeColor = Foreground;
                combo.FlatStyle = FlatStyle.Flat;
                break;
            case NumericUpDown number:
                number.BackColor = Raised;
                number.ForeColor = Foreground;
                number.BorderStyle = BorderStyle.FixedSingle;
                break;
        }
    }

    public static void Apply(Control root)
    {
        if (root is Button button) StyleButton(button);
        if (root is CheckBox check && !StyledChecks.TryGetValue(check, out _))
        {
            StyledChecks.Add(check, new object());
            check.Paint += PaintDisabledCheckBox;
        }
        StyleInput(root);
        if (root is TabControl tabs && !StyledTabs.TryGetValue(tabs, out _))
        {
            StyledTabs.Add(tabs, new object());
            tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            tabs.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= tabs.TabPages.Count) return;
                bool selected = e.Index == tabs.SelectedIndex;
                using var brush = new SolidBrush(selected ? Raised : Surface);
                e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
                    selected ? Foreground : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (selected)
                {
                    using var pen = new Pen(Accent, 2);
                    e.Graphics.DrawLine(pen, e.Bounds.Left + 8, e.Bounds.Bottom - 2, e.Bounds.Right - 8, e.Bounds.Bottom - 2);
                    if (tabs.Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.Bounds, -4, -4), Foreground, Raised);
                }
            };
        }
        foreach (Control child in root.Controls) Apply(child);
    }
}
