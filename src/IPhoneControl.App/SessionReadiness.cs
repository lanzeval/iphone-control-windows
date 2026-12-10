namespace IPhoneControl.App;

/// <summary>Identifier-free session guidance. Never includes names, paths, images or pairing data.</summary>
internal sealed record SessionReadiness(bool BluetoothStarted, bool TargetSelected,
    bool KeyboardSubscribed, bool PointerSubscribed, bool InputEnabled,
    bool AgentEnabled, bool PreviewReady, bool ScreenSharing)
{
    public bool ControlReady => BluetoothStarted && TargetSelected && InputEnabled && (KeyboardSubscribed || PointerSubscribed);
    public bool AgentInputReady => AgentEnabled && ControlReady;
    public bool AgentImageReady => AgentEnabled && PreviewReady && ScreenSharing;
    public string NextStep => !BluetoothStarted ? "Start Bluetooth in Connect to add mouse and keyboard."
        : !TargetSelected ? "Pair your iPhone, then choose it in Connect."
        : !KeyboardSubscribed && !PointerSubscribed ? "Wait for the selected iPhone to connect its keyboard or pointer."
        : !InputEnabled ? "Choose Enable control in Connect when you are ready."
        : !PreviewReady ? "Control is ready. Start mirroring to see your phone here."
        : AgentEnabled && !ScreenSharing ? "Agent input is ready. Enable image sharing only if your agent needs to see the phone."
        : "Ready. Pause control at any time with the Pause button or Escape.";

    public string Summary => $"Screen: {(PreviewReady ? "ready" : "not ready")}\n" +
        $"Control: {(ControlReady ? "enabled" : "paused / not connected")}\n" +
        $"Selected phone: keyboard {(KeyboardSubscribed ? "connected" : "not connected")}, pointer {(PointerSubscribed ? "connected" : "not connected")}\n" +
        $"Agent access: {(AgentEnabled ? "allowed" : "off")} | Image sharing: {(ScreenSharing ? "on" : "off")}\n\n{NextStep}";

    public string SupportSummary(string version) => $"iPhone Control {version}\n{Summary}\n\n" +
        "Input: relative mouse; US keyboard; no multitouch.\n" +
        "This summary excludes device names, identifiers, paths, pairing codes, screenshots and activity logs.";
}
