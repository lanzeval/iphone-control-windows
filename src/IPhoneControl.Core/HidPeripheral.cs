using System.Collections.Concurrent;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace IPhoneControl.Core;

public sealed record HidTarget(string DeviceId, string Name, bool KeyboardSubscribed, bool MouseSubscribed)
{
    public string DisplayName => $"{Name} ({(KeyboardSubscribed ? "keyboard" : "")}{(KeyboardSubscribed && MouseSubscribed ? " + " : "")}{(MouseSubscribed ? "pointer" : "")})";
    public override string ToString() => DisplayName;
}

/// <summary>
/// An encrypted, report-protocol BLE keyboard and mouse. It never broadcasts input.
/// Starting advertising does not enable input or select a target.
/// Events may originate on a Windows callback thread; consumers must marshal UI updates.
/// </summary>
public sealed class HidPeripheral : IAsyncDisposable
{
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly ConcurrentDictionary<string, BluetoothLEDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, GattSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _suspended = new(StringComparer.OrdinalIgnoreCase);
    private GattServiceProvider? _provider;
    private GattServiceProvider? _batteryProvider;
    private GattLocalCharacteristic? _keyboard;
    private GattLocalCharacteristic? _mouse;
    private TaskCompletionSource<bool>? _advertisingReady;
    private byte[] _lastKeyboard = new byte[HidReports.KeyboardLength];
    private byte[] _lastMouse = new byte[HidReports.MouseLength];
    private volatile bool _started;
    private volatile bool _enabled;
    private volatile bool _disposed;
    private volatile bool _stopping;
    private long _inputGeneration;
    private int _advertisingRequested;
    private BluetoothError _lastAdvertisingError = BluetoothError.Success;
    private string? _selectedId;
    private DateTime _lastNotificationUtc = DateTime.MinValue;

    public bool IsStarted => _started;
    public bool InputEnabled => _enabled;
    public string? SelectedTargetId => _selectedId;
    public int KeyboardSubscriberCount => LiveClients(_keyboard).Count;
    public int MouseSubscriberCount => LiveClients(_mouse).Count;
    public string AdvertisementStatus => _provider?.AdvertisementStatus.ToString() ?? "Not created";
    public event Action<string>? StatusChanged;
    public event Action? TargetsChanged;

    public IReadOnlyList<HidTarget> Targets
    {
        get
        {
            var keyboards = LiveClients(_keyboard).Select(Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mice = LiveClients(_mouse).Select(Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return keyboards.Union(mice, StringComparer.OrdinalIgnoreCase).Select(id =>
                new HidTarget(id, _devices.TryGetValue(id, out var d) && !string.IsNullOrWhiteSpace(d.Name)
                    ? d.Name : ShortId(id), keyboards.Contains(id), mice.Contains(id))).ToArray();
        }
    }

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started) return;
            _enabled = false;
            _selectedId = null;
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Windows returned no Bluetooth adapter.");
            if (!adapter.IsLowEnergySupported || !adapter.IsPeripheralRoleSupported)
                throw new NotSupportedException("This Bluetooth adapter/driver does not expose BLE peripheral mode.");
            var radio = await adapter.GetRadioAsync().AsTask().ConfigureAwait(false);
            if (radio.State != RadioState.On) throw new InvalidOperationException("Bluetooth is off. Turn it on in Windows Settings.");
            Report($"Adapter supports BLE peripheral mode; radio is {radio.State}.");

            if (_provider is null) await CreateServicesAsync().ConfigureAwait(false);
            _advertisingReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _advertisingRequested, 1);
            _provider!.StartAdvertising(new GattServiceProviderAdvertisingParameters
            {
                IsConnectable = true,
                IsDiscoverable = true
            });
            // Some drivers emit an initial Aborted event while acquiring the advertising set.
            // Only a real Started event satisfies this check.
            if (_provider.AdvertisementStatus is GattServiceProviderAdvertisementStatus.Started or
                GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData)
                _advertisingReady.TrySetResult(true);
            try { await _advertisingReady.Task.WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                throw new InvalidOperationException($"Bluetooth advertising did not start (status: {_provider.AdvertisementStatus}; Windows result: {_lastAdvertisingError}).");
            }
            _started = true;
            Report($"Advertising encrypted keyboard and mouse as {Environment.MachineName}. Input is disabled.");
            await RefreshTargetsAsync().ConfigureAwait(false);
        }
        catch
        {
            _enabled = false;
            _started = false;
            StopAdvertisingSafely(_provider);
            throw;
        }
        finally { _lifecycle.Release(); }
    }

    private async Task CreateServicesAsync()
    {
        var serviceResult = await GattServiceProvider.CreateAsync(HidDescriptors.Uuid(0x1812)).AsTask().ConfigureAwait(false);
        EnsureSuccess(serviceResult.Error, "Create standard HID service (0x1812)");
        var provider = serviceResult.ServiceProvider;
        var service = provider.Service;
        try
        {
            await ReadOnlyAsync(service, 0x2A4A, [0x11, 0x01, 0x00, 0x02]).ConfigureAwait(false);
            await ReadOnlyAsync(service, 0x2A4B, HidDescriptors.ReportMap).ConfigureAwait(false);
            var control = await CharacteristicAsync(service, 0x2A4C,
                GattCharacteristicProperties.WriteWithoutResponse).ConfigureAwait(false);
            control.WriteRequested += ControlWriteRequested;
            _keyboard = await InputAsync(service, 1, true).ConfigureAwait(false);
            await KeyboardOutputAsync(service).ConfigureAwait(false);
            _mouse = await InputAsync(service, 2, false).ConfigureAwait(false);
            // Report protocol only: do not advertise boot protocol modes we cannot implement.
            var battery = await GattServiceProvider.CreateAsync(HidDescriptors.Uuid(0x180F)).AsTask().ConfigureAwait(false);
            EnsureSuccess(battery.Error, "Create battery service");
            _batteryProvider = battery.ServiceProvider;
            await ReadOnlyAsync(_batteryProvider.Service, 0x2A19, [100]).ConfigureAwait(false);
            provider.AdvertisementStatusChanged += AdvertisingChanged;
            _provider = provider;
            Report("HID service created with encrypted input reports and targeted notifications.");
        }
        catch
        {
            StopAdvertisingSafely(provider);
            _keyboard = null;
            _mouse = null;
            _batteryProvider = null;
            throw;
        }
    }

    private async Task<GattLocalCharacteristic> CharacteristicAsync(GattLocalService service, ushort id,
        GattCharacteristicProperties properties, byte[]? value = null)
    {
        var parameters = new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = properties,
            ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
            WriteProtectionLevel = GattProtectionLevel.EncryptionRequired
        };
        if (value is not null) parameters.StaticValue = Buffer(value);
        var result = await service.CreateCharacteristicAsync(HidDescriptors.Uuid(id), parameters).AsTask().ConfigureAwait(false);
        EnsureSuccess(result.Error, $"Create characteristic 0x{id:X4}");
        return result.Characteristic;
    }

    private Task<GattLocalCharacteristic> ReadOnlyAsync(GattLocalService service, ushort id, byte[] value) =>
        CharacteristicAsync(service, id, GattCharacteristicProperties.Read, value);

    private async Task<GattLocalCharacteristic> InputAsync(GattLocalService service, byte reportId, bool keyboard)
    {
        var characteristic = await CharacteristicAsync(service, 0x2A4D,
            GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify).ConfigureAwait(false);
        await ReferenceAsync(characteristic, reportId, 1).ConfigureAwait(false);
        characteristic.ReadRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync().AsTask().ConfigureAwait(false);
                if (request is null) return;
                var selected = string.Equals(args.Session.DeviceId.Id, _selectedId, StringComparison.OrdinalIgnoreCase);
                request.RespondWithValue(Buffer(selected && _enabled
                    ? keyboard ? _lastKeyboard : _lastMouse
                    : new byte[keyboard ? HidReports.KeyboardLength : HidReports.MouseLength]));
            }
            catch (Exception ex) { Report($"Input-report read failed: {ex.Message}"); }
            finally { deferral.Complete(); }
        };
        characteristic.SubscribedClientsChanged += (_, _) => { _ = RefreshTargetsAsync(); };
        return characteristic;
    }

    private static async Task ReferenceAsync(GattLocalCharacteristic characteristic, byte id, byte type)
    {
        var result = await characteristic.CreateDescriptorAsync(HidDescriptors.Uuid(0x2908),
            new GattLocalDescriptorParameters
            {
                ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
                StaticValue = Buffer([id, type])
            }).AsTask().ConfigureAwait(false);
        EnsureSuccess(result.Error, "Create report reference");
        // The platform creates the 0x2902 notification descriptor itself.
    }

    private async Task KeyboardOutputAsync(GattLocalService service)
    {
        var output = await CharacteristicAsync(service, 0x2A4D,
            GattCharacteristicProperties.Read | GattCharacteristicProperties.Write |
            GattCharacteristicProperties.WriteWithoutResponse).ConfigureAwait(false);
        await ReferenceAsync(output, 1, 2).ConfigureAwait(false);
        var leds = new ConcurrentDictionary<string, byte>();
        output.ReadRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync().AsTask().ConfigureAwait(false);
                request?.RespondWithValue(Buffer([leds.GetValueOrDefault(args.Session.DeviceId.Id)]));
            }
            catch (Exception ex) { Report($"Keyboard LED read failed: {ex.Message}"); }
            finally { deferral.Complete(); }
        };
        output.WriteRequested += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync().AsTask().ConfigureAwait(false);
                if (request is null) return;
                CryptographicBuffer.CopyToByteArray(request.Value, out var bytes);
                if (bytes.Length != 1)
                {
                    if (request.Option == GattWriteOption.WriteWithResponse) request.RespondWithProtocolError(0x0D);
                    return;
                }
                leds[args.Session.DeviceId.Id] = bytes[0];
                if (request.Option == GattWriteOption.WriteWithResponse) request.Respond();
            }
            catch (Exception ex) { Report($"Keyboard LED write failed: {ex.Message}"); }
            finally { deferral.Complete(); }
        };
    }

    private async void ControlWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync().AsTask().ConfigureAwait(false);
            if (request is null) return;
            CryptographicBuffer.CopyToByteArray(request.Value, out var bytes);
            if (bytes.Length == 1 && bytes[0] <= 1)
            {
                var id = args.Session.DeviceId.Id;
                _suspended[id] = bytes[0] == 0;
                if (bytes[0] == 0 && string.Equals(id, _selectedId, StringComparison.OrdinalIgnoreCase))
                {
                    InvalidateInput();
                    _lastKeyboard = new byte[HidReports.KeyboardLength];
                    _lastMouse = new byte[HidReports.MouseLength];
                    Report("iPhone suspended the HID connection. Input disabled; enable again after it wakes.");
                    RaiseTargetsChanged();
                }
            }
            if (request.Option == GattWriteOption.WriteWithResponse) request.Respond();
        }
        catch (Exception ex) { Report($"HID control write failed: {ex.Message}"); }
        finally { deferral.Complete(); }
    }

    private void AdvertisingChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        _lastAdvertisingError = args.Error;
        Report($"Advertising: {args.Status}; Windows result: {args.Error}.");
        if (args.Status is GattServiceProviderAdvertisementStatus.Started or
            GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData)
        {
            if (args.Status == GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData)
                Report("Advertising started with incomplete advertisement data; phone discovery may be degraded.");
            _advertisingReady?.TrySetResult(true);
        }
        else if (_started && args.Status is GattServiceProviderAdvertisementStatus.Aborted or GattServiceProviderAdvertisementStatus.Stopped)
        {
            _started = false;
            InvalidateInput();
            RaiseTargetsChanged();
        }
    }

    public async Task SelectTargetAsync(string? deviceId)
    {
        await SetInputEnabledAsync(false).ConfigureAwait(false);
        if (deviceId is not null && !Targets.Any(t => string.Equals(t.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The selected device is no longer subscribed. Pair or reconnect it first.");
        _selectedId = deviceId;
        Report(deviceId is null ? "No target selected." : "Target selected. Input remains disabled until you enable it.");
        RaiseTargetsChanged();
    }

    public async Task SetInputEnabledAsync(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long requestGeneration = Interlocked.Increment(ref _inputGeneration);
        if (!enabled) _enabled = false; // Stop new sends before waiting for any outstanding notification.
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!enabled)
            {
                _enabled = false; // An earlier Enable may have been waiting inside this same gate.
                await ReleaseInternalAsync().ConfigureAwait(false);
            }
            else
            {
                if (!_started || _stopping) throw new InvalidOperationException("Start Bluetooth advertising first.");
                if (_selectedId is null || !Targets.Any(t => string.Equals(t.DeviceId, _selectedId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Select a subscribed iPhone before enabling input.");
                if (_suspended.GetValueOrDefault(_selectedId)) throw new InvalidOperationException("The selected iPhone has suspended input. Wake it first.");
                await ReleaseInternalAsync().ConfigureAwait(false);
                if (requestGeneration != Volatile.Read(ref _inputGeneration)) return;
                if (!_started || _stopping || _selectedId is null || _suspended.GetValueOrDefault(_selectedId) ||
                    !Targets.Any(t => string.Equals(t.DeviceId, _selectedId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("The target disconnected while enabling input. Reconnect it first.");
                _enabled = true;
            }
        }
        finally { _sendGate.Release(); }
        Report(enabled ? "Input enabled for the selected device only." : "Input disabled; released held keys and buttons where reachable.");
        RaiseTargetsChanged();
    }

    /// <summary>Sends a keyboard state; key=0/modifier=0 releases. This is not an automatic tap.</summary>
    public Task SendKeyAsync(byte modifier, byte key) => SendAsync(true, HidReports.Keyboard(modifier, key));
    public Task SendMouseAsync(byte buttons, int dx, int dy, int wheel = 0) => SendAsync(false, HidReports.Mouse(buttons, dx, dy, wheel));

    private async Task SendAsync(bool keyboard, byte[] payload)
    {
        if (!_enabled) throw new InvalidOperationException("Input is disabled.");
        var targetWhenQueued = _selectedId;
        long generationWhenQueued = Volatile.Read(ref _inputGeneration);
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_enabled || !_started || _selectedId is null) throw new InvalidOperationException("Input is disabled or the target is unavailable.");
            if (generationWhenQueued != Volatile.Read(ref _inputGeneration) ||
                !string.Equals(targetWhenQueued, _selectedId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Target changed while input was queued; the old input was discarded.");
            if (_suspended.GetValueOrDefault(_selectedId)) throw new InvalidOperationException("The target has suspended input.");
            var characteristic = keyboard ? _keyboard : _mouse;
            var client = LiveClients(characteristic).FirstOrDefault(c => string.Equals(Id(c), _selectedId, StringComparison.OrdinalIgnoreCase));
            if (client is null) throw new InvalidOperationException($"The selected iPhone has not subscribed to {(keyboard ? "keyboard" : "pointer")} input.");
            await NotifyAsync(characteristic!, client, payload, requireEnabled: true).ConfigureAwait(false);
            if (keyboard) _lastKeyboard = payload;
            else _lastMouse = HidReports.Mouse(payload[0], 0, 0);
        }
        catch
        {
            InvalidateInput();
            await ReleaseInternalAsync().ConfigureAwait(false);
            Report("Input disabled because a notification failed. Check the connection and explicitly enable again.");
            RaiseTargetsChanged();
            throw;
        }
        finally { _sendGate.Release(); }
    }

    private async Task NotifyAsync(GattLocalCharacteristic characteristic, GattSubscribedClient client, byte[] payload, bool requireEnabled = false)
    {
        // Completion means queued, not delivered. Pace state changes so press/release cannot
        // overwhelm the Windows queue. Use the negotiated interval where Windows exposes it.
        int intervalMs = 30;
        if (_devices.TryGetValue(Id(client), out var device))
        {
            try { intervalMs = Math.Max(intervalMs, (int)Math.Ceiling(device.GetConnectionParameters().ConnectionInterval * 1.25)); }
            catch { /* Conservative default if the driver cannot report timing. */ }
        }
        double elapsed = (DateTime.UtcNow - _lastNotificationUtc).TotalMilliseconds;
        if (elapsed < intervalMs) await Task.Delay((int)Math.Min(intervalMs - elapsed, 1000)).ConfigureAwait(false);
        if (requireEnabled && (!_enabled || !_started || _selectedId is null ||
            !string.Equals(Id(client), _selectedId, StringComparison.OrdinalIgnoreCase) ||
            _suspended.GetValueOrDefault(_selectedId)))
            throw new InvalidOperationException("Input was disabled before the pending notification was sent.");
        var result = await characteristic.NotifyValueAsync(Buffer(payload), client).AsTask().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        _lastNotificationUtc = DateTime.UtcNow;
        if (result.Status != GattCommunicationStatus.Success)
            throw new IOException($"Bluetooth input notification failed: {result.Status}.");
    }

    public async Task ReleaseAllAsync()
    {
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try { await ReleaseInternalAsync().ConfigureAwait(false); }
        finally { _sendGate.Release(); }
    }

    /// <summary>True only when both selected-target release reports were accepted by the Bluetooth stack.
    /// This is queue acknowledgement, never proof of physical phone delivery.</summary>
    public async Task<bool> TryReleaseAllAsync()
    {
        await _sendGate.WaitAsync().ConfigureAwait(false);
        try { return await ReleaseInternalAsync().ConfigureAwait(false); }
        finally { _sendGate.Release(); }
    }

    private async Task<bool> ReleaseInternalAsync()
    {
        _lastKeyboard = new byte[HidReports.KeyboardLength];
        _lastMouse = new byte[HidReports.MouseLength];
        if (_selectedId is null) return false;
        bool accepted = true;
        foreach (var (characteristic, payload) in new[] { (_keyboard, _lastKeyboard), (_mouse, _lastMouse) })
        {
            if (characteristic is null) { accepted = false; continue; }
            var client = LiveClients(characteristic).FirstOrDefault(c => string.Equals(Id(c), _selectedId, StringComparison.OrdinalIgnoreCase));
            if (client is null) { accepted = false; continue; }
            try { await NotifyAsync(characteristic, client, payload).ConfigureAwait(false); }
            catch (Exception ex) { accepted = false; Report($"Could not deliver release report: {ex.Message}"); }
        }
        return accepted;
    }

    private async Task RefreshTargetsAsync()
    {
        if (_disposed) return;
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            foreach (var client in RawClients(_keyboard).Concat(RawClients(_mouse)).DistinctBy(Id))
            {
                var id = Id(client);
                if (_sessions.TryAdd(id, client.Session)) client.Session.SessionStatusChanged += SessionStatusChanged;
                if (_devices.ContainsKey(id)) continue;
                try
                {
                    var device = await BluetoothLEDevice.FromIdAsync(id).AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    if (device is not null)
                    {
                        if (_disposed) { device.Dispose(); return; }
                        if (_devices.TryAdd(id, device)) device.ConnectionStatusChanged += ConnectionStatusChanged;
                        else device.Dispose();
                    }
                }
                catch (Exception ex) { Report($"Device name/link query unavailable: {ex.Message}"); }
            }
            DisableIfUnavailable();
            Report($"Subscriptions: keyboard {KeyboardSubscriberCount}, pointer {MouseSubscriberCount}. These do not prove iPhone input has been tested.");
            RaiseTargetsChanged();
        }
        catch (Exception ex) { Report($"Could not refresh Bluetooth subscriptions: {ex.Message}"); }
        finally { _refreshGate.Release(); }
    }

    private void SessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        DisableIfUnavailable();
        RaiseTargetsChanged();
    }
    private void ConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected &&
            string.Equals(sender.DeviceId, _selectedId, StringComparison.OrdinalIgnoreCase))
        {
            InvalidateInput();
            _lastKeyboard = new byte[HidReports.KeyboardLength];
            _lastMouse = new byte[HidReports.MouseLength];
            Report("Selected device disconnected. Input disabled.");
        }
        DisableIfUnavailable();
        RaiseTargetsChanged();
    }
    private void DisableIfUnavailable()
    {
        if (_selectedId is null || Targets.Any(t => string.Equals(t.DeviceId, _selectedId, StringComparison.OrdinalIgnoreCase))) return;
        InvalidateInput();
        _lastKeyboard = new byte[HidReports.KeyboardLength];
        _lastMouse = new byte[HidReports.MouseLength];
    }
    private List<GattSubscribedClient> LiveClients(GattLocalCharacteristic? characteristic) =>
        RawClients(characteristic).Where(c => c.Session.SessionStatus == GattSessionStatus.Active &&
            (!_devices.TryGetValue(Id(c), out var device) || device.ConnectionStatus == BluetoothConnectionStatus.Connected)).ToList();
    private static List<GattSubscribedClient> RawClients(GattLocalCharacteristic? characteristic)
    {
        try { return characteristic?.SubscribedClients.ToList() ?? []; }
        catch { return []; }
    }
    private static string Id(GattSubscribedClient client) => client.Session.DeviceId.Id;
    private static string ShortId(string id) => id.Length > 30 ? "Bluetooth device …" + id[^18..] : id;
    private static IBuffer Buffer(byte[] value) => CryptographicBuffer.CreateFromByteArray(value);
    private static void EnsureSuccess(BluetoothError result, string operation)
    {
        if (result != BluetoothError.Success) throw new InvalidOperationException($"{operation}: {result}.");
    }
    private void Report(string value) { try { StatusChanged?.Invoke(value); } catch { /* UI logging cannot terminate a driver callback. */ } }
    private void RaiseTargetsChanged() { try { TargetsChanged?.Invoke(); } catch { } }

    private void InvalidateInput()
    {
        _enabled = false;
        Interlocked.Increment(ref _inputGeneration);
    }

    private void StopAdvertisingSafely(GattServiceProvider? provider)
    {
        // The WinRT status may continue to say Started briefly after StopAdvertising returns.
        // Own the request lifecycle independently so Stop followed by Dispose is idempotent.
        if (provider is null || Interlocked.Exchange(ref _advertisingRequested, 0) == 0) return;
        try
        {
            // WinRT throws E_ILLEGAL_METHOD_CALL when StopAdvertising is called after
            // an aborted/failed start, before a start, or a second time after stopping.
            var status = provider.AdvertisementStatus;
            if (status is GattServiceProviderAdvertisementStatus.Created or
                GattServiceProviderAdvertisementStatus.Aborted or
                GattServiceProviderAdvertisementStatus.Stopped) return;
            provider.StopAdvertising();
        }
        catch (Exception ex)
        {
            // Cleanup must never replace the exception which explains why Start failed.
            // Input is already disabled even if the driver cannot confirm radio cleanup.
            Report($"Advertising cleanup could not be confirmed: {ex.Message}");
        }
    }

    public async Task StopAsync()
    {
        _stopping = true;
        InvalidateInput();
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            _started = false;
            await ReleaseAllAsync().ConfigureAwait(false);
            InvalidateInput();
            _selectedId = null;
            StopAdvertisingSafely(_provider);
            Report("Input disabled; no advertising request remains active in this controller.");
            RaiseTargetsChanged();
        }
        finally { _stopping = false; _lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        if (_provider is not null) _provider.AdvertisementStatusChanged -= AdvertisingChanged;
        foreach (var session in _sessions.Values) session.SessionStatusChanged -= SessionStatusChanged;
        foreach (var device in _devices.Values)
        {
            device.ConnectionStatusChanged -= ConnectionStatusChanged;
            device.Dispose();
        }
        _devices.Clear();
        _sessions.Clear();
        // GATT registrations are owned by the process. StopAdvertising does not destroy bonds.
        // Keep semaphore objects alive for callbacks which may already be finishing.
    }
}
