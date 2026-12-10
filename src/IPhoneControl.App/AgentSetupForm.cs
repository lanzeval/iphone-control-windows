using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IPhoneControl.App;

/// <summary>Local, copy-only instructions. Opening this window never grants agent access.</summary>
internal sealed class AgentSetupForm : Form
{
    private readonly string executablePath = Path.Combine(AppContext.BaseDirectory, "iphone-control-agent.exe");
    private readonly ComboBox clients = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox pathMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Setup path mode" };
    private readonly TextBox steps = ReadOnlyText("Connection steps", false);
    private readonly TextBox setup = ReadOnlyText("MCP setup", true);
    private readonly TextBox prompt = ReadOnlyText("Agent connection prompt", false);
    private readonly TextBox cli = ReadOnlyText("Local command-line examples", true);
    private readonly Label pathExplanation = new() { Dock = DockStyle.Fill, ForeColor = AppTheme.Muted, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label setupTitle = new() { Dock = DockStyle.Fill, ForeColor = AppTheme.Muted, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label feedback = new() { Dock = DockStyle.Fill, ForeColor = AppTheme.Accent, TextAlign = ContentAlignment.MiddleLeft, AccessibleName = "Setup status" };
    private readonly List<Button> sectionButtons = [];
    private readonly List<Panel> sectionPages = [];
    private int selectedSection;
    private AgentSetupProfile? profile;

    public AgentSetupForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Agent setup · iPhone Control";
        Font = new Font("Segoe UI", 10);
        BackColor = AppTheme.Background;
        ForeColor = AppTheme.Foreground;
        Size = new Size(980, 760);
        MinimumSize = new Size(780, 620);
        StartPosition = FormStartPosition.CenterParent;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        heading.Controls.Add(new Label { Text = "Connect an AI agent", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 21, FontStyle.Bold), Margin = Padding.Empty }, 0, 0);
        heading.Controls.Add(new Label { Text = "Prepare the controller, connect your client, then give it the prompt.", Dock = DockStyle.Fill, ForeColor = AppTheme.Muted, Margin = Padding.Empty }, 0, 1);
        layout.Controls.Add(heading, 0, 0);

        var selection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Padding = new Padding(0, 8, 0, 8), Margin = Padding.Empty };
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
        selection.Controls.Add(new Label { Text = "Client", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = AppTheme.Muted }, 0, 0);
        clients.AccessibleName = "Agent client";
        clients.Items.AddRange(["Codex", "Hermes Agent", "Claude Desktop", "Claude Code"]);
        selection.Controls.Add(clients, 1, 0);
        var official = new LinkLabel { Text = "Official setup guide ↗", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, LinkColor = AppTheme.Accent, ActiveLinkColor = AppTheme.Foreground, VisitedLinkColor = AppTheme.Accent };
        official.LinkClicked += (_, _) =>
        {
            if (profile is null || !Uri.TryCreate(profile.SourceUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { feedback.Text = "Could not open the browser. The link is included in the copied instructions."; }
        };
        selection.Controls.Add(official, 3, 0);
        layout.Controls.Add(selection, 0, 1);

        var pathSelection = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 4, 0, 8), Margin = Padding.Empty };
        pathSelection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
        pathSelection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        pathSelection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathSelection.Controls.Add(new Label { Text = "Paths", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = AppTheme.Muted }, 0, 0);
        pathMode.Items.AddRange(["This PC · ready to use", "Shareable template"]);
        pathMode.SelectedIndex = 0;
        pathSelection.Controls.Add(pathMode, 1, 0);
        pathSelection.Controls.Add(new Label { Text = "Use a template for public guides or screenshots.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = AppTheme.Muted, Padding = new Padding(12, 0, 0, 0) }, 2, 0);
        layout.Controls.Add(pathSelection, 0, 2);

        var sections = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty, AccessibleName = "Agent setup sections" };
        sections.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        sections.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var navigation = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 5, Margin = Padding.Empty };
        for (int i = 0; i < 5; i++) navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        var pages = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Background, Margin = Padding.Empty };
        sections.Controls.Add(navigation, 0, 0);
        sections.Controls.Add(pages, 0, 1);
        void AddSection(Panel page)
        {
            int index = sectionPages.Count;
            sectionPages.Add(page);
            page.Visible = false;
            pages.Controls.Add(page);
            var button = new Button { Text = page.Text, Dock = DockStyle.Fill, Margin = new Padding(index == 0 ? 0 : 3, 0, index == 4 ? 0 : 3, 4), AccessibleName = page.Text, UseMnemonic = false, TabStop = index == 0 };
            button.Click += (_, _) => SelectSection(index);
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.KeyCode is Keys.Left or Keys.Right or Keys.Home or Keys.End) e.IsInputKey = true;
            };
            button.KeyDown += (_, e) =>
            {
                int next = e.KeyCode switch { Keys.Left => (index + 4) % 5, Keys.Right => (index + 1) % 5, Keys.Home => 0, Keys.End => 4, _ => -1 };
                if (next < 0) return;
                e.Handled = e.SuppressKeyPress = true;
                SelectSection(next, focusButton: true);
            };
            sectionButtons.Add(button);
            navigation.Controls.Add(button, index, 0);
        }
        var preparation = ReadOnlyText("Prepare the controller", false);
        preparation.Text = AgentSetupContent.Prerequisites.ReplaceLineEndings(Environment.NewLine);
        AddSection(TextPage("1 · Prepare", "Start here. This guide does not grant agent access or change your client settings.", preparation, null));

        var connection = NewPage("2 · Connect");
        var connectionLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(14), Margin = Padding.Empty };
        connectionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        connectionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        var instructions = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Padding = new Padding(0, 0, 12, 0), Margin = Padding.Empty };
        instructions.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        instructions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        instructions.Controls.Add(new Label { Text = "Connection steps", Dock = DockStyle.Fill, ForeColor = AppTheme.Muted, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        instructions.Controls.Add(steps, 0, 1);
        connectionLayout.Controls.Add(instructions, 0, 0);
        var configuration = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        configuration.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        configuration.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        configuration.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        configuration.Controls.Add(setupTitle, 0, 0);
        configuration.Controls.Add(setup, 0, 1);
        configuration.Controls.Add(CopyButton("Copy setup", () => setup.Text), 0, 2);
        connectionLayout.Controls.Add(configuration, 1, 0);
        connection.Controls.Add(connectionLayout);
        AddSection(connection);

        AddSection(TextPage("3 · Prompt", "Paste this into your agent after setting up the connection. It starts with a status-only check.", prompt,
            CopyButton("Copy prompt", () => prompt.Text)));
        AddSection(TextPage("Command line", "For agents with a terminal on this Windows PC. Run one action, inspect its result, then continue.", cli,
            CopyButton("Copy CLI examples", () => cli.Text)));
        var tools = ReadOnlyText("Available tools and troubleshooting", false);
        tools.Text = AgentSetupContent.ToolReference.ReplaceLineEndings(Environment.NewLine);
        AddSection(TextPage("Tools & help", "Use the same Windows account as the controller. This bridge uses local stdio MCP; there is no server URL.", tools, null));
        layout.Controls.Add(sections, 0, 3);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Controls.Add(pathExplanation, 0, 0);
        footer.SetColumnSpan(pathExplanation, 2);
        footer.Controls.Add(feedback, 0, 1);
        var close = new Button { Text = "Close", Anchor = AnchorStyles.Right, Size = new Size(104, 36), DialogResult = DialogResult.Cancel };
        close.Click += (_, _) => Close();
        footer.Controls.Add(close, 1, 1);
        CancelButton = close;
        layout.Controls.Add(footer, 0, 4);
        Controls.Add(layout);
        AppTheme.Apply(this);
        foreach (var copy in FindCopyButtons(this)) AppTheme.StyleButton(copy, primary: true);
        SelectSection(0);
        clients.SelectedIndexChanged += (_, _) => RefreshClient();
        pathMode.SelectedIndexChanged += (_, _) => RefreshClient();
        clients.SelectedIndex = 0;
        ResumeLayout(true);
        Shown += (_, _) =>
        {
            var available = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, available.Width), Math.Min(MinimumSize.Height, available.Height));
            if (Width > available.Width || Height > available.Height)
                Bounds = new Rectangle(available.Left, available.Top, Math.Min(Width, available.Width), Math.Min(Height, available.Height));
            clients.Focus();
        };
    }

    private void RefreshClient()
    {
        if (clients.SelectedIndex < 0) return;
        bool template = pathMode.SelectedIndex == 1;
        var guide = AgentSetupContent.CreateGuide((AgentClient)clients.SelectedIndex, executablePath, template);
        profile = guide.Profile;
        steps.Text = profile.Steps.ReplaceLineEndings(Environment.NewLine);
        setupTitle.Text = profile.SetupTitle;
        setup.Text = profile.SetupText.ReplaceLineEndings(Environment.NewLine);
        prompt.Text = profile.Prompt.ReplaceLineEndings(Environment.NewLine);
        cli.Text = guide.CliExamples.ReplaceLineEndings(Environment.NewLine);
        pathExplanation.Text = template
            ? "Template mode: all displayed and copied examples use <INSTALL_FOLDER>. Replace it before running."
            : "Paths point to the bundled agent tool, not phone files. They are generated for this installation; each customer gets their own path.";
        feedback.Text = template
            ? "Safe to share as a setup example. It does not include this PC's installation path."
            : File.Exists(executablePath)
            ? "Companion tool found. Copying instructions does not change permissions or client settings."
            : "Companion tool missing. Keep iphone-control-agent.exe beside this app before connecting.";
    }

    private Button CopyButton(string label, Func<string> value)
    {
        var button = new Button { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, MinimumSize = new Size(150, 36), Padding = new Padding(8, 0, 8, 0) };
        button.Click += (_, _) =>
        {
            try { Clipboard.SetText(value()); feedback.Text = label.Replace("Copy", "Copied") + "."; }
            catch (ExternalException) { feedback.Text = "The clipboard is busy. Try copying again."; }
        };
        return button;
    }

    private static TextBox ReadOnlyText(string name, bool code) => new()
    {
        AccessibleName = name, Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
        ScrollBars = code ? ScrollBars.Both : ScrollBars.Vertical, WordWrap = !code,
        BackColor = AppTheme.Surface, ForeColor = AppTheme.Foreground,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font(code ? "Consolas" : "Segoe UI", 10), Margin = Padding.Empty
    };

    private static Panel NewPage(string title) => new()
    {
        Text = title, AccessibleName = title, Dock = DockStyle.Fill, Margin = Padding.Empty,
        BackColor = AppTheme.Background, ForeColor = AppTheme.Foreground
    };

    private static Panel TextPage(string title, string description, TextBox body, Button? button)
    {
        var page = NewPage(title);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), RowCount = 3, ColumnCount = 1, Margin = Padding.Empty };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, button is null ? 0 : 48));
        layout.Controls.Add(new Label { Text = description, Dock = DockStyle.Fill, ForeColor = AppTheme.Muted }, 0, 0);
        layout.Controls.Add(body, 0, 1);
        if (button is not null) layout.Controls.Add(button, 0, 2);
        page.Controls.Add(layout);
        return page;
    }

    private void SelectSection(int index, bool focusButton = false)
    {
        if (index < 0 || index >= sectionPages.Count) return;
        selectedSection = index;
        for (int i = 0; i < sectionPages.Count; i++)
        {
            bool selected = i == index;
            sectionPages[i].Visible = selected;
            sectionButtons[i].TabStop = selected;
            AppTheme.StyleButton(sectionButtons[i], primary: selected);
        }
        sectionPages[index].BringToFront();
        if (focusButton) sectionButtons[index].Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (sectionPages.Count > 0 && (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab)))
        {
            int direction = keyData.HasFlag(Keys.Shift) ? -1 : 1;
            SelectSection((selectedSection + direction + sectionPages.Count) % sectionPages.Count, focusButton: true);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static IEnumerable<Button> FindCopyButtons(Control control)
    {
        foreach (Control child in control.Controls)
        {
            if (child is Button button && button.Text.StartsWith("Copy ", StringComparison.Ordinal)) yield return button;
            foreach (var nested in FindCopyButtons(child)) yield return nested;
        }
    }
}
