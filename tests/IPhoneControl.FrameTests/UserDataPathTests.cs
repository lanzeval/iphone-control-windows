using System.Diagnostics;
using System.Text;
using IPhoneControl.App;

internal static class UserDataPathTests
{
    internal static int Run()
    {
        int passed = 0;
        string root = Path.Combine(Path.GetTempPath(), "iphone-control-path-fixtures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string Case(string name) => Path.Combine(root, name);
        void Test(string name, Action test) { test(); passed++; Console.WriteLine("PASS " + name); }
        try
        {
            Test("user paths separate mutable data from dependencies without writing anything", () =>
            {
                var paths = new UserDataPaths(Case("user with spaces"));
                Require(paths.LogsDirectory == Path.Combine(paths.Root, "logs"), "Unexpected log location");
                Require(paths.MirroringDirectory == Path.Combine(paths.Root, "mirroring"), "Unexpected state location");
                Require(paths.PythonExecutable == Path.Combine(paths.Root, "runtimes", "mirroring", "venv", "Scripts", "python.exe"), "Unexpected interpreter location");
                Require(!Directory.Exists(paths.Root), "Path inspection wrote runtime state");
                Reject<InvalidOperationException>(() => new UserDataPaths(""));
                Reject<InvalidOperationException>(() => new UserDataPaths("relative"));
            });
            Test("an unavailable log directory is nonfatal and does not fall back to installation", () =>
            {
                string profile = Case("blocked-log"); Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "IPhoneControl"), "fixture collision");
                Require(UserDataPaths.TryCreateSessionLogPath(profile) is null, "Unavailable logs can crash startup");
                string available = Case("available-log");
                string? path = UserDataPaths.TryCreateSessionLogPath(available);
                Require(path is not null && Path.GetDirectoryName(path) == new UserDataPaths(available).LogsDirectory, "Log escaped user folder");
            });
            Test("legacy interpreter remains usable while state moves to a separate user directory", () =>
            {
                string app = Case("legacy-app"); var paths = new UserDataPaths(Case("legacy-user"));
                Touch(Path.Combine(app, "mirroring", "receiver.py"));
                string python = Path.Combine(app, ".tools", "mirroring-venv", "Scripts", "python.exe"); Touch(python);
                var runtime = UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.Usb);
                Require(runtime.Python == python && runtime.StateDirectory == paths.MirroringDirectory, "Legacy discovery or new state location changed");
                Require(runtime.LegacyDirectory == Path.Combine(app, ".tools", "mirroring"), "Wrong legacy import source");
                Require(!Directory.Exists(paths.Root), "Runtime inspection migrated live state");
            });
            Test("per-user interpreter wins over legacy but an explicit absolute override remains honored", () =>
            {
                string app = Case("precedence-app"); var paths = new UserDataPaths(Case("precedence-user"));
                Touch(Path.Combine(app, "mirroring", "receiver.py"));
                string legacy = Path.Combine(app, ".tools", "mirroring", "venv", "Scripts", "python.exe"); Touch(legacy); Touch(paths.PythonExecutable);
                Require(UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.Wifi).Python == paths.PythonExecutable, "Setup-created runtime ignored");
                Require(UsbMirroringSession.ResolveRuntime([app], legacy, paths, MirroringTransport.Usb).Python == legacy, "Explicit override ignored");
            });
            Test("packaged minimal interpreter is preferred for AirPlay and never selected for USB", () =>
            {
                string app = Case("bundled-app"); var paths = new UserDataPaths(Case("bundled-user"));
                Touch(Path.Combine(app, "mirroring", "airplay_receiver.py")); Touch(Path.Combine(app, "mirroring", "receiver.py"));
                string bundled = Path.Combine(app, "python-runtime", "python.exe"); Touch(bundled);
                Require(UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.AirPlay).Python == bundled, "Bundled AirPlay runtime ignored");
                Reject<InvalidOperationException>(() => UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.Usb));
                Reject<InvalidOperationException>(() => UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.Wifi));
                Touch(paths.PythonExecutable);
                Require(UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.Usb).Python == paths.PythonExecutable, "USB selected incomplete packaged runtime");
                Require(UsbMirroringSession.ResolveRuntime([app], null, paths, MirroringTransport.AirPlay).Python == bundled, "Per-user environment shadowed packaged AirPlay runtime");
                Require(UsbMirroringSession.ResolveRuntime([app], paths.PythonExecutable, paths, MirroringTransport.AirPlay).Python == paths.PythonExecutable, "Explicit AirPlay override ignored");
            });
            Test("helper launch disables environment imports and bytecode writes", () =>
            {
                string fixture = Case("launch");
                var info = UsbMirroringSession.CreateHelperStartInfo(Path.Combine(fixture, "python.exe"), Path.Combine(fixture, "receiver.py"),
                    Path.Combine(fixture, "data"), MirroringMode.Human, MirroringTransport.Usb);
                Require(info.ArgumentList.Take(3).SequenceEqual(["-I", "-B", "-u"]), "Helper can import user environment or write into installed files");
            });
            Test("migration copies only selection and pairing files without deleting or replacing data", () =>
            {
                string legacy = Case("migration-old"), destination = Case("migration-new");
                Write(Path.Combine(legacy, "wireless-target.json"), "{\"version\":1,\"target\":\"fixture-device-1234\"}");
                Write(Path.Combine(legacy, "state", "fixture-one.plist"), "fixture pairing one");
                Write(Path.Combine(legacy, "state", "fixture-two.plist"), "old second record");
                Write(Path.Combine(destination, "state", "fixture-two.plist"), "new second record");
                Write(Path.Combine(legacy, "state", "diagnostics.txt"), "private fixture diagnostics");
                Write(Path.Combine(legacy, "tmp", "temporary.pem"), "temporary fixture");
                Write(Path.Combine(legacy, "venv", "python.exe"), "not an interpreter");
                int copied = UserDataPaths.MigrateLegacyState(legacy, destination);
                Require(copied == 2, "Wrong migration allowlist");
                Require(File.ReadAllText(Path.Combine(destination, "state", "fixture-two.plist")) == "new second record", "Existing pairing overwritten");
                Require(File.ReadAllText(Path.Combine(legacy, "state", "fixture-one.plist")) == "fixture pairing one", "Original pairing changed");
                Require(!File.Exists(Path.Combine(destination, "state", "diagnostics.txt")) && !Directory.Exists(Path.Combine(destination, "tmp")) && !Directory.Exists(Path.Combine(destination, "venv")), "Unreviewed private files imported");
                Write(Path.Combine(legacy, "state", "later.plist"), "later fixture");
                Require(UserDataPaths.MigrateLegacyState(legacy, destination) == 0 && !File.Exists(Path.Combine(destination, "state", "later.plist")), "One-time migration repeats");
            });
            Test("new Wi-Fi selection takes precedence over the previous installation", () =>
            {
                string legacy = Case("selection-old"), destination = Case("selection-new");
                Write(Path.Combine(legacy, "wireless-target.json"), "{\"version\":1,\"target\":\"fixture-old-1234\"}");
                string current = "{\"version\":1,\"target\":\"fixture-new-1234\"}";
                Write(Path.Combine(destination, "wireless-target.json"), current);
                UserDataPaths.MigrateLegacyState(legacy, destination);
                Require(File.ReadAllText(Path.Combine(destination, "wireless-target.json")) == current, "Selected device changed on upgrade");
            });
            Test("malformed and oversized old Wi-Fi selections are rejected before copying pairing files", () =>
            {
                string[] fixtures = ["[]", "{\"version\":\"1\",\"target\":\"fixture-123\"}", "{\"version\":1,\"target\":\"../outside\"}", new string(' ', 1025)];
                for (int i = 0; i < fixtures.Length; i++)
                {
                    string legacy = Case("bad-old-" + i), destination = Case("bad-new-" + i);
                    Write(Path.Combine(legacy, "wireless-target.json"), fixtures[i]); Write(Path.Combine(legacy, "state", "fixture.plist"), "fixture");
                    Reject<InvalidDataException>(() => UserDataPaths.MigrateLegacyState(legacy, destination));
                    Require(!Directory.Exists(Path.Combine(destination, "state")), "Invalid selection caused a partial import");
                }
            });
            Test("pairing migration bounds record count, single-file size and aggregate bytes", () =>
            {
                string count = Case("many-old"), countDestination = Case("many-new");
                for (int i = 0; i < 129; i++) Write(Path.Combine(count, "state", $"fixture-{i}.plist"), "fixture");
                Reject<InvalidDataException>(() => UserDataPaths.MigrateLegacyState(count, countDestination));
                string large = Case("large-old"), largeDestination = Case("large-new");
                SizedFile(Path.Combine(large, "state", "fixture.plist"), 1024 * 1024 + 1);
                Reject<InvalidDataException>(() => UserDataPaths.MigrateLegacyState(large, largeDestination));
                string aggregate = Case("aggregate-old"), aggregateDestination = Case("aggregate-new");
                for (int i = 0; i < 17; i++) SizedFile(Path.Combine(aggregate, "state", $"fixture-{i}.plist"), 1024 * 1024);
                Reject<InvalidDataException>(() => UserDataPaths.MigrateLegacyState(aggregate, aggregateDestination));
                Require(!Directory.Exists(Path.Combine(countDestination, "state")) && !Directory.Exists(Path.Combine(largeDestination, "state")) && !Directory.Exists(Path.Combine(aggregateDestination, "state")), "Exceeded limits partially copied records");
            });
            Test("linked source, linked pairing folder and linked destination are rejected", () =>
            {
                string target = Case("link-target"); Directory.CreateDirectory(target);
                Write(Path.Combine(target, "fixture.plist"), "link target fixture");
                string link = Case("directory-link"); CreateDirectoryLink(link, target);
                try
                {
                    Reject<IOException>(() => UserDataPaths.MigrateLegacyState(link, Case("link-source-new")));
                    string legacy = Case("link-state-old"); Directory.CreateDirectory(legacy);
                    string stateLink = Path.Combine(legacy, "state"); CreateDirectoryLink(stateLink, target);
                    try { Reject<IOException>(() => UserDataPaths.MigrateLegacyState(legacy, Case("link-state-new"))); }
                    finally { Directory.Delete(stateLink); }
                    string source = Case("link-destination-old"); Directory.CreateDirectory(source);
                    Reject<IOException>(() => UserDataPaths.MigrateLegacyState(source, link));
                    Require(UserDataPaths.TryCreateSessionLogPath(link) is null, "Logs followed a linked ancestor");
                    Require(File.ReadAllText(Path.Combine(target, "fixture.plist")) == "link target fixture", "Rejected link changed its target");
                }
                finally { Directory.Delete(link); }
            });
            Test("AirPlay prepares empty private data without importing USB pairing or selection", () =>
            {
                string destination = Case("airplay-data");
                UserDataPaths.PrepareMirroringDirectory(destination, null);
                Require(Directory.Exists(destination) && !Directory.EnumerateFileSystemEntries(destination).Any(), "AirPlay imported unnecessary pairing state");
            });
            return passed;
        }
        finally
        {
            string checkedRoot = Path.GetFullPath(root);
            string prefix = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar + "iphone-control-path-fixtures-";
            if (!checkedRoot.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Refusing unexpected fixture cleanup path.");
            Directory.Delete(checkedRoot, recursive: true);
        }
    }

    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        // Junctions need no developer-mode privilege. Both absolute paths are generated beneath this test's fixture root.
        string script = "New-Item -ItemType Junction -Path '" + link.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' -ErrorAction Stop | Out-Null";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start) ?? throw new IOException("Could not create fixture junction.");
        if (!process.WaitForExit(10000)) { process.Kill(entireProcessTree: true); throw new IOException("Fixture junction creation timed out."); }
        if (process.ExitCode != 0) throw new IOException("Fixture junction creation failed.");
    }

    private static void Touch(string path) => Write(path, "fixture only; never executable");
    private static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private static void SizedFile(string path, int bytes) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var file = File.Create(path); file.SetLength(bytes); }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
