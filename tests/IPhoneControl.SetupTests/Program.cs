using System.Text.Json;
using IPhoneControl.App;

int passed = 0;
static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
void Test(string name, Action test) { test(); passed++; Console.WriteLine("PASS " + name); }
string[] paths =
[
    @"C:\Tools\iPhone Control\iphone-control-agent.exe",
    @"D:\Apps\O'Brien\iphone-control-agent.exe",
    @"C:\Apps\$literal`name; & (item)\iphone-control-agent.exe",
    @"C:\Apps\日本語\München\iphone-control-agent.exe",
    @"C:\Apps\📱\iphone-control-agent.exe",
    @"C:\Apps\literal\uD83D\uDCF1\iphone-control-agent.exe"
];

if (args is ["--powershell-fixtures"])
{
    Console.Write(JsonSerializer.Serialize(paths.Select(path => new
    {
        path,
        codex = AgentSetupContent.Get(AgentClient.Codex, path).SetupText.Split('\n')[0],
        claude = AgentSetupContent.Get(AgentClient.ClaudeCode, path).SetupText.Split('\n')[0],
        status = AgentSetupContent.CliExamples(path).Split('\n')[1]
    })));
    return;
}

if (args is ["--config-fixtures"])
{
    Console.Write(JsonSerializer.Serialize(paths.Select(path => new
    {
        path,
        codex = AgentSetupContent.CodexToml(path),
        hermes = AgentSetupContent.HermesYaml(path),
        claude = AgentSetupContent.ClaudeDesktopJson(path)
    })));
    return;
}

Test("Claude JSON round-trips spaces, apostrophes, shell punctuation and Unicode", () =>
{
    foreach (var path in paths)
    {
        using var json = JsonDocument.Parse(AgentSetupContent.Get(AgentClient.ClaudeDesktop, path).SetupText);
        var servers = json.RootElement.GetProperty("mcpServers");
        Require(servers.EnumerateObject().Count() == 1, "Unrequested server entry generated");
        var server = servers.GetProperty("iphone-control");
        Require(server.GetProperty("command").GetString() == path, "Executable path changed");
        Require(server.GetProperty("args").EnumerateArray().Select(item => item.GetString()).SequenceEqual(["mcp"]), "Wrong launch arguments");
        Require(!server.TryGetProperty("url", out _), "Local bridge must not become HTTP");
    }
});
Test("Codex TOML uses one quoted path and exactly the stdio argument", () =>
{
    foreach (var path in paths)
    {
        var lines = AgentSetupContent.CodexToml(path).Split('\n');
        Require(lines.Length == 3 && lines[0] == "[mcp_servers.iphone-control]", "Unexpected TOML shape");
        Require(JsonSerializer.Deserialize<string>(lines[1]["command = ".Length..]) == path, "TOML basic-string path changed");
        Require(lines[2] == "args = [\"mcp\"]", "Wrong MCP argument");
    }
});
Test("Hermes YAML uses its own schema and a JSON-compatible double-quoted scalar", () =>
{
    foreach (var path in paths)
    {
        var yaml = AgentSetupContent.Get(AgentClient.Hermes, path).SetupText.Split('\n');
        Require(yaml.Length == 4 && yaml[0] == "mcp_servers:" && yaml[1] == "  iphone_control:", "Wrong Hermes schema");
        Require(JsonSerializer.Deserialize<string>(yaml[2]["    command: ".Length..]) == path, "YAML command path changed");
        Require(yaml[3] == "    args: [\"mcp\"]", "Wrong Hermes args");
    }
});
Test("PowerShell examples quote the executable as a single literal argument", () =>
{
    foreach (var path in paths)
    {
        string quoted = "'" + path.Replace("'", "''") + "'";
        Require(AgentSetupContent.Get(AgentClient.Codex, path).SetupText.StartsWith("codex mcp add iphone-control -- " + quoted + " mcp\n"), "Codex command is not literal");
        Require(AgentSetupContent.Get(AgentClient.ClaudeCode, path).SetupText.StartsWith("claude mcp add --transport stdio --scope user iphone-control -- " + quoted + " mcp\n"), "Claude Code command is not literal");
        Require(AgentSetupContent.CliExamples(path).Contains("& " + quoted + " status"), "Direct CLI is missing its call operator or literal path");
    }
});
Test("all client prompts use only the supplied runtime path and a status-only first check", () =>
{
    foreach (var client in Enum.GetValues<AgentClient>())
    {
        var profile = AgentSetupContent.Get(client, paths[2]);
        Require(profile.Prompt.Contains(paths[2]) && !profile.Prompt.Contains(paths[0]), "A placeholder or another installation leaked into prompt");
        Require(profile.Prompt.Contains("Do not move, click, type, capture a screenshot or pause the phone during this connection check."), "Connection test can trigger phone side effects");
        Require(profile.Prompt.Contains("relative HID units") && profile.Prompt.Contains("frame_stale"), "Operational limits missing");
        Require(profile.Prompt.Contains("Use iphone_pause when the task is finished."), "Task shutdown instruction missing");
        Require(Uri.TryCreate(profile.SourceUrl, UriKind.Absolute, out var source) && source.Scheme == "https", "Official reference missing");
    }
});
Test("configuration instructions preserve other servers and distinguish Desktop from web", () =>
{
    foreach (var client in Enum.GetValues<AgentClient>())
        Require(AgentSetupContent.Get(client, paths[0]).Steps.Contains("other", StringComparison.OrdinalIgnoreCase), "Merge instructions missing");
    var desktop = AgentSetupContent.Get(AgentClient.ClaudeDesktop, paths[0]);
    Require(desktop.Steps.Contains("web or a phone") && desktop.Prompt.Contains("Do not claim a chat prompt registered a server."), "Desktop capability boundary missing");
});
Test("shareable guides contain no installation-specific data on any copy surface", () =>
{
    foreach (var client in Enum.GetValues<AgentClient>())
    {
        var first = AgentSetupContent.CreateGuide(client, paths[0], true);
        var relocated = AgentSetupContent.CreateGuide(client, paths[3], true);
        Require(first == relocated, "A shareable guide depends on the local installation");
        foreach (string text in new[] { first.Profile.SetupText, first.Profile.Steps, first.Profile.Prompt, first.CliExamples })
        {
            Require(text.Contains("<INSTALL_FOLDER>"), "A copy surface lost the replaceable folder");
            Require(!text.Contains(paths[0]) && !text.Contains(paths[3]), "Local path leaked into template");
        }
        Require(first.Profile.Prompt.StartsWith("SHAREABLE TEMPLATE: Replace") && first.CliExamples.StartsWith("# SHAREABLE TEMPLATE: Replace"), "Template can be mistaken for a runnable local command");
    }
});
Test("switching back from a template restores the correct runnable installation", () =>
{
    foreach (var client in Enum.GetValues<AgentClient>())
    {
        _ = AgentSetupContent.CreateGuide(client, paths[0], true);
        var local = AgentSetupContent.CreateGuide(client, paths[1], false);
        Require(local.Profile == AgentSetupContent.Get(client, paths[1]), "Local setup changed");
        Require(local.CliExamples == AgentSetupContent.CliExamples(paths[1]), "CLI retained a template or another install path");
        Require(!local.Profile.Prompt.Contains("<INSTALL_FOLDER>"), "Local prompt contains an unresolved placeholder");
    }
});
Test("CLI screenshots use a new temporary filename rather than a fixed overwrite target", () =>
{
    string examples = AgentSetupContent.CliExamples(paths[0]);
    Require(examples.Contains("[IO.Path]::GetTempPath()") && examples.Contains("[guid]::NewGuid()") && examples.Contains("--output $phoneImagePath"), "Screenshot files can collide or land in the public source tree");
});
Test("control characters and empty paths cannot inject extra setup lines", () =>
{
    foreach (string bad in new[] { "", " ", "C:\\Apps\\bad\nname.exe", "C:\\Apps\\bad\rname.exe", "C:\\Apps\\bad\0name.exe" })
    {
        bool profileRejected = false, cliRejected = false;
        try { AgentSetupContent.Get(AgentClient.Codex, bad); } catch (ArgumentException) { profileRejected = true; }
        try { AgentSetupContent.CliExamples(bad); } catch (ArgumentException) { cliRejected = true; }
        Require(profileRejected && cliRejected, "Unsafe path accepted");
    }
});
Test("invalid Unicode is rejected while supplementary Unicode stays literal in TOML", () =>
{
    bool rejected = false;
    try { AgentSetupContent.Get(AgentClient.Codex, "C:\\Apps\\\ud83d\\agent.exe"); } catch (ArgumentException) { rejected = true; }
    Require(rejected, "Unpaired Unicode surrogate accepted");
    Require(AgentSetupContent.CodexToml(paths[4]).Contains("📱"), "TOML cannot use JSON surrogate-pair escapes");
});
Test("unknown client is rejected and no default client is silently substituted", () =>
{
    bool rejected = false;
    try { AgentSetupContent.Get((AgentClient)999, paths[0]); } catch (ArgumentOutOfRangeException) { rejected = true; }
    Require(rejected, "Unknown client accepted");
});
Test("session readiness covers all permission combinations without granting access", () =>
{
    for (int bits = 0; bits < 256; bits++)
    {
        bool Flag(int bit) => (bits & (1 << bit)) != 0;
        var state = new SessionReadiness(Flag(0), Flag(1), Flag(2), Flag(3), Flag(4), Flag(5), Flag(6), Flag(7));
        Require(state.ControlReady == (Flag(0) && Flag(1) && Flag(4) && (Flag(2) || Flag(3))), "Control readiness is wrong");
        Require(state.AgentInputReady == (Flag(5) && state.ControlReady), "Agent input readiness bypasses permission");
        Require(state.AgentImageReady == (Flag(5) && Flag(6) && Flag(7)), "Image readiness bypasses permission");
        Require(!string.IsNullOrWhiteSpace(state.NextStep), "Missing next step");
        var summary = state.SupportSummary("test-version");
        Require(summary.Contains("test-version") && summary.Contains(state.NextStep), "Support summary missing guidance");
    }
});
Test("readiness recommends the first missing step and allows keyboard-only or pointer-only phones", () =>
{
    var state = new SessionReadiness(false, false, false, false, false, false, false, false);
    Require(state.NextStep.StartsWith("Start Bluetooth"), "Wrong disconnected guidance");
    state = state with { BluetoothStarted = true };
    Require(state.NextStep.StartsWith("Pair your iPhone"), "Wrong target guidance");
    state = state with { TargetSelected = true };
    Require(state.NextStep.StartsWith("Wait for"), "Wrong subscription guidance");
    state = state with { KeyboardSubscribed = true };
    Require(state.NextStep.StartsWith("Choose Enable"), "Wrong paused guidance");
    state = state with { InputEnabled = true };
    Require(state.ControlReady && state.NextStep.StartsWith("Control is ready"), "Keyboard-only input not ready");
    state = state with { KeyboardSubscribed = false, PointerSubscribed = true, PreviewReady = true, AgentEnabled = true };
    Require(state.AgentInputReady && !state.AgentImageReady && state.NextStep.StartsWith("Agent input"), "Sharing must remain independent");
    state = state with { ScreenSharing = true };
    Require(state.AgentImageReady && state.NextStep.StartsWith("Ready."), "Fully ready guidance missing");
});
Test("fractional pointer gain retains slow movement instead of rounding each event away", () =>
{
    var calibration = new PointerCalibration();
    int x = 0, y = 0;
    for (int i = 0; i < 20; i++) { var p = calibration.Scale(1, -1, 0.25); x += p.X; y += p.Y; }
    Require(x == 5 && y == -5, "Fractional movement was lost");
});
Test("alignment consumes exactly one local anchor and blocks motion while armed", () =>
{
    var calibration = new PointerCalibration();
    calibration.BeginAlignment();
    Require(calibration.AlignmentPending && calibration.Scale(100, 100, 1) == (0, 0), "Alignment leaked motion");
    Require(calibration.ConsumeAlignment() && !calibration.ConsumeAlignment(), "Alignment did not consume exactly once");
    Require(calibration.Scale(4, -3, 1) == (4, -3), "Motion did not resume");
});
Test("pointer reset cancels alignment and fractional residue", () =>
{
    var calibration = new PointerCalibration();
    calibration.Scale(1, 1, 0.5); calibration.Reset();
    Require(calibration.Scale(1, 1, 0.5) == (0, 0), "Old fraction survived reset");
    calibration.BeginAlignment(); calibration.Reset();
    Require(!calibration.AlignmentPending && !calibration.ConsumeAlignment(), "Reset retained anchor state");
});
Test("pointer gain rejects invalid values and bounds extreme displacement", () =>
{
    var calibration = new PointerCalibration();
    foreach (var gain in new[] { double.NaN, double.PositiveInfinity, 0, 0.09, 8.01 })
    {
        bool rejected = false;
        try { calibration.Scale(1, 1, gain); } catch (ArgumentOutOfRangeException) { rejected = true; }
        Require(rejected, "Invalid gain accepted");
    }
    Require(calibration.Scale(int.MaxValue, int.MinValue, 8) == (16000, -16000), "Movement escaped bounds");
});
Test("changing gain while alignment is armed cannot turn its anchor into a phone click", () =>
{
    var calibration = new PointerCalibration();
    calibration.BeginAlignment();
    calibration.ClearFractionalMotion();
    Require(calibration.AlignmentPending && calibration.Scale(100, 50, 2) == (0, 0), "Gain change removed alignment guard");
    Require(calibration.ConsumeAlignment(), "Next anchor click was not consumed");
});
Test("agent guide discovers capabilities and keeps the feedback loop persistent", () =>
{
    Require(AgentSetupContent.ToolReference.Contains("iphone_capabilities") &&
        AgentSetupContent.ToolReference.Contains("iphone_type_text") &&
        AgentSetupContent.ToolReference.Contains("one MCP stdio process"), "New tool/session guidance missing");
    foreach (var client in Enum.GetValues<AgentClient>())
    {
        var prompt = AgentSetupContent.Get(client, paths[0]).Prompt;
        Require(prompt.Contains("iphone_capabilities and iphone_status") &&
            prompt.Contains("Do not move, click, type, capture a screenshot or pause"), "Read-only discovery boundary missing");
    }
});
Console.WriteLine($"All {passed} setup-content checks passed. No agent config, phone, network or clipboard was accessed.");

