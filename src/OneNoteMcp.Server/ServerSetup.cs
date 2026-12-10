using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Com;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.AppState;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.Updates;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server.Grants;
using OneNoteMcp.Server.Journal;
using OneNoteMcp.Server.Logging;
using OneNoteMcp.Server.Search;
using OneNoteMcp.Server.Tools;
using OneNoteMcp.Server.Updates;

namespace OneNoteMcp.Server;

/// <summary>
/// The one service registration, shared by <c>Program</c> and the tool-contract test so both see the same server.
/// The transport is added by the caller.
/// </summary>
public static class ServerSetup
{
    public const string ServerName = "OneNoteMcp";

    /// <summary>
    /// <c>&lt;Version&gt;</c> from <c>Directory.Build.props</c>: the release tag (AD-19) and <c>serverInfo.version</c>.
    /// Its major.minor is the tool contract version (AD-14).
    /// </summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>
    /// The server's logging (AD-13), shared by <c>Program</c> and the logging test: stdout carries MCP JSON-RPC only,
    /// so every record goes to stderr as one line, and to the rolling file log when <paramref name="fileLogger"/> is set
    /// (it is disposed with the logger factory).
    /// </summary>
    public static ILoggingBuilder AddOneNoteMcpLogging(this ILoggingBuilder logging, Serilog.Core.Logger? fileLogger)
    {
        ArgumentNullException.ThrowIfNull(logging);

        logging.ClearProviders();
        logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        logging.AddSimpleConsole(o => o.SingleLine = true); // one stderr line per log record
        if (fileLogger is not null)
        {
            Serilog.SerilogLoggingBuilderExtensions.AddSerilog(logging, fileLogger, dispose: true);
        }

        return logging;
    }

    /// <param name="services">The service collection.</param>
    /// <param name="environment">Reads <see cref="GuideSkill.PluginVariable"/> only (AD-15), so tests can pick whether the
    /// guide is served and which update route the update notice names (#279); <see cref="Environment.GetEnvironmentVariable(string)"/> when null. The other environment reads here
    /// still use the process environment.</param>
    public static IMcpServerBuilder AddOneNoteMcp(this IServiceCollection services, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        // Read side of settings.json (AD-10): every Read() re-reads the file, so one instance serves the process.
        // Backlog 13: the OneDrive folders, read from the registry and environment at most every 30 s, for the protected-by-path
        // rule (reads, writes, snapshots) and the export-root guard (which also refuses a root too close to a OneDrive folder).
        services.AddSingleton(_ => OneDriveAccounts.ForThisUser());
        services.AddSingleton(_ => new SettingsStore());
        services.AddSingleton<IProcessProbe, ProcessProbe>();
        // AD-18 (backlog 31): one set of pending-write records, shared by the gateway, which records each write it sends, and
        // both pipelines, which check other processes' records after taking the write lock.
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.PendingWrites");
            return new PendingWrites(
                PendingWrites.DefaultFolder(Environment.GetEnvironmentVariable),
                TimeProvider.System,
                problem => PendingWritesLog.Problem(logger, problem));
        });
        // AD-7 Colours kept on a dark page background (backlog 59): the switch of OneNote's page background around each
        // UpdatePageContent call, its crash marker in %USERPROFILE%\.onenote-mcp (AD-10), logged with registry values only (AD-13).
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.DarkMode");
            return DarkModeSwitch.ForThisUser(Environment.GetEnvironmentVariable, line => DarkModeLog.Line(logger, line));
        });
        // The gateway re-reads timeouts, allowSilentActivation and keepColoursInDarkMode from settings.json at every activation (AD-3); the plugin option's environment variable overrides keepColoursInDarkMode (backlog 63).
        services.AddSingleton<IOneNoteGateway>(sp => new ComGateway(
            sp.GetRequiredService<IProcessProbe>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<PendingWrites>(),
            sp.GetRequiredService<DarkModeSwitch>()));
        // The result store (AD-20) is in this process's memory only, and re-reads results{} from settings.json when used.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new ResultStore(TimeProvider.System, () => settings.Read().Results);
        });
        services.AddSingleton<ITextBlockMeasure>(EnvelopeMeasure.Instance);
        // AD-21: one access check, re-reading settings.json at every check (AD-10); the writer stores the user's grants.
        services.AddSingleton(sp => new SettingsWriter(sp.GetRequiredService<SettingsStore>(), TimeProvider.System));
        // AD-6 Form route: this process's connection role, decided once from initialize; the approvals store beside the
        // settings file in use (AD-10); and the requests' lifecycle, bound to this process's ID and start time.
        services.AddSingleton<FormConnection>();
        services.AddSingleton(sp => ApprovalsStore.For(sp.GetRequiredService<SettingsWriter>(), TimeProvider.System));
        // #337: a folder outside the export roots, approved from the chat (the dialog or the form), becomes a new root.
        services.AddSingleton(sp => new ExportFolderApproval(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<SettingsWriter>(),
            TimeProvider.System,
            sp.GetRequiredService<OneDriveAccounts>().Current));
        services.AddSingleton(sp =>
        {
            var liveness = new ProcessLiveness();
            return new PermissionRequests(
                sp.GetRequiredService<ApprovalsStore>(),
                new ProcessIdentity(liveness.CurrentProcessId, liveness.CurrentProcessStartUtc),
                TimeProvider.System,
                sp.GetRequiredService<IOneNoteGateway>(),
                sp.GetRequiredService<SettingsWriter>(),
                sp.GetRequiredService<FormConnection>(),
                FolderCheck(sp),
                sp.GetRequiredService<ExportFolderApproval>());
        });
        services.AddSingleton<RequestPermissionUseCase>();
        services.AddSingleton<GetPermissionRequestUseCase>();
        services.AddSingleton<AnswerPermissionUseCase>();
        // Entry 15 (Phill, 2026-11-17, Q1): one export-root guard, its verdict cached, shared by reads (a warning) and writes (refused).
        services.AddSingleton(sp => new ExportRootGuard(sp.GetRequiredService<IOneNoteGateway>(), TimeProvider.System, oneDrive: sp.GetRequiredService<OneDriveAccounts>().Current));
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new ReadAccess(sp.GetRequiredService<IOneNoteGateway>(), settings.Read, sp.GetRequiredService<SettingsWriter>(), TimeProvider.System, sp.GetRequiredService<ExportRootGuard>(), sp.GetRequiredService<OneDriveAccounts>().Current, sp.GetRequiredService<PermissionRequests>());
        });
        services.AddSingleton(sp => sp.GetRequiredService<ReadAccess>().Results);
        services.AddSingleton<ResultDelivery>();
        // #279 (AD-22): the update notice's in-memory state. Building it makes no request: only the hosted service that
        // AddUpdateCheck registers runs a check, so test hosts never call out. The setting updateCheck is read at every check.
        services.TryAddSingleton<IReleaseSource>(_ => new GitHubReleaseSource());
        var plugin = environment(GuideSkill.PluginVariable) == "1";
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new UpdateCheck(Version, plugin, () => settings.Read().UpdateCheck, sp.GetRequiredService<IReleaseSource>(), TimeProvider.System);
        });
        // #317: the tool calls running now, so the background search-cache fill yields to them.
        services.AddSingleton<ToolActivity>();
        services.AddSingleton(sp => new ToolRunner(sp.GetRequiredService<ILogger<ToolRunner>>(), sp.GetRequiredService<ResultDelivery>(), sp.GetRequiredService<FormConnection>(), sp.GetRequiredService<UpdateCheck>(), sp.GetRequiredService<ToolActivity>()));
        services.AddSingleton<GetHierarchyUseCase>();
        services.AddSingleton<ListProtectedPagesUseCase>();
        services.AddSingleton<GetHierarchyParentUseCase>();
        services.AddSingleton<GetSpecialLocationUseCase>();
        services.AddSingleton<GetHyperlinkToObjectUseCase>();
        services.AddSingleton<GetWebHyperlinkToObjectUseCase>();
        services.AddSingleton<IssuedPathCaches>();
        services.AddSingleton(sp => new GetPageContentUseCase(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<ReadAccess>(), sp.GetRequiredService<IssuedPathCaches>()));
        services.AddSingleton<GetBinaryPageContentUseCase>();
        // find_pages' page-text cache (AD-12) is in this process's memory only, and re-reads search{} once per call.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new PageTextCache(() => settings.Read().Search);
        });
        services.AddSingleton(sp => new FindPagesUseCase(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<PageTextCache>(), sp.GetRequiredService<ReadAccess>()));
        // #317: the one background fill of that cache. Building it calls nothing; only the hosted service AddPageTextCacheFill
        // registers runs it, so test hosts never fill.
        services.AddSingleton(sp => new PageTextCacheFill(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<PageTextCache>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<ToolActivity>(),
            TimeProvider.System));
        services.AddSingleton<FindMetaUseCase>();
        services.AddSingleton<ReadResultUseCase>();
        // AD-7's AppState pipeline (stories 4.3, 4.4): no grant, the 120 s deadline, outcomeUnknown on an ambiguous step 7,
        // and the write lock (AD-18) for close_notebook and open_notebook only, waiting up to timeouts.callSeconds.
        services.AddSingleton(sp => new AppStatePipeline(
            sp.GetRequiredService<IOneNoteGateway>(),
            TimeProvider.System,
            writeLock: sp.GetRequiredService<WriteLock>(),
            lockWait: () => sp.GetRequiredService<SettingsStore>().Read().Timeouts.Call,
            pendingWrites: sp.GetRequiredService<PendingWrites>()));
        services.AddSingleton<NavigateToUseCase>();
        services.AddSingleton<SyncHierarchyUseCase>();
        services.AddSingleton<GetWindowsUseCase>();
        // Story 4.7: navigate_to_url; its log line never has the link (AD-13).
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.NavigateToUrl");
            return new NavigateToUrlUseCase(
                sp.GetRequiredService<IOneNoteGateway>(),
                sp.GetRequiredService<AppStatePipeline>(),
                sp.GetRequiredService<ReadAccess>(),
                entry => NavigateToUrlLog.Called(logger, entry));
        });
        // Story 4.4: close_notebook; its reopen route follows open_notebook's path rule, OneDrive folders included (round-3 F5).
        services.AddSingleton(sp => new CloseNotebookUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<AppStatePipeline>(),
            oneDrive: sp.GetRequiredService<OneDriveAccounts>().Current));
        // Story 4.9: quick_filing, one waiting call per process (the use case is the slot); its log line has lengths, never text (AD-13).
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.QuickFiling");
            return new QuickFilingUseCase(
                sp.GetRequiredService<IOneNoteGateway>(),
                sp.GetRequiredService<AppStatePipeline>(),
                TimeProvider.System,
                log: entry => QuickFilingLog.Called(logger, entry));
        });
        // Story 4.5: open_notebook, refusing a OneDrive folder at step 1 and under the lock; its log line never has the path (AD-13).
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.OpenNotebook");
            return new OpenNotebookUseCase(
                sp.GetRequiredService<IOneNoteGateway>(),
                sp.GetRequiredService<AppStatePipeline>(),
                sp.GetRequiredService<OneDriveAccounts>().Current,
                entry => OpenNotebookLog.Called(logger, entry));
        });
        services.AddSingleton(sp => new ListGrantsUseCase(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<SettingsStore>().Read, TimeProvider.System, sp.GetRequiredService<ReadAccess>()));
        // Backlog 27: list_journal, reading the journal folder settings.json names, re-read at every call.
        services.AddSingleton(sp => new ListJournalUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<SettingsStore>().Read,
            TimeProvider.System,
            sp.GetRequiredService<ITextBlockMeasure>()));

        // Writes (AD-7): the machine-wide write lock (AD-18), logging each hold with IDs and timings only (AD-13); the
        // write-grant check, re-reading settings.json at every check (AD-10); and the step runner.
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.WriteLock");
            return new WriteLock(WriteLock.DefaultName, held => WriteLockLog.Held(logger, held));
        });
        services.AddSingleton(sp => new WriteAccess(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<SettingsStore>().Read));
        // Step 1's write-grant dialog (AD-6): it re-reads the open notebooks through the gateway and stores the grant.
        services.AddSingleton(sp => new WriteGrantDialog(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<SettingsWriter>(), TimeProvider.System));
        services.AddSingleton(sp => new WritePipeline(
            sp.GetRequiredService<WriteLock>(),
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<PageTextCache>(),
            sp.GetRequiredService<SettingsStore>().Read,
            TimeProvider.System,
            dialog: sp.GetRequiredService<WriteGrantDialog>(),
            guard: sp.GetRequiredService<ExportRootGuard>(),
            pendingWrites: sp.GetRequiredService<PendingWrites>()));
        // Story 3.14: with parentPageId, create_page checks a protected section's read grant and takes a hierarchy entry.
        services.AddSingleton(sp => new CreatePageUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<WritePipeline>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<HierarchySnapshot>()));

        // The recovery journal (AD-8): the store re-reads journal{} from settings.json at every write and logs each entry
        // with IDs and sizes only (AD-13); step 6's page snapshot writes through it; the pruner re-reads journal{} at
        // every prune. Pruning itself runs only where AddJournalPruning registers it (the server's own host).
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.Journal");
            return new JournalStore(sp.GetRequiredService<SettingsStore>().Read, written => JournalLog.Written(logger, written));
        });
        services.AddSingleton(sp => new PageSnapshot(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<JournalStore>(), TimeProvider.System));
        services.AddSingleton(sp => new JournalPruner(sp.GetRequiredService<SettingsStore>().Read, TimeProvider.System));

        // PageWrite (AD-7): the write grant, the non-prompting read-grant check that decides what messages may name
        // (AD-21), and step 6's snapshot.
        services.AddSingleton(sp => new PageWriteServices(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<PageSnapshot>(),
            sp.GetRequiredService<IssuedPathCaches>()));
        services.AddSingleton<UpdatePageContentUseCase>();
        services.AddSingleton<UpdatePageElementsUseCase>();
        services.AddSingleton<DeletePageContentUseCase>();

        // restore_from_journal (AD-8): a Create that reads one entry from the journal folder settings.json names, re-read
        // at every call.
        services.AddSingleton(sp => new RestoreFromJournalUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<WritePipeline>(),
            sp.GetRequiredService<SettingsStore>().Read,
            oneDrive: sp.GetRequiredService<OneDriveAccounts>().Current));

        // Story 5.3: section, section-group and notebook creates (AD-7 Create). A notebook create writes its automatic
        // grant (AD-6 grantedVia: created) through the settings writer, inside the write lock. Backlog 26: its dialog offers
        // the OneDrive folders of the personal account's open notebooks; a notebook created there gets no grant, and a local
        // folder inside OneDrive is refused.
        services.AddSingleton(sp => new CreateHierarchyUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<WritePipeline>(),
            sp.GetRequiredService<SettingsStore>().Read,
            sp.GetRequiredService<SettingsWriter>(),
            TimeProvider.System,
            sp.GetRequiredService<OneDriveAccounts>().PersonalCid,
            oneDriveFolders: sp.GetRequiredService<OneDriveAccounts>().Current));

        // Story 5.4: UpdateHierarchy renames and reorders (AD-7 HierarchyWrite), each with a hierarchy journal entry (AD-8).
        services.AddSingleton(sp => new HierarchySnapshot(sp.GetRequiredService<IOneNoteGateway>(), sp.GetRequiredService<JournalStore>(), TimeProvider.System));
        services.AddSingleton(sp => new HierarchyWriteServices(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<HierarchySnapshot>()));
        services.AddSingleton<UpdateHierarchyUseCase>();

        // Story 3.4: a page move (AD-7 HierarchyWrite), one UpdateHierarchy with a hierarchy entry per section (AD-8).
        services.AddSingleton<MoveHierarchyObjectUseCase>();

        // Story 3.5: a restore out of the recycle bin (AD-7 HierarchyWrite, AD-8), one UpdateHierarchy of the target with a
        // hierarchy entry; it reads the soft-delete entries from the journal folder settings.json names, at every call.
        services.AddSingleton(sp =>
        {
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("OneNoteMcp.Server.Journal");
            return new RestoreFromRecycleBinUseCase(
                sp.GetRequiredService<HierarchyWriteServices>(),
                sp.GetRequiredService<WritePipeline>(),
                sp.GetRequiredService<SettingsStore>().Read,
                restoredFromNotSaved: (entryId, why) => JournalLog.RestoredFromNotSaved(logger, entryId, why));
        });

        // Story 3.14: a page's subpage level (AD-7 HierarchyWrite), one UpdateHierarchy of its section with a hierarchy entry.
        services.AddSingleton<SetPageLevelUseCase>();

        // Story 3.6: a merge (AD-7 HierarchyWrite), one MergeSections with a hierarchy entry of the destination (AD-8).
        services.AddSingleton<MergeSectionsUseCase>();

        // Story 5.5: soft delete (AD-7 SoftDelete). A page takes a page snapshot as a page write does; a section or section
        // group takes a hierarchy snapshot (AD-8).
        services.AddSingleton(sp => new SoftDeleteUseCase(
            sp.GetRequiredService<PageWriteServices>(),
            sp.GetRequiredService<HierarchySnapshot>(),
            sp.GetRequiredService<WritePipeline>()));
        // Story 5.6: permanent deletes (AD-7 PermanentDelete, 600 s deadline). A section is backed up with Publish into the
        // journal's backups folder, waited for on the system clock; an empty section group gets a hierarchy entry (5.5's snapshot).
        services.AddSingleton(sp => new SectionBackup(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<JournalStore>(),
            sp.GetRequiredService<SettingsStore>().Read,
            TimeProvider.System));
        services.AddSingleton(sp => new PermanentDeleteServices(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<WriteAccess>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<PageSnapshot>(),
            sp.GetRequiredService<HierarchySnapshot>(),
            sp.GetRequiredService<SectionBackup>()));
        services.AddSingleton<PermanentDeleteUseCase>();

        // Story 3.3: publish (AD-7 ExternalWrite, 600 s deadline): a page as PDF under an export root, re-reading
        // exportRoots and timeouts.publishSeconds from settings.json at every call; the landing wait runs on the system clock.
        services.AddSingleton(sp => new PublishUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<ReadAccess>(),
            sp.GetRequiredService<SettingsStore>().Read,
            sp.GetRequiredService<WritePipeline>(),
            TimeProvider.System,
            exportFolders: sp.GetRequiredService<ExportFolderApproval>()));

        // Story 3.8: open_package (AD-7 ExternalWrite): unpack a package into the opened-copies folder, outside OneDrive
        // (Phill's Q3 (a)), open it, wait for its pages.
        services.AddSingleton(sp => new OpenPackageUseCase(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<SettingsStore>().Read,
            sp.GetRequiredService<WritePipeline>(),
            TimeProvider.System,
            oneDrive: sp.GetRequiredService<OneDriveAccounts>().Current));

        var builder = services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = ServerName, Version = Version };
                // AD-15: the guide's must-know rules, on every connection.
                o.ServerInstructions = ServerInstructions.Text;
            })
            .WithTools<GetHierarchyTool>(EnvelopeJson.Options)
            .WithTools<GetHierarchyParentTool>(EnvelopeJson.Options)
            .WithTools<GetSpecialLocationTool>(EnvelopeJson.Options)
            .WithTools<GetHyperlinkToObjectTool>(EnvelopeJson.Options)
            .WithTools<GetWebHyperlinkToObjectTool>(EnvelopeJson.Options)
            .WithTools<GetPageContentTool>(EnvelopeJson.Options)
            .WithTools<GetBinaryPageContentTool>(EnvelopeJson.Options)
            .WithTools<FindPagesTool>(EnvelopeJson.Options)
            .WithTools<FindMetaTool>(EnvelopeJson.Options)
            .WithTools<ReadResultTool>(EnvelopeJson.Options)
            .WithTools<NavigateToTool>(EnvelopeJson.Options)
            .WithTools<NavigateToUrlTool>(EnvelopeJson.Options)
            .WithTools<SyncHierarchyTool>(EnvelopeJson.Options)
            .WithTools<GetWindowsTool>(EnvelopeJson.Options)
            .WithTools<CloseNotebookTool>(EnvelopeJson.Options)
            .WithTools<OpenNotebookTool>(EnvelopeJson.Options)
            .WithTools<QuickFilingTool>(EnvelopeJson.Options)
            .WithTools<ListGrantsTool>(EnvelopeJson.Options)
            .WithTools<ListJournalTool>(EnvelopeJson.Options)
            .WithTools<ListProtectedPagesTool>(EnvelopeJson.Options)
            .WithTools<CreatePageTool>(EnvelopeJson.Options)
            .WithTools<UpdatePageContentTool>(EnvelopeJson.Options)
            .WithTools<UpdatePageElementsTool>(EnvelopeJson.Options)
            .WithTools<DeletePageContentTool>(EnvelopeJson.Options)
            .WithTools<RestoreFromJournalTool>(EnvelopeJson.Options)
            .WithTools<CreateSectionTool>(EnvelopeJson.Options)
            .WithTools<CreateSectionGroupTool>(EnvelopeJson.Options)
            .WithTools<CreateNotebookTool>(EnvelopeJson.Options)
            .WithTools<RenameHierarchyObjectTool>(EnvelopeJson.Options)
            .WithTools<ReorderHierarchyChildrenTool>(EnvelopeJson.Options)
            .WithTools<MoveHierarchyObjectTool>(EnvelopeJson.Options)
            .WithTools<RestoreFromRecycleBinTool>(EnvelopeJson.Options)
            .WithTools<SetPageLevelTool>(EnvelopeJson.Options)
            .WithTools<MergeSectionsTool>(EnvelopeJson.Options)
            .WithTools<DeleteHierarchyObjectTool>(EnvelopeJson.Options)
            .WithTools<PermanentlyDeleteHierarchyObjectTool>(EnvelopeJson.Options)
            .WithTools<PublishTool>(EnvelopeJson.Options)
            .WithTools<OpenPackageTool>(EnvelopeJson.Options)
            // AD-6 Form route: the in-chat permission form, its three tools and its resource (MCP Apps).
            .WithTools<PermissionTools>(EnvelopeJson.Options)
            .WithResources([PermissionForm.Resource()])
            .WithMcpApps();

        // AD-15: the guide as an MCP skill, unless the plugin serves its own (ONENOTE_MCP_PLUGIN=1).
        if (GuideSkill.Serves(environment))
        {
            builder = builder.WithSkillPackages([GuideSkill.Package()]);
        }

        // Story 2.14 (AD-9): every input schema says up front that undeclared names are refused, and every call's
        // arguments are checked against its tool's schema before the SDK binds them.
        CloseInputSchemas(builder.Services);
        return builder.WithRequestFilters(filters =>
        {
            // AD-6 Form route: each role lists only its own form tools (AD-14 keeps one snapshot per role) ...
            filters.AddListToolsFilter(next => async (request, cancellationToken) =>
            {
                var result = await next(request, cancellationToken).ConfigureAwait(false);
                var role = GrantPrompts.RoleOf(request.Server);
                result.Tools = [.. result.Tools.Where(t => FormRoute.Lists(t.Name, role))];
                return result;
            });

            // ... and a form tool called on a role that doesn't list it gets the SDK's own unknown-tool error, as for a name
            // that doesn't exist. Checked before the arguments, so nothing about the tool shows.
            filters.AddCallToolFilter(next => (request, cancellationToken) =>
            {
                var name = request.Params?.Name ?? string.Empty;
                if (!FormRoute.Lists(name, GrantPrompts.RoleOf(request.Server)))
                {
                    throw new McpProtocolException($"Unknown tool: '{name}'", McpErrorCode.InvalidParams);
                }

                return next(request, cancellationToken);
            });

            filters.AddCallToolFilter(next => (request, cancellationToken) =>
            {
                // The SDK matches the tool before filters run. No match (an unknown tool) stays the SDK's JSON-RPC error.
                if (request.MatchedPrimitive is McpServerTool tool
                    && ArgumentCheck.Check(tool.ProtocolTool.Name, tool.ProtocolTool.InputSchema, request.Params?.Arguments) is { } message)
                {
                    var provider = request.Services ?? request.Server.Services
                        ?? throw new InvalidOperationException("The MCP request has no service provider.");
                    var refused = provider.GetRequiredService<ToolRunner>().Refuse(
                        tool.ProtocolTool.Name,
                        new OneNoteException(ErrorCode.InvalidArgument, message, retryable: false));
                    return ValueTask.FromResult(refused);
                }

                return next(request, cancellationToken);
            });
        });
    }

    /// <summary>
    /// The journal prune at startup and then daily (AD-8), as a hosted service. <c>Program</c> adds it to the server's
    /// host; test hosts built with <see cref="AddOneNoteMcp"/> leave it out, so they never prune a real journal folder.
    /// </summary>
    public static IServiceCollection AddJournalPruning(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHostedService(sp => new JournalPruneService(
            sp.GetRequiredService<JournalPruner>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<JournalPruneService>>()));
    }

    /// <summary>
    /// #279 (AD-22): the update check at startup and then every 24 h, as a hosted service. <c>Program</c> adds it to the
    /// server's host; test hosts built with <see cref="AddOneNoteMcp"/> leave it out, so they never call GitHub.
    /// </summary>
    public static IServiceCollection AddUpdateCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHostedService(sp => new UpdateCheckService(
            sp.GetRequiredService<UpdateCheck>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<UpdateCheckService>>()));
    }

    /// <summary>
    /// #317: the search-cache fill once at startup, in the background, after the client connects. <c>Program</c> adds it to
    /// the server's host; test hosts leave it out, so they never read pages in the background.
    /// </summary>
    public static IServiceCollection AddPageTextCacheFill(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHostedService(sp =>
        {
            var connection = sp.GetRequiredService<FormConnection>();
            var probe = sp.GetRequiredService<IProcessProbe>();
            return new PageTextCacheFillService(
                sp.GetRequiredService<PageTextCacheFill>(),
                () => connection.Decided ? connection.Role : null,
                () => probe.IsOneNoteRunning() && probe.HasOneNoteWindow(),
                TimeProvider.System,
                sp.GetRequiredService<ILogger<PageTextCacheFillService>>());
        });
    }

    /// <summary>
    /// Story 3.8 (Phill's cleanup answer (b)): one sweep of the opened-copies folder when the server starts. <c>Program</c>
    /// adds it to the server's host; test hosts leave it out, so they never delete a real copy.
    /// </summary>
    public static IServiceCollection AddOpenedCopiesSweep(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHostedService(sp => new OpenedCopiesSweepService(
            sp.GetRequiredService<IOneNoteGateway>(),
            sp.GetRequiredService<SettingsStore>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<OpenedCopiesSweepService>>()));
    }

    /// <summary>
    /// <c>create_notebook</c>'s location checks for a folder request's answer (AD-6 Approval lifecycle), resolved at the
    /// answer, so Core's access layer never references its use cases. Public for the tests' own registrations.
    /// </summary>
    public static Func<FolderAnswerCheck, CancellationToken, Task> FolderCheck(IServiceProvider services) =>
        (answer, ct) => services.GetRequiredService<CreateHierarchyUseCase>().CheckLocationAsync(answer, ct);

    /// <summary>
    /// Adds <c>"additionalProperties": false</c> to the input schema of every registered tool, so <c>tools/list</c>, the
    /// server's tool collection and <c>GetServices&lt;McpServerTool&gt;()</c> all show it (story 2.14, AD-9).
    /// </summary>
    private static void CloseInputSchemas(IServiceCollection services)
    {
        for (var i = 0; i < services.Count; i++)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType != typeof(McpServerTool) || descriptor.IsKeyedService)
            {
                continue;
            }

            if (descriptor.ImplementationInstance is McpServerTool instance)
            {
                CloseInputSchema(instance);
                continue;
            }

            Func<IServiceProvider, object> create = descriptor.ImplementationFactory
                ?? (descriptor.ImplementationType is { } type
                    ? sp => ActivatorUtilities.CreateInstance(sp, type)
                    : throw new InvalidOperationException("An McpServerTool registration has no instance, factory or type."));
            services[i] = new ServiceDescriptor(typeof(McpServerTool), sp => CloseInputSchema((McpServerTool)create(sp)), descriptor.Lifetime);
        }
    }

    private static McpServerTool CloseInputSchema(McpServerTool tool)
    {
        // AD-6 The form: the form's tools carry _meta.ui (the form's URI, and app-only visibility for the answering two)
        // from their McpAppUi attributes, on every copy of the tool, not only the server's own collection.
        McpApps.ApplyAppUiAttributes(tool);

        // The attribute names a fixed placeholder; the URI served is the one that changes with the form's HTML, since hosts
        // cache ui:// resources by URI (entry 13 live check 1, 2026-12-06).
        if (tool.ProtocolTool.Meta?["ui"] is JsonObject ui
            && ui["resourceUri"] is JsonValue uri
            && uri.TryGetValue<string>(out var named)
            && named == Grants.PermissionForm.AttributeUri)
        {
            ui["resourceUri"] = Grants.PermissionForm.Uri;
        }

        var schema = JsonNode.Parse(tool.ProtocolTool.InputSchema.GetRawText())!.AsObject();
        Close(schema);
        tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(schema);
        return tool;
    }

    /// <summary>
    /// Closes <paramref name="schema"/> and every object argument inside it that declares its members (story 2.9:
    /// <c>update_page_content</c>'s <c>basis</c>), and the object items of an array argument (<c>update_page_elements</c>' <c>edits</c>), so a misnamed member is refused rather than ignored. A dictionary
    /// (<c>additionalProperties</c> as a schema, no <c>properties</c>) stays open.
    /// </summary>
    private static void Close(JsonObject schema)
    {
        schema["additionalProperties"] = false;
        if (schema["properties"] is not JsonObject properties)
        {
            return;
        }

        foreach (var (_, property) in properties)
        {
            if (property is JsonObject nested && nested["properties"] is JsonObject && nested["additionalProperties"] is null)
            {
                Close(nested);
            }

            // An array of objects (update_page_elements' edits): each item's members are closed too.
            if (property is JsonObject array && array["items"] is JsonObject items && items["properties"] is JsonObject && items["additionalProperties"] is null)
            {
                Close(items);
            }
        }
    }

    private static string ReadVersion()
    {
        var assembly = typeof(ServerSetup).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
        {
            // Drop the "+<commit>" source-revision suffix the SDK appends.
            var plus = informational.IndexOf('+', StringComparison.Ordinal);
            return plus < 0 ? informational : informational[..plus];
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
