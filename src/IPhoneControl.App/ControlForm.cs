using IPhoneControl.Core;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.App;

internal sealed partial class ControlForm : Form, IAgentBackend, IFreshAgentBackend, IConfirmedReleaseBackend
{
    private readonly HidPeripheral hid = new();
    private readonly WindowPreview preview = new();
    private readonly SelectedWindowCapture agentCapture = new();
    private readonly LivePhoneFrames phoneFrames = new();
    private readonly UsbMirroringSession usbMirroring;
    private readonly Button startMirroring = new() { Text = "Start mirroring", AutoSize = true };
    private readonly ComboBox mirroringTransport = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 225 };
    private readonly Button prepareWifi = new() { Text = "Prepare paired Wi-Fi", AutoSize = true };
    private readonly Button stopMirroring = new() { Text = "Stop mirroring", AutoSize = true, Enabled = false };
    private readonly Label mirroringState = new() { Text = "Phone mirroring is off.", AutoSize = true, Padding = new Padding(6, 7, 0, 0) };
    private readonly System.Windows.Forms.Timer frameTimer = new() { Interval = 16 };
    private bool preparingWifi;
    private CancellationTokenSource? wifiPreparation;
    private AgentSetupForm? agentSetup;
    private long modeChange;
    private volatile bool usingPhoneStream;
    private Bitmap? phoneImage;
    private long displayedFrame;
    private readonly SemaphoreSlim viewGate = new(1, 1);
    private long viewGeneration;
    private bool viewChanging;
    private readonly AgentPipeServer agentServer;
    private readonly AgentPipeServer agentControlServer;
    private readonly AgentDispatcher agentDispatcher;
    private readonly CheckBox allowAgents = new() { Text = "Allow agent control", AutoSize = true };
    private readonly CheckBox shareScreen = new() { Text = "Share phone image with agents", AutoSize = true, Enabled = false };
    private volatile bool agentEnabled, screenSharing, previewReady;
    private long agentGeneration;
    private readonly Button start = new() { Text = "Start Bluetooth", AutoSize = true };
    private readonly Button enable = new() { Text = "Enable control", AutoSize = true, Enabled = false };
    private readonly ComboBox targets = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly Label state = new() { Text = "Stopped · control is off", AutoSize = true, ForeColor = Color.LightSkyBlue, Padding = new Padding(0, 9, 0, 0) };
    private readonly Panel pad = new BufferedPhonePanel() { BackColor = Color.FromArgb(22, 29, 39), Dock = DockStyle.Fill, TabStop = true, Cursor = Cursors.Cross, AccessibleName = "iPhone pointer pad" };
    private long paintedSequence;
    private int paintedFrames;
    private readonly System.Diagnostics.Stopwatch previewClock = System.Diagnostics.Stopwatch.StartNew();
    private double previewFramesPerSecond;
    private readonly TextBox textToType = new() { Multiline = true, Dock = DockStyle.Fill, PlaceholderText = "Type text here, then send it to the focused iPhone field." };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.FromArgb(23, 28, 36), ForeColor = Color.Gainsboro, BorderStyle = BorderStyle.None, AccessibleName = "Connection log" };
    private readonly ComboBox windows = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310 };
    private readonly NumericUpDown speed = new() { Minimum = 0.1m, Maximum = 8, Value = 1, DecimalPlaces = 2, Increment = 0.05m, Width = 74 };
    private readonly System.Windows.Forms.Timer motionTimer = new() { Interval = 20 };
    private readonly System.Windows.Forms.Timer stateTimer = new() { Interval = 600 };
    private readonly SemaphoreSlim pointerGate = new(1, 1);
    private readonly SemaphoreSlim keyboardGate = new(1, 1);
    private int inputGeneration;
    private int manualReleasesPending;
    private bool manualFocusActive;
    private Point? lastPoint;
    private readonly PointerCalibration pointerCalibration = new();
    private bool suppressAlignmentMouseUp;
    private int dx, dy;
    private byte buttons;
    private bool tickBusy, updatingTargets, closing, busy;
    private bool allowClose;
    private readonly string? logPath;

    public ControlForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        usbMirroring = new UsbMirroringSession(phoneFrames);
        Text = $"iPhone Control · v{ProductInfo.Version}";
        Size = new Size(1280, 920);
        MinimumSize = new Size(900, 660);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(16, 21, 29);
        ForeColor = Color.FromArgb(231, 237, 245);
        Font = new Font("Segoe UI", 10);
        KeyPreview = true;
        logPath = UserDataPaths.TryCreateSessionLogPath();

        BuildWorkspace();

        agentDispatcher = new AgentDispatcher(this);
        agentServer = new AgentPipeServer(agentDispatcher);
        agentControlServer = new AgentPipeServer(agentDispatcher, AgentPipeServer.PipeName + ".control", emergencyOnly: true);
        agentServer.StatusChanged += message => OnUi(() => AppendLog(message));
        agentControlServer.StatusChanged += message => OnUi(() => AppendLog(message));
        agentServer.Start();
        agentControlServer.Start();
        allowAgents.CheckedChanged += async (_, _) => await SafeAsync(async () =>
        {
            agentEnabled = allowAgents.Checked;
            long modeGeneration = ++modeChange, previousView = viewGeneration;
            bool restartMirror = usingPhoneStream && usbMirroring.IsRunning;
            Interlocked.Increment(ref agentGeneration);
            if (!agentEnabled) shareScreen.Checked = false;
            shareScreen.Enabled = agentEnabled && CanShareCurrentView;
            pointerButtons.Enabled = side.Enabled = !agentEnabled;
            pad.Cursor = agentEnabled ? Cursors.Default : Cursors.Cross;
            await PauseAsync();
            if (modeGeneration != modeChange || closing) return;
            if (restartMirror && previousView == viewGeneration) await StartSelectedMirroringAsync();
            AppendLog(agentEnabled
                ? "Agent mode allowed for this Windows user. Select the phone and enable control. Manual input is paused while agents are allowed."
                : "Agent access disabled. Screen sharing is off.");
        });
        shareScreen.CheckedChanged += (_, _) =>
        {
            screenSharing = shareScreen.Checked && agentEnabled && CanShareCurrentView;
            Interlocked.Increment(ref agentGeneration);
            AppendLog(screenSharing ? "Agents may receive the selected phone image. Your agent provider may receive those images." : "Agent screen sharing is off.");
        };

        start.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (hid.IsStarted) { await PauseAsync(); await hid.StopAsync(); }
            else await hid.StartAsync();
            RefreshState();
        });
        targets.SelectedIndexChanged += async (_, _) =>
        {
            if (updatingTargets) return;
            var selectedId = (targets.SelectedItem as HidTarget)?.DeviceId;
            await SafeAsync(async () =>
            {
                await PauseAsync();
                await hid.SelectTargetAsync(selectedId);
                RefreshState();
            });
        };
        enable.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (hid.InputEnabled) await PauseAsync();
            else { Interlocked.Increment(ref agentGeneration); await hid.SetInputEnabledAsync(true); if (!agentEnabled) pad.Focus(); }
            RefreshState();
        });
        hid.StatusChanged += message => OnUi(() => { AppendLog(message); RefreshState(); });
        hid.TargetsChanged += () => OnUi(UpdateTargets);
        pad.MouseEnter += (_, _) => { lastPoint = null; if (CanUseManualInput) pad.Focus(); };
        pad.MouseMove += async (_, e) =>
        {
            if (!hid.InputEnabled || !CanUseManualInput || (buttons == 0 && usingPhoneStream && phoneImage is not null && !PhoneImageBounds().Contains(e.Location))) { lastPoint = null; return; }
            if (lastPoint is Point last)
            {
                var motion = pointerCalibration.Scale(e.X - last.X, e.Y - last.Y, (double)speed.Value);
                dx = Math.Clamp(dx + motion.X, -16000, 16000);
                dy = Math.Clamp(dy + motion.Y, -16000, 16000);
            }
            lastPoint = e.Location;
            await PumpMotionAsync();
        };
        pad.MouseDown += async (_, e) => await SafeAsync(async () =>
        {
            if (pointerCalibration.AlignmentPending)
            {
                if (e.Button != MouseButtons.Left || (usingPhoneStream && phoneImage is not null && !PhoneImageBounds().Contains(e.Location))) return;
                pointerCalibration.ConsumeAlignment();
                suppressAlignmentMouseUp = true;
                lastPoint = e.Location; dx = dy = 0;
                AppendLog("Local pointer aligned at your chosen point. No phone click sent. Adjust Gain for travel; iOS acceleration can still cause drift.");
                return;
            }
            if (!hid.InputEnabled || !CanUseManualInput || (usingPhoneStream && phoneImage is not null && !PhoneImageBounds().Contains(e.Location))) return;
            pad.Capture = true;
            var next = e.Button == MouseButtons.Left ? (byte)(buttons | 1) : e.Button == MouseButtons.Right ? (byte)(buttons | 2) : buttons;
            await PointerTransitionAsync(next);
        });
        pad.MouseUp += async (_, _) => await SafeAsync(async () =>
        {
            if (suppressAlignmentMouseUp) { suppressAlignmentMouseUp = false; pad.Capture = false; return; }
            if (hid.InputEnabled && CanUseManualInput) await PointerTransitionAsync(0);
            pad.Capture = false;
        });
        pad.MouseLeave += (_, _) => { lastPoint = null; };
        pad.MouseWheel += async (_, e) => await SafeAsync(async () =>
        {
            if (hid.InputEnabled && CanUseManualInput) await FlushMotionAsync(Math.Clamp(e.Delta / 120, -127, 127));
        });
        pad.MouseCaptureChanged += async (_, _) =>
        {
            if (!pad.Capture && buttons != 0) await SafeAsync(async () => { if (hid.InputEnabled && CanUseManualInput) await PointerTransitionAsync(0); });
        };
        motionTimer.Tick += async (_, _) => await PumpMotionAsync();
        stateTimer.Tick += (_, _) => RefreshState();
        KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.F11)
            {
                e.Handled = e.SuppressKeyPress = true;
                ToggleExpandedView();
                return;
            }
            if (e.KeyCode != Keys.Escape) return;
            e.Handled = e.SuppressKeyPress = true;
            await SafeAsync(PauseAsync);
        };
        Activated += (_, _) => manualFocusActive = true;
        Deactivate += async (_, _) =>
        {
            manualFocusActive = false;
            if (!closing && !agentEnabled) await SafeAsync(() => ReleaseLocalInputAsync(preserveAlignment: true));
        };
        Resize += (_, _) => UpdatePreview();
        pad.Resize += (_, _) => { lastPoint = null; UpdatePreview(); };
        pad.LocationChanged += (_, _) => { lastPoint = null; UpdatePreview(); };
        FormClosing += async (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = true;
            if (closing) return;
            closing = true;
            wifiPreparation?.Cancel();
            agentEnabled = screenSharing = false;
            Interlocked.Increment(ref agentGeneration);
            motionTimer.Stop(); stateTimer.Stop(); frameTimer.Stop();
            foreach (var cleanup in new Func<Task>[]
            {
                PauseAsync, () => usbMirroring.DisposeAsync().AsTask(),
                () => agentServer.DisposeAsync().AsTask(), () => agentControlServer.DisposeAsync().AsTask(),
                () => { agentDispatcher.Dispose(); return Task.CompletedTask; }, () => hid.DisposeAsync().AsTask()
            })
            {
                try { await cleanup(); }
                catch { AppendLog("A shutdown cleanup step could not finish; remaining cleanup will continue."); }
            }
            preview.Dispose();
            phoneImage?.Dispose(); phoneImage = null;
            allowClose = true; Close();
        };
        ResumeLayout(true);
        Shown += (_, _) =>
        {
            var available = Screen.FromControl(this).WorkingArea;
            if (Width > available.Width || Height > available.Height)
                Bounds = new Rectangle(available.Left, available.Top, Math.Min(Width, available.Width), Math.Min(Height, available.Height));
            AppendLog("Ready. Bluetooth is stopped and control is disabled. No global keyboard or mouse capture is installed.");
            activitySummary.Text = "Start with Connect to see your phone.";
            pad.Invalidate(); motionTimer.Start(); stateTimer.Start(); frameTimer.Start();
        };
    }

    private void AddKey(FlowLayoutPanel parent, string label, byte key)
    {
        var button = new Button { Text = label, AutoSize = true, MinimumSize = new Size(38, 30) };
        if (label.Length == 1) { button.AutoSize = false; button.Size = new Size(44, 36); }
        button.Click += async (_, _) => await SafeAsync(async () =>
        {
            if (busy || !CanUseManualInput) return;
            if (!hid.InputEnabled) throw new InvalidOperationException("Select the iPhone and enable control first.");
            var generation = inputGeneration;
            await keyboardGate.WaitAsync();
            try
            {
                if (!hid.InputEnabled || !CanUseManualInput || generation != inputGeneration) return;
                await hid.SendKeyAsync(0, key);
                await Task.Delay(20);
                if (hid.InputEnabled && generation == inputGeneration) await hid.SendKeyAsync(0, 0);
            }
            finally { keyboardGate.Release(); }
        });
        parent.Controls.Add(button);
    }

    private async Task SendTextAsync()
    {
        if (agentEnabled) throw new InvalidOperationException("Turn off agent control to use the manual keyboard.");
        if (busy || !CanUseManualInput) return;
        if (!hid.InputEnabled) throw new InvalidOperationException("Select the iPhone and enable control first.");
        var text = textToType.Text.Replace("\r\n", "\n");
        if (text.Length > 2000) throw new InvalidOperationException("Send at most 2,000 characters at a time.");
        foreach (var character in text)
            if (!HidReports.TryMapCharacter(character, out _)) throw new InvalidOperationException($"Character U+{(int)character:X4} is not in the basic US keyboard layout. No text was sent.");
        busy = true;
        var generation = inputGeneration;
        var sent = 0;
        await keyboardGate.WaitAsync();
        try
        {
            foreach (var character in text)
            {
                if (!hid.InputEnabled || !CanUseManualInput || generation != inputGeneration) break;
                HidReports.TryMapCharacter(character, out var key);
                await hid.SendKeyAsync(key.Modifier, key.Usage);
                await Task.Delay(15);
                if (!hid.InputEnabled || !CanUseManualInput || generation != inputGeneration) break;
                await hid.SendKeyAsync(0, 0);
                sent++;
                await Task.Delay(15);
            }
            AppendLog(sent == text.Length ? "Text send finished. Text contents are not written to logs." : "Text send paused before completion. Text contents are not written to logs.");
        }
        finally
        {
            busy = false;
            try { if (generation == inputGeneration && !agentEnabled) await hid.ReleaseAllAsync(); }
            finally { keyboardGate.Release(); }
        }
    }

    private async Task PumpMotionAsync()
    {
        if (tickBusy || !hid.InputEnabled || !CanUseManualInput) return;
        tickBusy = true;
        try
        {
            // Start immediately, coalesce movement while BLE is in flight, and drain
            // without an extra UI timer delay. Bluetooth pacing is unchanged.
            while ((dx != 0 || dy != 0) && hid.InputEnabled && CanUseManualInput)
                await FlushMotionAsync();
        }
        catch (Exception ex) { AppendLog(ex.Message); await SafeAsync(PauseAsync); }
        finally { tickBusy = false; }
    }

    private async Task PointerTransitionAsync(byte next)
    {
        if (!CanUseManualInput) return;
        var old = buttons; buttons = next;
        var x = dx; var y = dy; dx = dy = 0;
        var generation = inputGeneration;
        await pointerGate.WaitAsync();
        try
        {
            if (!hid.InputEnabled || !CanUseManualInput || generation != inputGeneration) return;
            if (x != 0 || y != 0) await hid.SendMouseAsync(old, x, y);
            if (hid.InputEnabled && CanUseManualInput && generation == inputGeneration) await hid.SendMouseAsync(next, 0, 0);
        }
        finally { pointerGate.Release(); }
    }

    private async Task FlushMotionAsync(int wheel = 0)
    {
        var x = dx; var y = dy; dx = dy = 0;
        if (!CanUseManualInput) return;
        var snapshot = buttons;
        var generation = inputGeneration;
        if (x == 0 && y == 0 && wheel == 0) return;
        await pointerGate.WaitAsync();
        try
        {
            if (hid.InputEnabled && CanUseManualInput && generation == inputGeneration) await hid.SendMouseAsync(snapshot, x, y, wheel);
        }
        finally { pointerGate.Release(); }
    }

    private bool CanUseManualInput => manualFocusActive && !agentEnabled && !closing && manualReleasesPending == 0 && !pointerCalibration.AlignmentPending && !suppressAlignmentMouseUp;

    private async Task ReleaseLocalInputAsync(bool preserveAlignment = false)
    {
        bool keepAnchor = preserveAlignment && pointerCalibration.AlignmentPending;
        int generation = ++inputGeneration;
        manualReleasesPending++;
        dx = dy = 0; lastPoint = null; pointerCalibration.Reset();
        if (keepAnchor) pointerCalibration.BeginAlignment();
        suppressAlignmentMouseUp = false; buttons = 0; pad.Capture = false;
        try
        {
            // Drain reports already in flight. Invalidated actions cannot send their
            // remaining text, motion or button transitions after either gate opens.
            await pointerGate.WaitAsync();
            try
            {
                await keyboardGate.WaitAsync();
                try
                {
                    // A later pause or mode/target change supplies its own release.
                    if (generation == inputGeneration && !agentEnabled && hid.InputEnabled)
                        await hid.ReleaseAllAsync();
                }
                finally { keyboardGate.Release(); }
            }
            finally { pointerGate.Release(); }
        }
        finally { manualReleasesPending--; }
    }

    private async Task PauseAsync()
    {
        Interlocked.Increment(ref agentGeneration);
        inputGeneration++;
        dx = dy = 0; lastPoint = null; pointerCalibration.Reset(); suppressAlignmentMouseUp = false; buttons = 0; pad.Capture = false;
        await hid.SetInputEnabledAsync(false);
        RefreshState();
    }

    private void UpdateTargets()
    {
        var previous = hid.SelectedTargetId;
        updatingTargets = true;
        try
        {
            targets.DataSource = hid.Targets.ToArray();
            targets.DisplayMember = nameof(HidTarget.DisplayName);
            targets.SelectedIndex = -1;
            for (var i = 0; i < targets.Items.Count; i++)
                if (targets.Items[i] is HidTarget candidate && candidate.DeviceId == previous) targets.SelectedIndex = i;
        }
        finally { updatingTargets = false; }
        RefreshState();
    }

    private SessionReadiness GetReadiness()
    {
        var selectedId = hid.SelectedTargetId;
        var selected = hid.Targets.FirstOrDefault(target => target.DeviceId == selectedId);
        return new(hid.IsStarted, selected is not null, selected?.KeyboardSubscribed == true,
            selected?.MouseSubscribed == true, hid.InputEnabled, agentEnabled, previewReady, screenSharing);
    }

    private void RefreshState()
    {
        pauseControl.Enabled = hid.InputEnabled;
        readinessSummary.Text = GetReadiness().Summary;
        start.Text = hid.IsStarted ? "Stop Bluetooth" : "Start Bluetooth";
        enable.Enabled = hid.IsStarted && hid.SelectedTargetId is not null;
        enable.Text = hid.InputEnabled ? "Pause control" : "Enable control";
        state.Text = hid.InputEnabled ? (agentEnabled ? "Agent control is on" : "Mouse and keyboard are on")
            : !hid.IsStarted ? "Bluetooth is off"
            : hid.SelectedTargetId is null ? "Choose your paired iPhone above" : "Connected · control is paused";
        state.ForeColor = hid.InputEnabled ? AppTheme.Success : AppTheme.Muted;
        modeLabel.Text = agentEnabled ? "AGENT MODE" : "MANUAL MODE";
        modeLabel.ForeColor = agentEnabled ? AppTheme.Accent : AppTheme.Muted;
    }

    private async Task SafeAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
            try { await PauseAsync(); } catch { }
        }
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || closing || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action); else action();
    }

    private void AppendLog(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}";
        if (log.TextLength > 30000) log.Clear();
        log.AppendText(line);
        activitySummary.Text = message;
        try { if (logPath is not null) File.AppendAllText(logPath, line); } catch { }
    }

    private void UpdatePreview()
    {
        if (!IsHandleCreated || !pad.IsHandleCreated) return;
        var origin = PointToClient(pad.PointToScreen(Point.Empty));
        try { preview.Resize(new Rectangle(origin, pad.ClientSize)); } catch (Exception ex) { AppendLog("Preview: " + ex.Message); }
    }

    private void RevokeImageSharingState()
    {
        screenSharing = false;
        previewReady = false;
        Interlocked.Increment(ref agentGeneration);
    }

    private void RevokeImageSharing()
    {
        RevokeImageSharingState();
        shareScreen.Checked = false;
        shareScreen.Enabled = false;
    }

    private bool IsCurrentViewChange(long generation) => !closing && generation == viewGeneration;

    private bool HasActivePhoneStream => usingPhoneStream && usbMirroring.IsRunning &&
        usbMirroring.State is "starting" or "connecting" or "streaming" or "listening";

    private bool CanShareCurrentView => usingPhoneStream
        ? usbMirroring.Mode == MirroringMode.Agent && (previewReady ||
            (usbMirroring.Transport != MirroringTransport.AirPlay && HasActivePhoneStream))
        : previewReady;

    private string PhoneViewMessage()
    {
        if (usbMirroring.Transport == MirroringTransport.AirPlay && usbMirroring.IsRunning && usbMirroring.AirPlayPin is string pin &&
            usbMirroring.State is "listening" or "starting" or "connecting")
            return $"On iPhone: Control Center → Screen Mirroring → iPhone Control.\nAirPlay code: {pin}";
        return UsbMirroringSession.Describe(usbMirroring.State);
    }

    private string TransportLabel => usbMirroring.Transport switch
    {
        MirroringTransport.AirPlay => "AirPlay",
        MirroringTransport.Wifi => "Paired Wi-Fi",
        _ => "USB"
    };

    private Task StartSelectedMirroringAsync() => ChangeViewAsync(async generation =>
    {
        await usbMirroring.StartAsync(agentEnabled ? MirroringMode.Agent : MirroringMode.Human,
            mirroringTransport.SelectedIndex switch { 2 => MirroringTransport.AirPlay, 1 => MirroringTransport.Wifi, _ => MirroringTransport.Usb });
        if (IsCurrentViewChange(generation)) usingPhoneStream = true;
    });

    private async Task PrepareWifiAsync()
    {
        if (preparingWifi) return;
        preparingWifi = true;
        using var cancellation = new CancellationTokenSource();
        wifiPreparation = cancellation;
        UpdatePhoneFrame();
        try
        {
            await PauseAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            await ChangeViewAsync(async generation =>
            {
                string result = await usbMirroring.PrepareWirelessAsync(cancellation.Token);
                if (!IsCurrentViewChange(generation)) return;
                usingPhoneStream = true;
                if (result == "wireless_ready")
                {
                    mirroringTransport.SelectedIndex = 1;
                    AppendLog("Wi-Fi prepared for the connected phone. Keep both devices on the same network, unplug USB, then start mirroring. Bluetooth still carries input.");
                }
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { wifiPreparation = null; preparingWifi = false; UpdatePhoneFrame(); }
    }

    private async Task ChangeViewAsync(Func<long, Task> change)
    {
        long generation = ++viewGeneration;
        viewChanging = true;
        allowAgents.Enabled = false;
        RevokeImageSharing();
        // Clear the old source before yielding. A later Stop/Clear request must take
        // effect immediately even while an earlier helper shutdown is still pending.
        usingPhoneStream = false;
        agentCapture.Select(0); preview.Dispose();
        phoneImage?.Dispose(); phoneImage = null; displayedFrame = 0;
        paintedSequence = 0; paintedFrames = 0; previewFramesPerSecond = 0; previewClock.Restart();
        pad.Invalidate();
        await viewGate.WaitAsync();
        try
        {
            if (IsCurrentViewChange(generation)) await change(generation);
        }
        finally
        {
            viewGate.Release();
            if (IsCurrentViewChange(generation))
            {
                viewChanging = false;
                UpdatePhoneFrame();
            }
        }
    }

    private void UpdatePhoneFrame()
    {
        if (closing) return;
        if (previewClock.Elapsed.TotalSeconds >= 2)
        {
            previewFramesPerSecond = Math.Round(paintedFrames / previewClock.Elapsed.TotalSeconds, 1);
            paintedFrames = 0; previewClock.Restart();
        }
        startMirroring.Enabled = !usbMirroring.IsRunning && !preparingWifi && !viewChanging;
        stopMirroring.Enabled = usbMirroring.IsRunning || preparingWifi;
        prepareWifi.Enabled = !preparingWifi && !viewChanging && mirroringTransport.SelectedIndex != 2;
        mirroringTransport.Enabled = !preparingWifi && !viewChanging;
        allowAgents.Enabled = !preparingWifi && !viewChanging;
        if (viewChanging || !usingPhoneStream) return;
        bool idlePreview = false;
        if (phoneFrames.TryGetPreviewInfo(out var info, allowStaleJpeg: usbMirroring.CanRetainIdlePreview))
        {
            idlePreview = !info.IsFresh;
            if (info.Sequence != displayedFrame)
            {
                if (!phoneFrames.TryGetSnapshot(out var frame, allowStaleJpeg: usbMirroring.CanRetainIdlePreview)) return;
                try
                {
                    using var stream = new MemoryStream(frame!.ImageBytes, writable: false);
                    using var decoded = new Bitmap(stream);
                    var next = new Bitmap(decoded);
                    phoneImage?.Dispose(); phoneImage = next;
                    displayedFrame = frame.Sequence;
                    pad.Invalidate();
                }
                catch { RevokeImageSharing(); return; }
            }
            previewReady = true;
            shareScreen.Enabled = agentEnabled && CanShareCurrentView;
        }
        else
        {
            previewReady = false;
            if (HasActivePhoneStream) shareScreen.Enabled = agentEnabled && CanShareCurrentView;
            else if (screenSharing || shareScreen.Checked || shareScreen.Enabled) RevokeImageSharing();
            if (phoneImage is not null) { phoneImage.Dispose(); phoneImage = null; pad.Invalidate(); }
        }
        mirroringState.Text = usbMirroring.State == "streaming"
            ? !previewReady ? "Waiting for a fresh phone frame…"
                : idlePreview ? "Screen unchanged · connection active"
                : $"Live iPhone screen · {TransportLabel} · {(usbMirroring.Mode == MirroringMode.Human ? $"{previewFramesPerSecond:0.#} fps preview" : "agent captures") }"
            : PhoneViewMessage().Replace('\n', ' ');
    }

    bool IAgentBackend.AgentEnabled => agentEnabled && !closing;
    bool IAgentBackend.InputEnabled => hid.InputEnabled;
    long IAgentBackend.Generation => Interlocked.Read(ref agentGeneration);
    string? IAgentBackend.SelectedTargetId => hid.SelectedTargetId;
    object IAgentBackend.GetStatus()
    {
        var readiness = GetReadiness();
        return new
    {
        version = ProductInfo.Version, agentEnabled, inputEnabled = hid.InputEnabled,
        bluetoothStarted = hid.IsStarted, targetSelected = hid.SelectedTargetId is not null,
        keyboardSubscribed = readiness.KeyboardSubscribed, pointerSubscribed = readiness.PointerSubscribed,
        nextStep = readiness.NextStep, agentInputReady = readiness.AgentInputReady, agentImageReady = readiness.AgentImageReady,
        previewReady, screenSharing, coordinateMode = "relative_mouse",
        imageSource = usingPhoneStream ? "phone_stream" : "selected_window", mirroringState = usbMirroring.State,
        mirroringMode = usbMirroring.Mode == MirroringMode.Human ? "human" : "agent",
        mirroringTransport = usbMirroring.Transport switch { MirroringTransport.AirPlay => "airplay", MirroringTransport.Wifi => "wifi", _ => "usb" },
        previewFramesPerSecond,
        keyboardLayout = "US", supportsAbsoluteTap = false, supportsMultitouch = false,
        supportsTouchSwipe = false, supportsHeldPointerSwipe = true, supportsFreshObservation = true,
        navigationDestinations = new[] { "home", "search", "previous_app" },
        navigationRequiresCompatibleKeyboardSettings = true, supportsRecentAppsOverview = false
    };
    }
    Task IAgentBackend.SendMouseAsync(byte pressed, int x, int y, int wheel) => hid.SendMouseAsync(pressed, x, y, wheel);
    Task IAgentBackend.SendKeyAsync(byte modifier, byte key) => hid.SendKeyAsync(modifier, key);
    Task IAgentBackend.ReleaseAsync() => hid.ReleaseAllAsync();
    Task<bool> IConfirmedReleaseBackend.TryReleaseAsync() => hid.TryReleaseAllAsync();
    Task IAgentBackend.PauseAsync()
    {
        Interlocked.Increment(ref agentGeneration);
        // Disabling starts synchronously in the core and does not depend on UI focus.
        var pause = hid.SetInputEnabledAsync(false);
        OnUi(() => { inputGeneration++; dx = dy = 0; buttons = 0; lastPoint = null; pointerCalibration.Reset(); suppressAlignmentMouseUp = false; pad.Capture = false; RefreshState(); });
        return pause;
    }
    void IFreshAgentBackend.EnsureImageAccess() => EnsureImageAccess();

    private void EnsureImageAccess()
    {
        if (!agentEnabled || !screenSharing || closing)
            throw new AgentCommandException("screen_sharing_disabled", "Enable separate phone-image sharing in the desktop app before requesting observation.");
        if (usingPhoneStream && usbMirroring.Mode != MirroringMode.Agent)
            throw new AgentCommandException("capture_unavailable", "Switch mirroring to agent mode for fresh observations.");
        if (!usingPhoneStream && !previewReady)
            throw new AgentCommandException("capture_unavailable", "The selected phone viewer is not ready to capture.");
    }

    async Task<AgentScreenshot> IFreshAgentBackend.CaptureFreshAsync(int timeoutMs, CancellationToken token)
    {
        EnsureImageAccess();
        var generation = Interlocked.Read(ref agentGeneration);
        bool phoneStream = usingPhoneStream;
        var result = await FreshObservation.CaptureAsync(lifetime => phoneStream
            ? phoneFrames.CaptureNextScreenshotAsync(timeoutMs, lifetime)
            : agentCapture.CaptureAsync(lifetime), timeoutMs, token);
        token.ThrowIfCancellationRequested();
        EnsureImageAccess();
        if (generation != Interlocked.Read(ref agentGeneration))
            throw new AgentCommandException("state_changed", "Controller state changed during observation.");
        return result;
    }
    async Task<AgentScreenshot> IAgentBackend.CaptureAsync(CancellationToken token)
    {
        if (!agentEnabled || !screenSharing) throw new AgentCommandException("screen_sharing_disabled", "Start the phone image and enable its separate sharing switch in the desktop app.");
        if (usingPhoneStream && usbMirroring.Mode != MirroringMode.Agent) throw new AgentCommandException("capture_unavailable", "Switch to agent mode for fresh phone captures.");
        if (!usingPhoneStream && !previewReady) throw new AgentCommandException("capture_unavailable", "The selected phone viewer is not ready to capture.");
        var generation = Interlocked.Read(ref agentGeneration);
        token.ThrowIfCancellationRequested();
        var result = usingPhoneStream ? phoneFrames.CaptureScreenshot() : await agentCapture.CaptureAsync(token);
        if (!agentEnabled || !screenSharing || generation != Interlocked.Read(ref agentGeneration))
            throw new OperationCanceledException("Screen sharing changed while capturing.");
        return result;
    }
}

internal sealed class BufferedPhonePanel : Panel
{
    public BufferedPhonePanel() { DoubleBuffered = true; ResizeRedraw = true; }
}





