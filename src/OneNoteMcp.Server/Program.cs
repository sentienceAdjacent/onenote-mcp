using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server;
using OneNoteMcp.Server.Cli;
using OneNoteMcp.Server.Hooks;
using OneNoteMcp.Server.Logging;

// The plugin's PreToolUse guard (AD-6) runs before any host is built: hook JSON on stdin, a deny decision on stdout or
// nothing. It never fails the hook: anything unexpected allows silently.
if (args.Length > 0 && args[0] == "hook")
{
    try
    {
        if (args.Length > 1 && args[1] == "guard-settings"
            && SettingsGuard.Decide(
                await Console.In.ReadToEndAsync(),
                SettingsStore.ResolvePath(Environment.GetEnvironmentVariable),
                () => new SettingsStore().Read().Journal.Path) is { } reason)
        {
            Console.Out.Write(SettingsGuard.DenyOutput(reason));
        }
    }
#pragma warning disable CA1031 // A hook must never break the user's tool call.
    catch (Exception)
#pragma warning restore CA1031
    {
    }

    return 0;
}

// The grant CLI (AD-6, AD-21) runs before any host is built: no MCP transport, nothing on stdout but its own dialogue.
if (args.Length > 0 && args[0] == "grant")
{
    var store = new SettingsStore();

    // AD-10: copy the old settings.json first, else a grant made here before the first server start would create the new
    // file and the old grants would never be copied.
    SettingsMove.Run(store);
    using var gateway = new ComGateway(new ProcessProbe(), store);
    var command = new GrantCommand(
        Console.In,
        Console.Out,
        interactive: !Console.IsInputRedirected && !Console.IsOutputRedirected,
        ct => gateway.GetHierarchyAsync(string.Empty, HierarchyScope.Sections, ct),
        new SettingsWriter(store, TimeProvider.System),
        TimeProvider.System,
        OneDriveAccounts.ForThisUser().Current);
    return await command.RunAsync(args[1..], CancellationToken.None);
}

// uninstall --purge (AD-19) runs before any host is built and starts no OneNote: it only removes the server's own files
// (and, story 3.8, the opened copies; when OneNote is already running it reads the open notebooks to skip those). It
// warns about other running OneNoteMcp processes, and removes settings.json under the settings mutex (retro R4).
if (args.Length > 0 && args[0] == "uninstall")
{
    var uninstallPaths = UninstallPaths.Resolve(Environment.GetEnvironmentVariable);
    return new UninstallCommand(
        Console.In,
        Console.Out,
        interactive: !Console.IsInputRedirected && !Console.IsOutputRedirected,
        uninstallPaths,
        UninstallCommand.OtherServerProcesses,
        UninstallCommand.SettingsLock(Path.GetFullPath(uninstallPaths.SettingsPath)),
        UninstallCommand.OpenNotebooksIfOneNoteRuns,
        UninstallCommand.DarkModeMarker()).Run(args[1..]);
}

var builder = Host.CreateApplicationBuilder(args);

// stdout carries MCP JSON-RPC only; every log line goes to stderr and the rolling file log (AD-13).
var fileLog = FileLog.Start(new FileLogOptions(FileLog.ResolveDirectory(Environment.GetEnvironmentVariable)));
builder.Logging.AddOneNoteMcpLogging(fileLog.Logger);

builder.Services
    .AddOneNoteMcp()
    .WithStdioServerTransport();

// The journal prune at startup, in the background, then daily (AD-8).
builder.Services.AddJournalPruning();
builder.Services.AddOpenedCopiesSweep();

// #317: the search-cache fill once, in the background, after the client connects. Only this host adds it.
builder.Services.AddPageTextCacheFill();

// #279 (AD-22): the update check at startup, in the background, then daily. Only this host adds it.
builder.Services.AddUpdateCheck();

var host = builder.Build();

var startupLogger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Startup");

// AD-10 Where the files live: the first-start copy of the old settings.json, before the first read. It never fails start-up.
var settingsStore = host.Services.GetRequiredService<SettingsStore>();
StartupLog.SettingsMoved(startupLogger, SettingsMove.Run(settingsStore));
var settings = settingsStore.Read();
StartupLog.Started(startupLogger, ServerSetup.Version, Environment.ProcessId, settings, fileLog);

// Integrity at startup (AD-3): levels and process IDs only. Every activation checks again before COM is called.
StartupLog.Integrity(startupLogger, host.Services.GetRequiredService<IProcessProbe>().CheckIntegrity());

// AD-7 (backlog 59): a page-background marker left by a server process that ended is handled now, under the write lock
// only if it is free at once (otherwise the next page write handles it). It never fails start-up.
try
{
    if (host.Services.GetRequiredService<IOneNoteGateway>() is ComGateway comGateway)
    {
        await comGateway.RecoverDarkModeMarkerAsync(host.Services.GetRequiredService<WriteLock>(), CancellationToken.None);
    }
}
#pragma warning disable CA1031 // The recovery is best-effort; the next UpdatePageContent call handles the marker too.
catch (Exception ex)
#pragma warning restore CA1031
{
    DarkModeLog.Line(startupLogger, $"the start-up check of the page-background marker failed ({ex.GetType().Name}).");
}

await host.RunAsync();
return 0;
