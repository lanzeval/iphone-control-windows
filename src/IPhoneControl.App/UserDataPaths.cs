using System.Text.Json;

namespace IPhoneControl.App;

/// <summary>Writable data belongs to the Windows user, independently of the installation folder.</summary>
internal sealed class UserDataPaths
{
    private const int MaximumPairingRecords = 128;
    private const int MaximumPairingRecordBytes = 1024 * 1024;
    private const int MaximumMigrationBytes = 16 * 1024 * 1024;
    private const string MigrationMarker = ".legacy-state-import-v1";

    public string Root { get; }
    public string LogsDirectory => Path.Combine(Root, "logs");
    public string MirroringDirectory => Path.Combine(Root, "mirroring");
    public string PythonExecutable => Path.Combine(Root, "runtimes", "mirroring", "venv", "Scripts", "python.exe");
    public static UserDataPaths Current => new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal UserDataPaths(string localApplicationData)
    {
        if (string.IsNullOrWhiteSpace(localApplicationData) || !Path.IsPathFullyQualified(localApplicationData))
            throw new InvalidOperationException("The Windows user data directory is unavailable.");
        Root = Path.Combine(Path.GetFullPath(localApplicationData), "IPhoneControl");
    }

    public static string? TryCreateSessionLogPath(string? localApplicationData = null)
    {
        try { return (localApplicationData is null ? Current : new UserDataPaths(localApplicationData)).CreateSessionLogPath(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { return null; }
    }

    internal string CreateSessionLogPath()
    {
        EnsureDirectory(LogsDirectory);
        return Path.Combine(LogsDirectory, $"session-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log");
    }

    internal static void PrepareMirroringDirectory(string destination, string? legacyDirectory)
    {
        EnsureDirectory(destination);
        if (legacyDirectory is not null) MigrateLegacyState(legacyDirectory, destination);
    }

    /// <summary>Imports only existing pairing/selection records. Never moves an environment or deletes old data.</summary>
    internal static int MigrateLegacyState(string legacyDirectory, string destination)
    {
        legacyDirectory = Path.GetFullPath(legacyDirectory);
        destination = Path.GetFullPath(destination);
        if (string.Equals(legacyDirectory.TrimEnd(Path.DirectorySeparatorChar), destination.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return 0;
        AssertNoLinks(legacyDirectory);
        if (!Directory.Exists(legacyDirectory)) return 0;
        EnsureDirectory(destination);
        string marker = Path.Combine(destination, MigrationMarker);
        AssertNoLinks(marker);
        if (File.Exists(marker)) return 0;

        string importLock = Path.Combine(destination, ".legacy-state-import.lock");
        AssertNoLinks(importLock);
        using var migrationLock = new FileStream(importLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (File.Exists(marker)) return 0;

        var candidates = new List<(string Source, string Destination, int Limit)>();
        string selection = Path.Combine(legacyDirectory, "wireless-target.json");
        AssertNoLinks(selection);
        if (File.Exists(selection))
        {
            byte[] bytes = ReadBounded(selection, 1024);
            if (!ValidWirelessSelection(bytes))
                throw new InvalidDataException("The previous Wi-Fi selection is invalid. Prepare paired Wi-Fi again after reviewing the old local state.");
            candidates.Add((selection, Path.Combine(destination, "wireless-target.json"), 1024));
        }

        string legacyRecords = Path.Combine(legacyDirectory, "state");
        AssertNoLinks(legacyRecords);
        if (Directory.Exists(legacyRecords))
        {
            var records = Directory.EnumerateFiles(legacyRecords, "*.plist", SearchOption.TopDirectoryOnly).Take(MaximumPairingRecords + 1).ToArray();
            if (records.Length > MaximumPairingRecords)
                throw new InvalidDataException("The previous pairing cache exceeds the automatic migration limit.");
            foreach (string record in records)
            {
                AssertNoLinks(record);
                if ((File.GetAttributes(record) & FileAttributes.Directory) != 0)
                    throw new InvalidDataException("The previous pairing cache contains an unexpected entry.");
                candidates.Add((record, Path.Combine(destination, "state", Path.GetFileName(record)), MaximumPairingRecordBytes));
            }
        }

        // Validate every source and destination before copying. Bounds also apply to already imported records.
        long totalBytes = 0;
        foreach (var candidate in candidates)
        {
            AssertNoLinks(candidate.Destination);
            long length = new FileInfo(candidate.Source).Length;
            if (length > candidate.Limit || (totalBytes += length) > MaximumMigrationBytes)
                throw new InvalidDataException("The previous pairing cache exceeds the automatic migration limit.");
        }
        int copied = 0;
        long readBytes = 0;
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate.Destination)) continue;
            byte[] bytes = ReadBounded(candidate.Source, candidate.Limit);
            if ((readBytes += bytes.Length) > MaximumMigrationBytes)
                throw new InvalidDataException("The previous pairing cache exceeds the automatic migration limit.");
            if (candidate.Source == selection && !ValidWirelessSelection(bytes))
                throw new InvalidDataException("The previous Wi-Fi selection changed during migration.");
            if (WriteNewAtomically(candidate.Destination, bytes)) copied++;
        }
        WriteNewAtomically(marker, "1\n"u8.ToArray());
        return copied;
    }

    private static bool ValidWirelessSelection(byte[] bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int value) || value != 1 ||
                !json.RootElement.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.String)
                return false;
            string? identifier = target.GetString();
            return identifier is { Length: >= 8 and <= 128 } && identifier.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
        }
        catch (JsonException) { return false; }
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        AssertNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > limit) throw new InvalidDataException("A previous local state file exceeds the automatic migration limit.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("A previous local state file changed during migration.");
        return bytes;
    }

    private static bool WriteNewAtomically(string path, byte[] bytes)
    {
        AssertNoLinks(path);
        if (File.Exists(path)) return false;
        string directory = Path.GetDirectoryName(path)!;
        EnsureDirectory(directory);
        string temporary = Path.Combine(directory, ".import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            AssertNoLinks(path);
            try { File.Move(temporary, path, overwrite: false); return true; }
            catch (IOException) when (File.Exists(path)) { return false; }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void EnsureDirectory(string path)
    {
        AssertNoLinks(path);
        Directory.CreateDirectory(path);
        AssertNoLinks(path);
    }

    internal static void AssertNoLinks(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A private data path must be absolute.", nameof(path));
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Private app data and legacy migration do not follow filesystem links.");
        }
    }
}
