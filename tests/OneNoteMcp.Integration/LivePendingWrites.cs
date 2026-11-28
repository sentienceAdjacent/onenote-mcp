using System.Runtime.CompilerServices;
using OneNoteMcp.Com;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;

namespace OneNoteMcp.Integration;

/// <summary>
/// The pending-write records (AD-18, backlog 31) of the gateways and lock-taking pipelines here. Each gateway has its own
/// instance, as each server process does, and its pipelines use the same one (<see cref="Of"/>): an instance skips its own
/// records because its gateway tracks those writes, so sharing one would hide a write whose gateway is gone.
/// The folder is deliberately the one the user's live servers use, even though these tests override the settings path: they
/// take the real <c>Local\OneNoteMcp.Write</c> mutex and write to the same OneNote, so a live session must see a write a test
/// left running, and a test one a live session left. A server exe a test starts is pointed here too.
/// </summary>
internal static class LivePendingWrites
{
    private static readonly ConditionalWeakTable<ComGateway, PendingWrites> ByGateway = new();

    /// <summary>The live servers' folder: the records' own override if this process has one, never beside an overridden settings file.</summary>
    public static string Folder { get; } = PendingWrites.DefaultFolder(
        name => name == PendingWrites.DirectoryOverrideVariable ? Environment.GetEnvironmentVariable(name) : null);

    /// <summary>A new gateway with records of its own.</summary>
    public static ComGateway Gateway(IProcessProbe probe, SettingsStore store)
    {
        var records = new PendingWrites(Folder);
        var gateway = new ComGateway(probe, store, records);
        ByGateway.Add(gateway, records);
        return gateway;
    }

    /// <summary>The records of a gateway made by <see cref="Gateway"/>, for a pipeline over it.</summary>
    public static PendingWrites Of(ComGateway gateway) =>
        ByGateway.TryGetValue(gateway, out var records) ? records : throw new InvalidOperationException("Make the gateway with LivePendingWrites.Gateway.");
}
