using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Integration;

/// <summary>
/// The pending-write records (AD-18, backlog 31) every in-process gateway and lock-taking pipeline here shares: one instance,
/// as in one server process. The folder is deliberately the one the user's live servers use, even though these tests override
/// the settings path: they take the real <c>Local\OneNoteMcp.Write</c> mutex and write to the same OneNote, so a live session
/// must see a write a test left running, and a test one a live session left. A server exe a test starts is pointed here too.
/// </summary>
internal static class LivePendingWrites
{
    /// <summary>The live servers' folder: the records' own override if this process has one, never beside an overridden settings file.</summary>
    public static string Folder { get; } = PendingWrites.DefaultFolder(
        name => name == PendingWrites.DirectoryOverrideVariable ? Environment.GetEnvironmentVariable(name) : null);

    public static PendingWrites Shared { get; } = new(Folder);
}
