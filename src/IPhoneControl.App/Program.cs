using System.Text.Json;
using IPhoneControl.Core;
using Windows.Devices.Bluetooth;

namespace IPhoneControl.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--agent-setup"))
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new AgentSetupForm());
            return;
        }
        using var instance = new Mutex(true, @"Local\IPhoneControlPrototype", out var created);
        if (!created)
        {
            if (!args.Contains("--probe")) MessageBox.Show("iPhone Control is already running. Use the existing window, or close it before running a Bluetooth probe.", "iPhone Control");
            Environment.ExitCode = 2;
            return;
        }
        if (args.Contains("--probe"))
        {
            RunProbeAsync(args).GetAwaiter().GetResult();
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new ControlForm());
    }

    private static async Task RunProbeAsync(string[] args)
    {
        var lines = new List<string>();
        var result = new Dictionary<string, object?>();
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            result["adapterFound"] = adapter is not null;
            result["peripheralRoleSupported"] = adapter?.IsPeripheralRoleSupported;
            result["lowEnergySupported"] = adapter?.IsLowEnergySupported;
            result["radioState"] = adapter is null ? null : (await adapter.GetRadioAsync()).State.ToString();
            await using var peripheral = new HidPeripheral();
            peripheral.StatusChanged += text => { lock (lines) lines.Add(text); };
            await peripheral.StartAsync();
            result["advertisingStarted"] = peripheral.IsStarted;
            await Task.Delay(3000);
            result["inputEnabled"] = peripheral.InputEnabled;
            result["keyboardSubscribers"] = peripheral.KeyboardSubscriberCount;
            result["mouseSubscribers"] = peripheral.MouseSubscriberCount;
            result["targets"] = peripheral.Targets.Select(t => new { t.KeyboardSubscribed, t.MouseSubscribed }).ToArray();
            await peripheral.StopAsync();
            result["stopped"] = !peripheral.IsStarted;
        }
        catch (Exception ex)
        {
            result["error"] = ex.GetType().Name;
            Environment.ExitCode = 1;
        }
        lock (lines) result["eventCount"] = lines.Count;
        result["timestampUtc"] = DateTimeOffset.UtcNow;
        var outIndex = Array.IndexOf(args, "--output");
        var path = outIndex >= 0 && args.Length > outIndex + 1 ? args[outIndex + 1] : "bluetooth-runtime.json";
        File.WriteAllText(path, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }
}
