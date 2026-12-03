using System.Globalization;
using System.Text;
using System.Text.Json;
using OneNoteMcp.Core.Settings;

namespace OneNoteMcp.Com.DarkMode;

/// <summary>
/// AD-7's crash marker for the page-background switch (backlog 59): which process switched
/// <c>DarkModeCanvasLightsOn</c> to 1, when, and what the value was before (null: it was missing).
/// </summary>
public sealed record DarkModeMarker(int ProcessId, DateTime ProcessStartUtc, DateTime WrittenUtc, int? ValueBefore)
{
    /// <summary>The value before as the log writes it: a number, or <c>missing</c>.</summary>
    public string DescribeValueBefore() => DarkModeMarkerFile.Describe(ValueBefore);
}

/// <summary>What <see cref="DarkModeMarkerFile.Read"/> found: no file, a file that can't be read or parsed, or a marker.</summary>
public sealed record DarkModeMarkerRead(bool Exists, DarkModeMarker? Marker)
{
    public static DarkModeMarkerRead None { get; } = new(false, null);

    public static DarkModeMarkerRead Unreadable { get; } = new(true, null);
}

/// <summary>
/// The marker file, <c>dark-mode-switch.json</c>, shared by every server process on this PC (AD-10): per PC, in
/// <c>%LOCALAPPDATA%\OneNoteMcp</c>, because a process ID means something only where it was written. It is written whole to a
/// temporary file and moved into place, so a reader never sees half of one.
/// </summary>
public sealed class DarkModeMarkerFile
{
    /// <summary>The marker's file name.</summary>
    public const string FileName = "dark-mode-switch.json";

    /// <summary>Test-only override of the folder (Conventions: env vars only for test overrides of paths).</summary>
    public const string DirectoryOverrideVariable = "ONENOTE_MCP_DARK_MODE_DIR";

    private const int SchemaVersion = 1;
    private const int MaxBytes = 4096;
    private const string Missing = "missing";

    /// <param name="folder">The marker's folder, <see cref="DefaultFolder"/> in the server; made by the first write.</param>
    public DarkModeMarkerFile(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Folder = folder;
        Path = System.IO.Path.Combine(folder, FileName);
    }

    public string Folder { get; }

    /// <summary>The marker's full path.</summary>
    public string Path { get; }

    /// <summary>
    /// The marker's folder: <see cref="DirectoryOverrideVariable"/> when set; else the folder of the file
    /// <see cref="SettingsStore.PathOverrideVariable"/> names, when that is set; else <c>%LOCALAPPDATA%\OneNoteMcp</c>. The same
    /// rule as the pending-write records' folder, which sits beside it.
    /// </summary>
    public static string DefaultFolder(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        var overridden = getEnvironmentVariable(DirectoryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return System.IO.Path.GetFullPath(overridden);
        }

        var settings = getEnvironmentVariable(SettingsStore.PathOverrideVariable);
        if (!string.IsNullOrWhiteSpace(settings)
            && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settings)) is { Length: > 0 } settingsFolder)
        {
            return settingsFolder;
        }

        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneNoteMcp");
    }

    /// <summary>A value as the marker and the log write it: a number, or <c>missing</c>.</summary>
    public static string Describe(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? Missing;

    /// <summary>Writes <paramref name="marker"/>, replacing any marker there. Throws when it can't; nothing is left half-written.</summary>
    public void Write(DarkModeMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        Directory.CreateDirectory(Folder);
        var temp = System.IO.Path.Combine(Folder, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temp, Serialize(marker));
            File.Move(temp, Path, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(temp);
            throw;
        }
    }

    /// <summary>Reads the marker. Never throws: a file that can't be read or parsed, or is too large, is <see cref="DarkModeMarkerRead.Unreadable"/>.</summary>
    public DarkModeMarkerRead Read()
    {
        byte[] bytes;
        try
        {
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                return DarkModeMarkerRead.Unreadable;
            }

            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return DarkModeMarkerRead.None;
        }
#pragma warning disable CA1031 // Any other failure is an unreadable marker, which AD-7 deletes without touching the value.
        catch (Exception)
#pragma warning restore CA1031
        {
            return File.Exists(Path) ? DarkModeMarkerRead.Unreadable : DarkModeMarkerRead.None;
        }

        return Parse(bytes) is { } marker ? new DarkModeMarkerRead(true, marker) : DarkModeMarkerRead.Unreadable;
    }

    /// <summary>Deletes the marker; nothing when it is gone. Throws when it can't.</summary>
    public void Delete()
    {
        try
        {
            File.Delete(Path);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    internal static byte[] Serialize(DarkModeMarker marker)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", SchemaVersion);
            json.WriteNumber("pid", marker.ProcessId);
            json.WriteString("processStart", Utc(marker.ProcessStartUtc).ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("writtenUtc", Utc(marker.WrittenUtc).ToString("O", CultureInfo.InvariantCulture));
            if (marker.ValueBefore is { } value)
            {
                json.WriteNumber("valueBefore", value);
            }
            else
            {
                json.WriteString("valueBefore", Missing);
            }

            json.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>The marker in <paramref name="bytes"/>, or null when it isn't one this server knows.</summary>
    internal static DarkModeMarker? Parse(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version) || !version.TryGetInt32(out var schema) || schema != SchemaVersion
                || !root.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var processId)
                || !TryDate(root, "processStart", out var processStart)
                || !TryDate(root, "writtenUtc", out var written)
                || !root.TryGetProperty("valueBefore", out var before))
            {
                return null;
            }

            int? valueBefore;
            if (before.ValueKind == JsonValueKind.Number && before.TryGetInt32(out var number))
            {
                valueBefore = number;
            }
            else if (before.ValueKind == JsonValueKind.String && before.GetString() == Missing)
            {
                valueBefore = null;
            }
            else
            {
                return null;
            }

            return new DarkModeMarker(processId, processStart, written, valueBefore);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool TryDate(JsonElement root, string name, out DateTime value)
    {
        value = default;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String
            || !DateTime.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            return false;
        }

        value = Utc(parsed);
        return true;
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static void TryDeleteTemp(string temp)
    {
        try
        {
            File.Delete(temp);
        }
#pragma warning disable CA1031 // Cleanup only: the write's own failure is what the caller sees.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
