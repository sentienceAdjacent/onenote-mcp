using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OneNoteMcp.Core.Settings;

/// <summary>What <see cref="SettingsMove.Run"/> did, for the startup log (folder kinds only, never a path).</summary>
public enum SettingsMoveOutcome
{
    /// <summary>Nothing to do: no old locations (overridden settings path, tests).</summary>
    NoLegacy,

    /// <summary>A <c>settings.json</c> already exists in the new folder; nothing was copied or changed.</summary>
    NewExists,

    /// <summary>There is no old <c>settings.json</c>; the defaults apply, as on a new install.</summary>
    NoOldFile,

    /// <summary>The old file is invalid or newer (or already moved): not copied, not changed; reads warn <c>oldSettingsNotCopied</c>.</summary>
    OldNotCopied,

    /// <summary>The old file was copied, and its <c>schemaVersion</c> raised in place to <see cref="SettingsMove.MovedSchemaVersion"/>.</summary>
    Copied,

    /// <summary>The old file was copied, but its <c>schemaVersion</c> couldn't be raised; an older server may still write it (logged).</summary>
    CopiedNotRaised,

    /// <summary>The copy failed (the new folder isn't writable, or the lock was busy); the defaults apply until the next start.</summary>
    Failed,
}

/// <summary>
/// AD-10 Where the files live, first start after the move (spike #253): when <c>%USERPROFILE%\.onenote-mcp\settings.json</c>
/// doesn't exist, the old <c>%APPDATA%\OneNoteMcp\settings.json</c> is copied there once, byte for byte, inside
/// <c>Local\OneNoteMcp.Settings</c>, and then the old file's <c>schemaVersion</c> is raised in place to
/// <see cref="MovedSchemaVersion"/>, so an older server still running goes read-only. The raise rewrites the existing file
/// in place (no temporary file and <c>File.Replace</c>): under the Claude desktop app only an in-place update of an existing
/// file reached the real file. An old file that is invalid or newer is neither copied nor changed. Only <c>settings.json</c>
/// is copied; the old journal, logs, records and copies stay where they are.
/// </summary>
public static class SettingsMove
{
    /// <summary>
    /// The <c>schemaVersion</c> the old file is given once it has been copied: a value no real schema will take, newer than any
    /// released server knows, so a warning can say "already moved".
    /// </summary>
    public const int MovedSchemaVersion = 1000;

    /// <summary>
    /// Runs the first-start copy for <paramref name="store"/> (its <see cref="SettingsStore.Path"/> is the new file, its
    /// <see cref="SettingsStore.Legacy"/> the old locations). <paramref name="runLocked"/> runs its action inside the settings
    /// mutex (<see cref="SettingsWriter.RunLocked"/>); the process that gets it checks again first, so two processes starting
    /// together copy once and raise once. Never throws, except for a null argument; a failed raise leaves the copy.
    /// </summary>
    public static SettingsMoveOutcome Run(SettingsStore store, Action<Action> runLocked)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(runLocked);
        if (store.Legacy is not { } legacy)
        {
            return SettingsMoveOutcome.NoLegacy;
        }

        if (File.Exists(store.Path))
        {
            return SettingsMoveOutcome.NewExists;
        }

        var outcome = SettingsMoveOutcome.Failed;
        try
        {
            runLocked(() => outcome = Locked(store, legacy));
        }
#pragma warning disable CA1031 // The move never fails start-up: the defaults apply and the next start tries again.
        catch (Exception)
#pragma warning restore CA1031
        {
            outcome = SettingsMoveOutcome.Failed;
        }

        return outcome;
    }

    /// <summary>The move with <see cref="SettingsWriter"/>'s lock, as the server and the grant CLI run it.</summary>
    public static SettingsMoveOutcome Run(SettingsStore store) =>
        Run(store, new SettingsWriter(store, TimeProvider.System).RunLocked);

    /// <summary>True when the file at <paramref name="path"/> holds <see cref="MovedSchemaVersion"/> as its <c>schemaVersion</c>.</summary>
    public static bool AlreadyMoved(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream, SettingsJson.Options(allowDuplicateProperties: true));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("schemaVersion", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt64(out var value)
                && value == MovedSchemaVersion;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The copy for a caller that already holds the settings mutex: a grant writer finding no new <c>settings.json</c> runs it
    /// before writing one, so a grant made after a failed start-up copy never hides the old grants (AD-10).
    /// </summary>
    internal static SettingsMoveOutcome RunHeld(SettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Legacy is { } legacy ? Locked(store, legacy) : SettingsMoveOutcome.NoLegacy;
    }

    private static SettingsMoveOutcome Locked(SettingsStore store, LegacyLocations legacy)
    {
        // Another process may have copied it while this one waited for the lock.
        if (File.Exists(store.Path))
        {
            return SettingsMoveOutcome.NewExists;
        }

        // One read: the bytes checked are the bytes copied.
        byte[] bytes;
        try
        {
            using var stream = new FileStream(legacy.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return SettingsMoveOutcome.NoOldFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable counts as invalid, as the store reads it.
            return SettingsMoveOutcome.OldNotCopied;
        }

        if (store.ParseAt(legacy.SettingsPath, bytes).Status != SettingsStatus.Ok)
        {
            return SettingsMoveOutcome.OldNotCopied;
        }

        if (!Copy(bytes, store.Path))
        {
            return SettingsMoveOutcome.Failed;
        }

        return Raise(legacy.SettingsPath, bytes) ? SettingsMoveOutcome.Copied : SettingsMoveOutcome.CopiedNotRaised;
    }

    /// <summary>Writes <paramref name="bytes"/> to a temporary file in the new folder, then moves it into place.</summary>
    private static bool Copy(byte[] bytes, string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(directory, $".settings.{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception deleteFailure) when (deleteFailure is IOException or UnauthorizedAccessException)
            {
                // Best effort: a stray temporary file is harmless (the purge removes .settings.*.tmp).
            }

            return false;
        }
    }

    /// <summary>
    /// Rewrites the old file in place with <c>schemaVersion</c> set to <see cref="MovedSchemaVersion"/>: the same members in
    /// the same order otherwise. Opens the existing file (never creates one), and truncates it only after the new text is ready.
    /// </summary>
    private static bool Raise(string path, byte[] bytes)
    {
        try
        {
            // Duplicates allowed, as the check before the copy read it: every top-level member is written back as it was,
            // each schemaVersion with the moved value (the settings writer's revoke copies a file the same way).
            using var document = JsonDocument.Parse(bytes, SettingsJson.Options(allowDuplicateProperties: true));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.NameEquals("schemaVersion"))
                    {
                        json.WriteNumber(property.Name, MovedSchemaVersion);
                    }
                    else
                    {
                        property.WriteTo(json);
                    }
                }

                json.WriteEndObject();
            }

            buffer.Write(System.Text.Encoding.UTF8.GetBytes(Environment.NewLine));
            var text = buffer.ToArray();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            stream.SetLength(0);
            stream.Write(text);
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
