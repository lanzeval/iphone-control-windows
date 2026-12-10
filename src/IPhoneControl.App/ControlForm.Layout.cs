using IPhoneControl.AgentProtocol;

namespace IPhoneControl.App;

internal sealed partial class ControlForm
{
    private readonly TableLayoutPanel workspace = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(20, 12, 20, 8) };
    private readonly TableLayoutPanel workspaceBody = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
    private readonly Panel sidebar = new() { Dock = DockStyle.Fill, AccessibleName = "Connection and control settings", Margin = new Padding(16, 0, 0, 0) };
    private readonly Panel sidebarPages = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel sidebarNavigation = new() { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 4, Margin = Padding.Empty };
    private readonly List<(Button Button, Panel Page)> sidebarSections = [];
    private readonly PointerToolbar pointerButtons = new();
    // Only this keyboard group is disabled in agent mode, never the settings sidebar.
    private readonly TableLayoutPanel side = NewStack();
    private readonly Button expandView = new() { Text = "Expand view", AutoSize = true, AccessibleName = "Expand live view (F11)" };
    private readonly Button activityToggle = new() { Text = "Show activity", AutoSize = true };
    private readonly Label activitySummary = new() { Text = "Ready to connect", AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label modeLabel = new() { Text = "MANUAL MODE", AutoSize = true, TextAlign = ContentAlignment.MiddleRight, Padding = new Padding(0, 12, 16, 0) };
    private readonly Label transportHint = new() { AutoSize = true };
    private readonly Button pauseControl = new() { Text = "Pause", AutoSize = true, AccessibleName = "Pause phone control", Enabled = false };
    private readonly Label readinessSummary = new() { AutoSize = true, AccessibleName = "Session readiness" };
    private bool expandedView, activityOpen;
    private FormWindowState previousWindowState;

    private void BuildWorkspace()
    {
        BackColor = AppTheme.Background;
        ForeColor = AppTheme.Foreground;
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        workspace.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = NewStack();
        AddToStack(title, new Label { Text = "iPhone Control", AutoSize = true, Font = new Font("Segoe UI", 22, FontStyle.Bold), Margin = Padding.Empty });
        AddToStack(title, new Label { Text = "Your phone. A bigger screen. Your keyboard and mouse.", AutoSize = true, ForeColor = AppTheme.Muted, Margin = Padding.Empty });
        header.Controls.Add(title, 0, 0);
        var headerActions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Right, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        headerActions.Controls.AddRange([modeLabel, pauseControl, expandView]);
        pauseControl.Click += async (_, _) => await SafeAsync(PauseAsync);
        expandView.Click += (_, _) => ToggleExpandedView();
        header.Controls.Add(headerActions, 1, 0);
        workspace.Controls.Add(header, 0, 0);

        workspaceBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        workspaceBody.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
        var viewer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = AppTheme.Surface, Margin = Padding.Empty, Padding = new Padding(1) };
        viewer.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        viewer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        viewer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        viewer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var viewerHeading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(16, 9, 16, 7), Margin = Padding.Empty };
        viewerHeading.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        viewerHeading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        viewerHeading.Controls.Add(new Label { Text = "Live view", Font = new Font("Segoe UI", 13, FontStyle.Bold), Dock = DockStyle.Fill }, 0, 0);
        mirroringState.AutoSize = false; mirroringState.AutoEllipsis = true;
        mirroringState.Dock = DockStyle.Fill; mirroringState.Padding = Padding.Empty; mirroringState.Margin = Padding.Empty;
        mirroringState.ForeColor = AppTheme.Muted;
        viewerHeading.Controls.Add(mirroringState, 0, 1);
        viewer.Controls.Add(viewerHeading, 0, 0);
        pad.Margin = Padding.Empty;
        pad.BackColor = Color.FromArgb(10, 15, 22);
        pad.AccessibleDescription = "Live iPhone image and relative mouse control pad. Moving the mouse guides the phone pointer; clicking taps its current position.";
        pad.Paint += (_, e) => PaintPhoneView(e.Graphics);
        viewer.Controls.Add(pad, 0, 1);

        var pointerTest = new Button { Text = "Move pointer", AutoSize = true };
        pointerTest.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (!CanUseManualInput) return;
            if (!hid.InputEnabled) throw new InvalidOperationException("Select the iPhone and enable control first.");
            dx += 120;
            await FlushMotionAsync();
            AppendLog("Pointer movement queued to the selected iPhone. Confirm the movement on its screen.");
        });
        var tap = new Button { Text = "Tap", AutoSize = true, MinimumSize = new Size(58, 36) };
        tap.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (!CanUseManualInput) return;
            if (!hid.InputEnabled) throw new InvalidOperationException("Select the iPhone and enable control first.");
            var generation = inputGeneration;
            await PointerTransitionAsync(1);
            await Task.Delay(30);
            if (hid.InputEnabled && !agentEnabled && generation == inputGeneration) await PointerTransitionAsync(0);
        });
        var alignPointer = new Button { Text = "Align pointer", AutoSize = true };
        alignPointer.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (agentEnabled || closing) return;
            var release = ReleaseLocalInputAsync();
            int generation = inputGeneration;
            await release;
            if (agentEnabled || closing || !manualFocusActive || generation != inputGeneration) return;
            pointerCalibration.BeginAlignment();
            pad.Focus();
            AppendLog("Click once on the preview where the iPhone pointer is visible. This alignment click is NOT sent to the phone. Escape cancels and pauses.");
        });
        speed.ValueChanged += (_, _) => { pointerCalibration.ClearFractionalMotion(); lastPoint = null; dx = dy = 0; };
        speed.AccessibleName = "Relative pointer gain";
        speed.Width = 74; speed.Margin = new Padding(4, 8, 0, 0);
        pointerButtons.SetControls([pointerTest, tap], [
            new Label { Text = "Gain", AutoSize = true, ForeColor = AppTheme.Muted, Padding = new Padding(10, 10, 0, 0) }, speed, alignPointer]);
        viewer.Controls.Add(pointerButtons, 0, 2);
        workspaceBody.Controls.Add(viewer, 0, 0);
        workspaceBody.Controls.Add(sidebar, 1, 0);
        workspaceBody.Layout += (_, _) => { lastPoint = null; UpdatePreview(); };
        var sidebarLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) sidebarNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        sidebarLayout.Controls.Add(sidebarNavigation, 0, 0);
        sidebarLayout.Controls.Add(sidebarPages, 0, 1);
        sidebar.Controls.Add(sidebarLayout);
        workspace.Controls.Add(workspaceBody, 0, 1);

        var connect = AddSidebarPage("Connect");
        AddToStack(connect, Heading("Connect your iPhone"));
        AddToStack(connect, Hint("Start with the screen, then add mouse and keyboard control."));
        var screen = Card("1  Share your screen");
        mirroringTransport.Items.AddRange(["USB cable", "Paired Wi-Fi · experimental", "Wi-Fi · AirPlay"]);
        mirroringTransport.SelectedIndex = 2;
        mirroringTransport.AccessibleName = "Screen connection method";
        AddToStack(screen, mirroringTransport);
        transportHint.ForeColor = AppTheme.Muted;
        AddToStack(screen, transportHint);
        stopMirroring.Text = "Stop"; stopMirroring.AccessibleName = "Stop mirroring";
        AddToStack(screen, ButtonRow(startMirroring, stopMirroring));
        AddToStack(screen, prepareWifi);
        AddToStack(connect, screen);
        var input = Card("2  Add mouse & keyboard");
        AddToStack(input, Hint("Bluetooth provides taps, scrolling and typing."));
        AddToStack(input, start);
        targets.AccessibleName = "Paired iPhone";
        AddToStack(input, targets);
        AddToStack(input, enable);
        state.Padding = Padding.Empty; state.Margin = new Padding(0, 4, 0, 10);
        AddToStack(input, state);
        var pairingHelp = Hint($"On iPhone: Settings → Accessibility → Touch → AssistiveTouch → On.\n\nOpen Devices → Bluetooth Devices and pair with {Environment.MachineName}. Then choose the phone above and enable control.");
        pairingHelp.Visible = false;
        var pairingToggle = new Button { Text = "Show pairing steps", AutoSize = true };
        pairingToggle.Click += (_, _) => { pairingHelp.Visible = !pairingHelp.Visible; pairingToggle.Text = pairingHelp.Visible ? "Hide pairing steps" : "Show pairing steps"; };
        AddToStack(input, pairingToggle);
        AddToStack(input, pairingHelp);
        AddToStack(connect, input);

        var manual = AddSidebarPage("Controls");
        AddToStack(manual, Heading("Use your phone"));
        AddToStack(manual, Hint("Move over the live view to guide the phone pointer. Click to tap, hold to drag, and use the wheel to scroll."));
        side.BackColor = AppTheme.Surface; side.Padding = new Padding(14);
        AddToStack(side, Heading("Type on iPhone", 12));
        AddToStack(side, Hint("First focus a text field on the phone. Then send text from here."));
        textToType.Dock = DockStyle.Top; textToType.Height = 160;
        textToType.AccessibleName = "Text to send to iPhone";
        textToType.PlaceholderText = "Write something to send…";
        AddToStack(side, textToType);
        var sendText = new Button { Text = "Send text to iPhone", AutoSize = true };
        sendText.Click += async (_, _) => await SafeAsync(SendTextAsync);
        AddToStack(side, sendText);
        var keys = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 8) };
        AddKey(keys, "Enter", 0x28); AddKey(keys, "Backspace", 0x2A); AddKey(keys, "Tab", 0x2B);
        AddKey(keys, "↑", 0x52); AddKey(keys, "↓", 0x51); AddKey(keys, "←", 0x50); AddKey(keys, "→", 0x4F);
        AddToStack(side, keys);
        AddToStack(side, Hint("Basic US keyboard layout · up to 2,000 characters."));
        AddToStack(manual, side);
        AddToStack(manual, Hint("Escape pauses input. F11 expands the live view.\n\nIn agent mode, manual input is paused. Turn off agent control in the Agents tab to use these controls."));

        var agents = AddSidebarPage("Agents");
        AddToStack(agents, Heading("Let an agent help"));
        AddToStack(agents, Hint("Connect Codex, Hermes, Claude Desktop or Claude Code using the setup guide."));
        var setupAgents = new Button { Text = "Open agent setup", AutoSize = true };
        setupAgents.Click += (_, _) =>
        {
            if (agentSetup is null || agentSetup.IsDisposed) { agentSetup = new AgentSetupForm(); agentSetup.Show(this); }
            else agentSetup.Activate();
        };
        AddToStack(agents, setupAgents);
        var permissions = Card("Agent permissions");
        allowAgents.AutoSize = true; shareScreen.AutoSize = true;
        AddToStack(permissions, allowAgents);
        AddToStack(permissions, Hint("Switches from manual control to agent control. Changing this restarts an active mirror and pauses input."));
        AddToStack(permissions, shareScreen);
        AddToStack(permissions, Hint("Allows the agent to see phone images. Your agent provider may receive them. Enable this after connecting the screen."));
        AddToStack(agents, permissions);
        AddToStack(agents, Hint("Finish in Connect → Enable control. Stop or change the screen source to clear image-sharing permission."));

        var advanced = AddSidebarPage("More");
        var readinessCard = Card("Session check");
        readinessSummary.ForeColor = AppTheme.Muted;
        AddToStack(readinessCard, readinessSummary);
        var copySupport = new Button { Text = "Copy safe support summary", AutoSize = true };
        copySupport.Click += (_, _) =>
        {
            try { Clipboard.SetText(GetReadiness().SupportSummary(ProductInfo.Version)); AppendLog("Support summary copied. No device identifiers, images or activity logs included."); }
            catch { AppendLog("Could not copy the summary. The clipboard may be in use; try again."); }
        };
        AddToStack(readinessCard, copySupport);
        AddToStack(advanced, readinessCard);
        AddToStack(advanced, Heading("Pointer alignment"));
        AddToStack(advanced, Hint("Manual control uses relative movement, not absolute screen coordinates. Align pointer consumes one local click where you see the phone cursor; it never clicks the phone. Lower Gain if phone travel is too large, raise it if too small. Re-align after resizing, changing iOS tracking speed or reaching an edge. BLE and video delay remain; pixel-perfect matching is not guaranteed."));
        AddToStack(advanced, Heading("Other screen sources"));
        AddToStack(advanced, Hint("Optional: show an iPhone viewer window that is already open on this PC. The integrated Wi-Fi and USB options are in Connect."));
        var refresh = new Button { Text = "Find viewer windows", AutoSize = true };
        var show = new Button { Text = "Use selected window", AutoSize = true };
        var clear = new Button { Text = "Clear screen", AutoSize = true };
        windows.AccessibleName = "Phone viewer window";
        refresh.Click += (_, _) => windows.DataSource = WindowPreview.ListWindows(Handle);
        show.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (windows.SelectedItem is not PreviewWindow source) throw new InvalidOperationException("Select your existing iPhone screen window first.");
            await ChangeViewAsync(async generation =>
            {
                await usbMirroring.StopAsync();
                if (!IsCurrentViewChange(generation)) return;
                usingPhoneStream = false;
                agentCapture.Select(source.Handle);
                preview.Attach(Handle, source.Handle); UpdatePreview(); pad.Invalidate();
                previewReady = true;
                shareScreen.Enabled = agentEnabled;
                AppendLog("Live view attached to the window selected by you. Keep that source window open and restored.");
            });
        });
        clear.Click += async (_, _) => await SafeAsync(() => ChangeViewAsync(async _ => await usbMirroring.StopAsync()));
        AddToStack(advanced, refresh); AddToStack(advanced, windows); AddToStack(advanced, show); AddToStack(advanced, clear);
        AddToStack(advanced, Hint("Choose only the phone viewer you intend to display. Keep that window open and restored."));

        startMirroring.Click += async (_, _) => await SafeAsync(StartSelectedMirroringAsync);
        mirroringTransport.SelectedIndexChanged += async (_, _) =>
        {
            UpdateTransportHelp();
            if (usingPhoneStream && usbMirroring.IsRunning && !preparingWifi) await SafeAsync(StartSelectedMirroringAsync);
            UpdatePhoneFrame();
        };
        prepareWifi.Click += async (_, _) => await SafeAsync(PrepareWifiAsync);
        stopMirroring.Click += async (_, _) => await SafeAsync(async () =>
        {
            wifiPreparation?.Cancel();
            if (preparingWifi) await usbMirroring.StopAsync();
            await ChangeViewAsync(async generation =>
            {
                await usbMirroring.StopAsync();
                if (IsCurrentViewChange(generation)) usingPhoneStream = true;
            });
        });
        usbMirroring.StatusChanged += code =>
        {
            bool boundary = usingPhoneStream && (code is not ("starting" or "connecting" or "streaming") ||
                (usbMirroring.Transport == MirroringTransport.AirPlay && code == "connecting"));
            // Revoke synchronously, even if the UI is minimized or busy.
            if (boundary) RevokeImageSharingState();
            OnUi(() =>
            {
                if (boundary) RevokeImageSharing();
                if (code != usbMirroring.State) return;
                mirroringState.Text = PhoneViewMessage();
                AppendLog("Mirroring: " + UsbMirroringSession.Describe(code));
                UpdatePhoneFrame(); pad.Invalidate();
            });
        };
        frameTimer.Tick += (_, _) => UpdatePhoneFrame();

        log.Visible = false; log.Margin = new Padding(0, 10, 0, 0); log.Font = new Font("Consolas", 9);
        workspace.Controls.Add(log, 0, 2);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        activitySummary.ForeColor = AppTheme.Muted; activitySummary.Font = new Font("Segoe UI", 9);
        footer.Controls.Add(activitySummary, 0, 0);
        footer.Controls.Add(new Label { Text = "Esc  Pause    F11  Expand", AutoSize = true, ForeColor = AppTheme.Muted, Padding = new Padding(10, 11, 10, 0), Font = new Font("Segoe UI", 9) }, 1, 0);
        activityToggle.Click += (_, _) =>
        {
            activityOpen = !activityOpen;
            log.Visible = activityOpen;
            workspace.RowStyles[2].Height = activityOpen ? 128 * DeviceDpi / 96f : 0;
            activityToggle.Text = activityOpen ? "Hide activity" : "Show activity";
            lastPoint = null; UpdatePreview();
        };
        footer.Controls.Add(activityToggle, 2, 0);
        workspace.Controls.Add(footer, 0, 3);
        Controls.Add(workspace);
        AppTheme.Apply(this);
        AppTheme.StyleButton(startMirroring, primary: true);
        AppTheme.StyleButton(enable, primary: true);
        AppTheme.StyleButton(sendText, primary: true);
        AppTheme.StyleButton(setupAgents, primary: true);
        AppTheme.StyleButton(activityToggle, compact: true);
        AppTheme.StyleButton(pauseControl);
        SelectSidebarPage(sidebarSections[0].Page);
        UpdateTransportHelp();
        RefreshState();
    }

    private void ToggleExpandedView()
    {
        expandedView = !expandedView;
        SuspendLayout();
        lastPoint = null;
        if (expandedView)
        {
            previousWindowState = WindowState;
            sidebar.Visible = false;
            workspaceBody.ColumnStyles[1].Width = 0;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            workspaceBody.ColumnStyles[1].Width = 360 * DeviceDpi / 96f;
            sidebar.Visible = true;
            WindowState = previousWindowState == FormWindowState.Minimized ? FormWindowState.Normal : previousWindowState;
        }
        expandView.Text = expandedView ? "Restore layout" : "Expand view";
        expandView.AccessibleName = expandedView ? "Restore layout (F11)" : "Expand live view (F11)";
        ResumeLayout(true);
        UpdatePreview(); pad.Invalidate();
    }

    private void UpdateTransportHelp()
    {
        transportHint.Text = mirroringTransport.SelectedIndex switch
        {
            2 => "Keep both devices on the same Wi-Fi. Start mirroring, then choose iPhone Control in the phone’s Screen Mirroring menu.",
            1 => "Experimental developer connection. Connect by USB first and prepare paired Wi-Fi before unplugging.",
            _ => "Connect your iPhone with a USB cable and unlock it. USB mirroring needs the one-time developer setup."
        };
        prepareWifi.Visible = mirroringTransport.SelectedIndex == 1;
        if (!usingPhoneStream) pad.Invalidate();
    }

    private Rectangle PhoneImageBounds()
    {
        if (phoneImage is null) return pad.ClientRectangle;
        double scale = Math.Min((double)Math.Max(1, pad.ClientSize.Width - 16) / phoneImage.Width,
            (double)Math.Max(1, pad.ClientSize.Height - 16) / phoneImage.Height);
        int width = Math.Max(1, (int)(phoneImage.Width * scale)), height = Math.Max(1, (int)(phoneImage.Height * scale));
        return new Rectangle((pad.ClientSize.Width - width) / 2, (pad.ClientSize.Height - height) / 2, width, height);
    }

    private void PaintPhoneView(Graphics graphics)
    {
        if (usingPhoneStream && phoneImage is not null)
        {
            graphics.DrawImage(phoneImage, PhoneImageBounds());
            if (paintedSequence != displayedFrame) { paintedSequence = displayedFrame; paintedFrames++; }
            return;
        }
        if (!usingPhoneStream && preview.IsAttached) return;
        int areaWidth = Math.Max(1, Math.Min(510, pad.ClientSize.Width - 48));
        int left = (pad.ClientSize.Width - areaWidth) / 2;
        int center = pad.ClientSize.Height / 2;
        bool awaitingCode = usingPhoneStream && usbMirroring.Transport == MirroringTransport.AirPlay && usbMirroring.IsRunning &&
            usbMirroring.AirPlayPin is not null && usbMirroring.State is "starting" or "listening" or "connecting";
        using var headingFont = new Font("Segoe UI", 21, FontStyle.Bold);
        using var codeFont = new Font("Segoe UI", 32, FontStyle.Bold);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak;
        TextRenderer.DrawText(graphics, awaitingCode ? "Ready for your iPhone" : "Your iPhone, right here", headingFont,
            new Rectangle(left, center - 110, areaWidth, 72), AppTheme.Foreground, flags);
        string description = awaitingCode ? "On iPhone, open Control Center → Screen Mirroring → iPhone Control. Enter this code if asked:"
            : usingPhoneStream ? PhoneViewMessage()
            : "Open Connect to start Wi-Fi or USB mirroring.\nThen add Bluetooth to use your keyboard and mouse.";
        TextRenderer.DrawText(graphics, description, Font, new Rectangle(left, center - 28, areaWidth, 80), AppTheme.Muted, flags);
        if (awaitingCode)
            TextRenderer.DrawText(graphics, usbMirroring.AirPlayPin, codeFont, new Rectangle(left, center + 64, areaWidth, 72), AppTheme.Accent, flags);
    }

    private TableLayoutPanel AddSidebarPage(string name)
    {
        var page = new Panel { Dock = DockStyle.Fill, BackColor = AppTheme.Background, ForeColor = AppTheme.Foreground, AutoScroll = true, Padding = new Padding(2, 12, 2, 12), AccessibleName = name + " settings", Visible = false };
        var stack = NewStack();
        page.Controls.Add(stack);
        var button = new Button { Text = name, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 4, 8), AccessibleName = name + " settings" };
        button.Click += (_, _) => SelectSidebarPage(page);
        sidebarNavigation.Controls.Add(button, sidebarSections.Count, 0);
        sidebarSections.Add((button, page));
        sidebarPages.Controls.Add(page);
        return stack;
    }

    private void SelectSidebarPage(Panel selected)
    {
        foreach (var section in sidebarSections)
        {
            section.Page.Visible = section.Page == selected;
            AppTheme.StyleButton(section.Button, primary: section.Page == selected);
            section.Button.AccessibleDescription = section.Page == selected ? "Selected section" : "Open this section";
        }
        selected.BringToFront();
        lastPoint = null;
        UpdatePreview();
    }

    private static TableLayoutPanel NewStack()
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 0, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stack.SizeChanged += (_, _) => SizeStackLabels(stack);
        return stack;
    }

    private static void SizeStackLabels(TableLayoutPanel stack)
    {
        foreach (Control child in stack.Controls)
        {
            if (child is not Label label) continue;
            int width = Math.Max(40, stack.ClientSize.Width - stack.Padding.Horizontal - label.Margin.Horizontal);
            var measured = TextRenderer.MeasureText(label.Text, label.Font,
                new Size(Math.Max(1, width - label.Padding.Horizontal), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
            int height = measured.Height + label.Padding.Vertical + 4;
            label.MinimumSize = new Size(0, height);
            label.Height = height;
        }
    }

    private static void AddToStack(TableLayoutPanel stack, Control control)
    {
        control.Dock = DockStyle.Top;
        if (control.Margin == new Padding(3)) control.Margin = new Padding(0, 0, 0, 12);
        if (control is Label label)
        {
            label.AutoSize = false;
            label.TextChanged += (_, _) => SizeStackLabels(stack);
            label.FontChanged += (_, _) => SizeStackLabels(stack);
        }
        stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stack.Controls.Add(control, 0, stack.RowCount++);
        SizeStackLabels(stack);
    }

    private static Label Heading(string text, float size = 15) => new() { Text = text, AutoSize = true, Font = new Font("Segoe UI", size, FontStyle.Bold), ForeColor = AppTheme.Foreground, UseMnemonic = false, Padding = new Padding(0, 0, 0, 4) };
    private static Label Hint(string text) => new() { Text = text, AutoSize = true, ForeColor = AppTheme.Muted, Font = new Font("Segoe UI", 10), UseMnemonic = false, Padding = new Padding(0, 0, 0, 5) };
    private static TableLayoutPanel Card(string title)
    {
        var card = NewStack(); card.BackColor = AppTheme.Surface; card.Padding = new Padding(14); card.Margin = new Padding(0, 4, 0, 14);
        AddToStack(card, Heading(title, 12)); return card;
    }
    private static TableLayoutPanel ButtonRow(Button first, Button second)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Height = 42, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 8) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60)); row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        first.AutoSize = second.AutoSize = false; first.Dock = second.Dock = DockStyle.Fill;
        first.Margin = new Padding(0, 0, 6, 0); second.Margin = Padding.Empty;
        row.Controls.Add(first, 0, 0); row.Controls.Add(second, 1, 0); return row;
    }
}


