using System.Diagnostics;

namespace IPhoneControl.App;

internal enum MirroringMode { Human, Agent }
internal enum MirroringTransport { Usb, Wifi, AirPlay }

/// <summary>Owns one video helper and a bounded in-memory phone frame stream.</summary>
internal sealed class UsbMirroringSession(LivePhoneFrames frames) : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private Process? process;
    private CancellationTokenSource? shutdown;
    private Task? reader;
    private volatile string state = "stopped";
    private volatile bool stopping;
    private volatile bool preparingWireless;
    private volatile MirroringMode mode = MirroringMode.Agent;
    private volatile MirroringTransport transport = MirroringTransport.Usb;
    private long sessionEpoch;
    public bool IsRunning => reader is { IsCompleted: false };
    public string State => state;
    public MirroringMode Mode => mode;
    public MirroringTransport Transport => transport;
    public string? AirPlayPin { get; private set; }
    public bool CanRetainIdlePreview => !stopping && !preparingWireless && IsRunning && mode == MirroringMode.Human && state == "streaming";
    public event Action<string>? StatusChanged;

    public Task StartAsync() => StartAsync(MirroringMode.Agent, MirroringTransport.Usb);

    public async Task StartAsync(MirroringMode requestedMode, MirroringTransport requestedTransport)
    {
        ValidateOptions(requestedMode, requestedTransport);
        await lifecycle.WaitAsync();
        try
        {
            if (IsRunning && !preparingWireless && mode == requestedMode && transport == requestedTransport) return;
            await StopCoreAsync();
            _ = LaunchHelper(requestedMode, requestedTransport, prepareWireless: false);
        }
        catch
        {
            await StopCoreAsync();
            frames.Clear();
            SetState("unavailable");
            throw;
        }
        finally { lifecycle.Release(); }
    }

    /// <summary>Explicit setup action only; ordinary Start never enables wireless pairing.</summary>
    public async Task<string> PrepareWirelessAsync(CancellationToken cancellationToken = default)
    {
        Task<string> preparation;
        long epoch;
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            cancellationToken.ThrowIfCancellationRequested();
            preparation = LaunchHelper(MirroringMode.Agent, MirroringTransport.Usb, prepareWireless: true);
            epoch = sessionEpoch;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopCoreAsync(); SetState("stopped"); throw;
        }
        catch
        {
            await StopCoreAsync(); SetState("unavailable"); throw;
        }
        finally { lifecycle.Release(); }

        string result;
        try { result = await preparation.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { result = "unavailable"; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { result = "stopped"; }
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            // Another explicit Start/Stop supersedes this setup action. Its older
            // continuation must not stop the replacement helper or overwrite status.
            if (epoch != sessionEpoch) return "stopped";
            await StopCoreAsync().ConfigureAwait(false);
            SetState(result);
            return result;
        }
        finally { lifecycle.Release(); }
    }

    private Task<string> LaunchHelper(MirroringMode requestedMode, MirroringTransport requestedTransport, bool prepareWireless)
    {
        stopping = false;
        mode = requestedMode; transport = requestedTransport; preparingWireless = prepareWireless;
        var (python, helper, stateDirectory, legacyDirectory) = FindRuntime(requestedTransport);
        string? airPlayReceiver = requestedTransport == MirroringTransport.AirPlay ? FindAirPlayRuntime() : null;
        AirPlayPin = requestedTransport == MirroringTransport.AirPlay
            ? System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        UserDataPaths.PrepareMirroringDirectory(stateDirectory,
            requestedTransport == MirroringTransport.AirPlay ? null : legacyDirectory);
        frames.Clear();
        long generation = frames.Generation, epoch = Interlocked.Increment(ref sessionEpoch);
        shutdown = new CancellationTokenSource();
        process = new Process { StartInfo = CreateHelperStartInfo(python, helper, stateDirectory, mode, transport, prepareWireless, airPlayReceiver, AirPlayPin) };
        if (!process.Start()) throw new InvalidOperationException("The mirroring helper could not start.");
        SetState("starting");
        var active = process;
        var lifetime = shutdown.Token;
        var task = Task.Run(() => ReadSessionAsync(active, generation, epoch, requestedMode, prepareWireless, lifetime));
        reader = task;
        return task;
    }

    internal static ProcessStartInfo CreateHelperStartInfo(string python, string helper, string stateDirectory,
        MirroringMode requestedMode, MirroringTransport requestedTransport, bool prepareWireless = false,
        string? airPlayReceiver = null, string? airPlayPin = null)
    {
        ValidateOptions(requestedMode, requestedTransport);
        if (!Path.IsPathFullyQualified(stateDirectory)) throw new ArgumentException("The mirroring state directory must be absolute.", nameof(stateDirectory));
        if (requestedTransport == MirroringTransport.AirPlay)
        {
            if (prepareWireless) throw new ArgumentException("AirPlay does not use paired Wi-Fi preparation.");
            if (string.IsNullOrWhiteSpace(airPlayReceiver) || !Path.IsPathFullyQualified(airPlayReceiver))
                throw new ArgumentException("The AirPlay receiver path must be absolute.", nameof(airPlayReceiver));
            if (airPlayPin is null || airPlayPin.Length != 6 || airPlayPin.Any(c => c < '0' || c > '9'))
                throw new ArgumentException("AirPlay needs a six-digit session code.", nameof(airPlayPin));
        }
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(helper)!
        };
        start.ArgumentList.Add("-I"); start.ArgumentList.Add("-B"); start.ArgumentList.Add("-u"); start.ArgumentList.Add(helper);
        start.ArgumentList.Add("--mode"); start.ArgumentList.Add(requestedMode == MirroringMode.Human ? "human" : "agent");
        if (requestedTransport == MirroringTransport.AirPlay)
        {
            start.ArgumentList.Add("--receiver"); start.ArgumentList.Add(airPlayReceiver!);
            start.ArgumentList.Add("--name"); start.ArgumentList.Add("iPhone Control");
            start.Environment["IPHONE_CONTROL_AIRPLAY_PIN"] = airPlayPin!;
        }
        else
        {
            start.ArgumentList.Add("--transport"); start.ArgumentList.Add(requestedTransport == MirroringTransport.Wifi ? "wifi" : "usb");
        }
        start.ArgumentList.Add("--state-dir"); start.ArgumentList.Add(stateDirectory);
        start.ArgumentList.Add("--max-height"); start.ArgumentList.Add("1600");
        start.ArgumentList.Add("--fps"); start.ArgumentList.Add(requestedMode == MirroringMode.Human ? "30" : "15");
        if (prepareWireless) start.ArgumentList.Add("--prepare-wifi");
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        return start;
    }

    private static void ValidateOptions(MirroringMode requestedMode, MirroringTransport requestedTransport)
    {
        if (!Enum.IsDefined(requestedMode)) throw new ArgumentOutOfRangeException(nameof(requestedMode));
        if (!Enum.IsDefined(requestedTransport)) throw new ArgumentOutOfRangeException(nameof(requestedTransport));
    }

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();
        try { await StopCoreAsync(); SetState("stopped"); }
        finally { lifecycle.Release(); }
    }

    private async Task StopCoreAsync()
    {
        stopping = true;
        Interlocked.Increment(ref sessionEpoch);
        frames.Clear();
        var active = process;
        if (active is not null)
        {
            try
            {
                if (!active.HasExited)
                {
                    await active.StandardInput.WriteLineAsync("stop").WaitAsync(TimeSpan.FromSeconds(1));
                    await active.StandardInput.FlushAsync().WaitAsync(TimeSpan.FromSeconds(1));
                    await active.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            catch { try { if (!active.HasExited) active.Kill(entireProcessTree: true); } catch { } }
        }
        if (shutdown is not null) await shutdown.CancelAsync();
        if (reader is not null) { try { await reader.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        active?.Dispose();
        shutdown?.Dispose();
        process = null; reader = null; shutdown = null;
        preparingWireless = false;
        AirPlayPin = null;
    }

    private async Task<string> ReadSessionAsync(Process active, long generation, long epoch,
        MirroringMode sessionMode, bool prepareWireless, CancellationToken token)
    {
        string finalState = "starting";
        bool Current() => epoch == Volatile.Read(ref sessionEpoch) && !stopping;
        void UpdateState(string value) { finalState = value; if (Current()) SetState(value); }
        // stderr is drained into a bounded discard buffer, never persisted or shown to agents.
        Task errors = Task.CompletedTask;
        try
        {
            errors = DrainErrorsAsync(active.StandardError, token);
            var packets = new PhoneStreamPacketReader(active.StandardOutput.BaseStream);
            await packets.ReadPreambleAsync(token);
            while (true)
            {
                var packet = await packets.ReadPacketAsync(token);
                if (packet is PhoneStreamStatusPacket status)
                {
                    if (!Current()) continue;
                    var value = status.Code;
                    if (!KnownStates.Contains(value)) value = "unavailable";
                    if ((value is not ("starting" or "connecting" or "streaming") ||
                        (transport == MirroringTransport.AirPlay && value == "connecting")) && frames.Clear(generation))
                        generation = frames.Generation;
                    UpdateState(value);
                }
                else if (packet is PhoneStreamImagePacket image)
                {
                    // A deliberate stop invalidates frames immediately but lets the helper
                    // finish its remote teardown. Late packets must not resurrect the view.
                    if (!Current()) continue;
                    if (prepareWireless || (sessionMode == MirroringMode.Agent) != (image.Encoding == PhoneFrameEncoding.Png))
                        throw new InvalidDataException("The helper sent an image for the wrong mirroring mode.");
                    try
                    {
                        if (image.Encoding == PhoneFrameEncoding.Png) frames.Publish(image.ImageBytes, image.Width, image.Height, generation);
                        else frames.PublishJpeg(image.ImageBytes, image.Width, image.Height, generation);
                    }
                    catch (InvalidOperationException) when (frames.Generation != generation) { continue; }
                    UpdateState("streaming");
                }
                else throw new InvalidDataException();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (EndOfStreamException) { if (Current() && finalState is "starting" or "connecting" or "streaming" or "listening") UpdateState("disconnected"); }
        catch { if (Current() && !token.IsCancellationRequested) UpdateState("unavailable"); }
        finally
        {
            frames.Clear(generation);
            try { if (!active.HasExited) active.Kill(entireProcessTree: true); } catch { }
            try { await errors.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        return Current() ? finalState : "stopped";
    }

    private static async Task DrainErrorsAsync(StreamReader error, CancellationToken token)
    {
        var buffer = new char[1024];
        try { while (await error.ReadAsync(buffer.AsMemory(), token) != 0) { } }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    private void SetState(string value)
    {
        if (state == value) return;
        state = value;
        StatusChanged?.Invoke(value);
    }

    public static string Describe(string code) => code switch
    {
        "stopped" => "Phone mirroring is off.",
        "starting" or "connecting" => "Connecting to the iPhone…",
        "streaming" => "Live iPhone screen",
        "listening" => "On iPhone: Control Center → Screen Mirroring → iPhone Control.",
        "device_not_found" => "Connect and unlock the iPhone using its USB cable.",
        "multiple_devices" => "Connect only the iPhone you want to mirror.",
        "pairing_required" => "Unlock the iPhone and accept Trust This Computer.",
        "developer_mode_required" => "Enable Developer Mode on the iPhone before USB mirroring.",
        "developer_support_required" => "Prepare Apple developer display support before starting USB mirroring.",
        "missing_dependency" => "Install the mirroring runtime using the setup script.",
        "wireless_setup_required" => "Connect the iPhone by USB and prepare Wi-Fi mirroring first.",
        "wireless_device_not_found" => "Keep the prepared iPhone and PC on the same network, then try Wi-Fi again.",
        "wireless_ready" => "Wi-Fi mirroring is prepared. Select Wi-Fi and start the phone view.",
        "disconnected" => "The phone stream disconnected. Reconnect, then start mirroring again.",
        _ => "Phone mirroring could not continue. Check the phone connection and setup guide."
    };

    private static readonly HashSet<string> KnownStates = ["starting", "connecting", "streaming", "listening", "device_not_found", "multiple_devices", "pairing_required", "developer_mode_required", "developer_support_required", "missing_dependency", "wireless_setup_required", "wireless_device_not_found", "wireless_ready", "disconnected", "unavailable"];

    private static List<string> RuntimeRoots()
    {
        var roots = new List<string> { AppContext.BaseDirectory };
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 5 && directory.Parent is not null; i++)
        {
            directory = directory.Parent;
            if (File.Exists(Path.Combine(directory.FullName, "src", "IPhoneControl.App", "IPhoneControl.App.csproj"))) roots.Add(directory.FullName);
        }
        return roots;
    }

    private static string FindAirPlayRuntime()
    {
        var configured = Environment.GetEnvironmentVariable("IPHONE_CONTROL_AIRPLAY_RECEIVER");
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured) && File.Exists(configured)) return configured;
        return RuntimeRoots().SelectMany(root => new[] { Path.Combine(root, "airplay-runtime", "uxplay.exe"),
            Path.Combine(root, ".tools", "airplay", "runtime", "uxplay.exe") }).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("The AirPlay receiver runtime is not installed. Follow the AirPlay setup guide first.");
    }

    private static (string Python, string Helper, string StateDirectory, string LegacyDirectory) FindRuntime(MirroringTransport requestedTransport) =>
        ResolveRuntime(RuntimeRoots(), Environment.GetEnvironmentVariable("IPHONE_CONTROL_MIRROR_PYTHON"), UserDataPaths.Current, requestedTransport);

    internal static (string Python, string Helper, string StateDirectory, string LegacyDirectory) ResolveRuntime(
        IReadOnlyList<string> roots, string? configuredPython, UserDataPaths userData, MirroringTransport requestedTransport)
    {
        if (roots.Count == 0 || roots.Any(root => !Path.IsPathFullyQualified(root)))
            throw new ArgumentException("Runtime search directories must be absolute.", nameof(roots));
        string helperName = requestedTransport == MirroringTransport.AirPlay ? "airplay_receiver.py" : "receiver.py";
        string? helper = roots.SelectMany(root => new[] { Path.Combine(root, "mirroring", helperName), Path.Combine(root, "scripts", "mirroring", helperName) }).FirstOrDefault(File.Exists);
        string? legacyPython = roots.SelectMany(root => new[] { Path.Combine(root, ".tools", "mirroring", "venv", "Scripts", "python.exe"),
            Path.Combine(root, "mirroring-runtime", "Scripts", "python.exe"), Path.Combine(root, ".tools", "mirroring-venv", "Scripts", "python.exe") }).FirstOrDefault(File.Exists);
        string? packagedPython = requestedTransport == MirroringTransport.AirPlay
            ? roots.Select(root => Path.Combine(root, "python-runtime", "python.exe")).FirstOrDefault(File.Exists) : null;
        bool useConfigured = !string.IsNullOrWhiteSpace(configuredPython) && Path.IsPathFullyQualified(configuredPython) && File.Exists(configuredPython);
        string? python = useConfigured ? configuredPython : packagedPython ?? (File.Exists(userData.PythonExecutable) ? userData.PythonExecutable : legacyPython);
        if (helper is null || python is null) throw new InvalidOperationException("The mirroring runtime is not ready. Run the mirroring setup script first.");
        python = Path.GetFullPath(python);
        // Preserve the old selection when upgrading to the per-user interpreter; never relocate a venv.
        string previousPython = useConfigured ? python : legacyPython ?? python;
        string legacyRoot = roots.FirstOrDefault(root => previousPython.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ?? roots[0];
        return (python, helper, userData.MirroringDirectory, Path.Combine(legacyRoot, ".tools", "mirroring"));
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
