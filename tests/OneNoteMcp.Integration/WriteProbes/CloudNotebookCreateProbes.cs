using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Xml.Linq;
using OneNoteMcp.Com;
using OneNoteMcp.Com.Interop;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using Xunit;
using static OneNoteMcp.Integration.WriteProbes.ProbeXml;
using CoreScope = OneNoteMcp.Core.HierarchyScope;

namespace OneNoteMcp.Integration.WriteProbes;

/// <summary>
/// Backlog 26, scenario <c>cloud-notebook-create</c>: what <c>OpenHierarchy</c> does with <c>cftNone</c> and
/// <c>cftNotebook</c> at a OneDrive URL that is missing, open, closed with content, a plain folder, or spelled another
/// way. Every URL is <c>&lt;MCP Test Cloud's parent&gt;/probe26 &lt;letter&gt; &lt;stamp&gt;/</c> (step F also sends two other spellings
/// of A's), and every call goes through <see cref="TestNotebook"/>'s stamped-URL guards. It never deletes anything, never
/// navigates and never closes a notebook this run didn't stamp. Hitl: see the pauses. Calls time out at 60 s, and a
/// timed-out call stops the run.
/// <para>
/// Steps: <see cref="CloudCreateRun.AllSteps"/>. <c>ONENOTE_MCP_PROBE_STEPS</c> selects some; steps that need A's notebook
/// (b, c, f, h) or a run to list (g) then need <c>ONENOTE_MCP_PROBE_STAMP</c> too, unless a runs with them.
/// <see cref="CloudCreateRun.H"/> (the network off) runs only when it is selected by name.
/// </para>
/// </summary>
[Collection(ThrowawayOpenState.Name)]
public sealed class CloudNotebookCreateProbes(ITestOutputHelper output)
{
    public const string ScenarioName = "cloud-notebook-create";

    [Fact]
    public async Task CloudNotebookCreate()
    {
        ProbeSession.RequireScenario(ScenarioName);

        // Before any OneNote call: which steps, and which run they belong to.
        var run = CloudCreateRun.Plan(
            Environment.GetEnvironmentVariable("ONENOTE_MCP_PROBE_STEPS"),
            Environment.GetEnvironmentVariable("ONENOTE_MCP_PROBE_STAMP"),
            HierarchyProbes.Stamp(),
            stamp => Directory.Exists(CloudCreateRun.Marker(stamp)));
        using var s = new ProbeSession(ScenarioName, output, ProbeSession.ProbeCallSeconds);
        s.RerunHint = run.Hint;
        s.Echo(run.Hint);
        Directory.CreateDirectory(CloudCreateRun.Marker(run.Stamp));
        s.Recorder.Row("setup-run", "Setup", "-", null, null, new { run.Stamp, run.Reused, run.Steps });

        await s.SetupAsync("setup", () => s.CloudIdAsync());
        var cloudBase = await s.SetupAsync("setup", async () => TestNotebookGuard.CloudProbeBase((await s.NotebooksAsync()).ToString()));
        var p = new CloudCreateSteps(s, run.Stamp, cloudBase);

        await s.StepAsync(CloudCreateRun.A, p.MissingFirstAsync);
        await s.StepAsync(CloudCreateRun.B, p.SameNameOpenAsync);
        await s.StepAsync(CloudCreateRun.C, p.ClosedContentAsync);
        await s.StepAsync(CloudCreateRun.D, () => p.PlainFolderAsync('D', CreateFileType.cftNotebook));
        await s.StepAsync(CloudCreateRun.E, () => p.PlainFolderAsync('E', CreateFileType.cftNone));
        await s.StepAsync(CloudCreateRun.F, p.NameVariantsAsync);
        if (run.Steps.Contains(CloudCreateRun.H))
        {
            await s.StepAsync(CloudCreateRun.H, p.OfflineAsync); // never in the default run
        }

        await s.StepAsync(CloudCreateRun.G, p.LeftoversAsync);

        s.Finish();
    }
}

/// <summary>Backlog 26: one run's stamp and steps. Pure: unit-tested.</summary>
internal sealed record CloudCreateRun(string Stamp, bool Reused, IReadOnlyList<string> Steps)
{
    public const string A = "a-missing-first";
    public const string B = "b-same-name-open";
    public const string C = "c-closed-content";
    public const string D = "d-plain-folder-notebook";
    public const string E = "e-plain-folder-none";
    public const string F = "f-name-variants";
    public const string G = "g-leftovers";

    public const string H = "h-offline";

    /// <summary>The default run.</summary>
    public static readonly IReadOnlyList<string> AllSteps = [A, B, C, D, E, F, G];

    /// <summary>What <c>ONENOTE_MCP_PROBE_STEPS</c> may name: the default run's steps, and <see cref="H"/>.</summary>
    public static readonly IReadOnlyList<string> Selectable = [A, B, C, D, E, F, H, G];

    private static readonly string[] NeedARun = [B, C, F, G, H];

    public string Hint =>
        $"This run's stamp is {Stamp}. To rerun some of its steps, set ONENOTE_MCP_PROBE_STAMP={Stamp} and ONENOTE_MCP_PROBE_STEPS to those steps ({string.Join(", ", Selectable.Skip(1))}). "
        + $"At the end, look for the notebooks and OneDrive folders {string.Join(", ", TestNotebookGuard.CloudProbeLetters.Select(l => $"\"{TestNotebookGuard.CloudProbeName(l, Stamp)}\""))}; \"{TestNotebookGuard.CloudProbeName(TestNotebookGuard.CloudProbeNeverLetter, Stamp)}\" should not exist.";

    /// <summary>Marks a stamp as one this scenario used, so a typo can't name a run that never was. Local, and empty.</summary>
    public static string Marker(string stamp) => Path.Combine(ProbeRecorder.ProbesDir, CloudNotebookCreateProbes.ScenarioName, stamp);

    /// <summary>
    /// The run to make: <paramref name="reusedStamp"/>'s (which must exist), else a new one. Throws on an unknown step, on a
    /// step that needs an earlier run without its stamp, and on step a in an earlier run (its URL must never have existed).
    /// </summary>
    public static CloudCreateRun Plan(string? steps, string? reusedStamp, string newStamp, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        var chosen = string.IsNullOrWhiteSpace(steps)
            ? AllSteps
            : steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var unknown = chosen.Where(c => !Selectable.Contains(c)).ToList();
        if (unknown.Count > 0 || chosen.Count == 0)
        {
            throw new InvalidOperationException($"ONENOTE_MCP_PROBE_STEPS names no step, or an unknown one ({string.Join(", ", unknown)}). The steps are: {string.Join(", ", Selectable)}.");
        }

        if (string.IsNullOrWhiteSpace(reusedStamp))
        {
            if (!chosen.Contains(A) && chosen.Any(NeedARun.Contains))
            {
                throw new InvalidOperationException($"These steps continue an earlier run, so set ONENOTE_MCP_PROBE_STAMP to its stamp, or include {A}.");
            }

            return TestNotebookGuard.IsStamp(newStamp) ? new CloudCreateRun(newStamp, false, chosen) : throw new InvalidOperationException("The new run's stamp is malformed.");
        }

        var stamp = reusedStamp.Trim();
        if (!TestNotebookGuard.IsStamp(stamp) || !exists(stamp))
        {
            throw new InvalidOperationException("ONENOTE_MCP_PROBE_STAMP isn't the stamp of an earlier run of this scenario.");
        }

        if (chosen.Contains(A))
        {
            throw new InvalidOperationException($"{A} needs a URL that never existed, so it can't run in an earlier run: leave it out of ONENOTE_MCP_PROBE_STEPS, or unset ONENOTE_MCP_PROBE_STAMP.");
        }

        return new CloudCreateRun(stamp, true, chosen);
    }
}

/// <summary>Whose notebook an open returned: none (no ID), this run's for the URL sent, or anything else.</summary>
internal enum CloudOpenVerdict
{
    None,
    Ours,
    Unexpected,
}

/// <summary>Backlog 26: the pure parts of the rows.</summary>
internal static class CloudCreate
{
    public const string PageTitle = "probe26 page";

    /// <summary>
    /// Judges an open. Unexpected: a notebook that wasn't open before and isn't at this run's stamped paths appeared, or the
    /// returned ID isn't a notebook at <paramref name="letter"/>'s path (in the notebook list, else in the by-ID read).
    /// </summary>
    public static CloudOpenVerdict Judge(string? returnedId, XElement? readById, XElement notebooksAfter, IReadOnlySet<string> openBefore, char letter, string cloudBase, string stamp)
    {
        ArgumentNullException.ThrowIfNull(notebooksAfter);
        ArgumentNullException.ThrowIfNull(openBefore);
        var after = notebooksAfter.Elements(One + "Notebook").ToList();
        if (after.Any(n => !openBefore.Contains((string?)n.Attribute("ID") ?? string.Empty) && Letter(n, cloudBase, stamp) is null))
        {
            return CloudOpenVerdict.Unexpected;
        }

        if (string.IsNullOrEmpty(returnedId))
        {
            return CloudOpenVerdict.None;
        }

        var notebook = after.FirstOrDefault(n => (string?)n.Attribute("ID") == returnedId)
            ?? (readById?.Name == One + "Notebook" && (string?)readById.Attribute("ID") == returnedId ? readById : null);
        return notebook is not null && Letter(notebook, cloudBase, stamp) == letter ? CloudOpenVerdict.Ours : CloudOpenVerdict.Unexpected;
    }

    public static char? Letter(XElement notebook, string cloudBase, string stamp) =>
        TestNotebookGuard.CloudProbeLetter((string?)notebook.Attribute("path"), cloudBase, stamp);

    /// <summary>The children of one of our notebooks: how many, and the names of those this probe made (any other child is "other").</summary>
    public static object Children(XElement notebook)
    {
        ArgumentNullException.ThrowIfNull(notebook);
        var children = ProbeXml.Children(notebook);
        return new
        {
            count = children.Count,
            items = children.Select(c => $"{c.Kind}: {OwnName(c.Name)}").ToList(),
            pages = notebook.Elements(One + "Section").Where(x => (string?)x.Attribute("isInRecycleBin") != "true").Elements(One + "Page").Select(p => OwnName((string?)p.Attribute("name"))).ToList(),
            recycleBin = notebook.Elements(One + "SectionGroup").Any(g => (string?)g.Attribute("isRecycleBin") == "true"),
        };
    }

    /// <summary>
    /// What COM says that bears on sync: every attribute (but names and path) of one of our notebooks and of its sections.
    /// The 2013 schema has no sync status; <c>areAllPagesAvailable</c> and <c>lastModifiedTime</c> are the nearest.
    /// </summary>
    public static object State(XElement notebook)
    {
        ArgumentNullException.ThrowIfNull(notebook);
        return new { notebook = Attributes(notebook), sections = notebook.Elements(One + "Section").Select(Attributes).ToList() };
    }

    private static Dictionary<string, string> Attributes(XElement e) =>
        e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not ("name" or "nickname" or "path")).ToDictionary(a => a.Name.LocalName, a => a.Value);

    private static string OwnName(string? name) => name is TestNotebookGuard.CloudProbeSectionName or PageTitle ? name : "other";
}

/// <summary>
/// Whether the network reads as off, by two tests that must agree: no real interface is up with a default gateway, and a
/// TCP connect to OneDrive's host fails. Adapter names are never recorded.
/// </summary>
internal sealed record NetworkState(int InterfacesUp, bool TcpConnects)
{
    private static readonly string[] VirtualMarkers = ["virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "loopback", "wsl", "docker", "tap-", "wireguard", "wintun", "vpn"];

    public bool InterfacesOff => InterfacesUp == 0;

    public bool Off => InterfacesOff && !TcpConnects;

    /// <summary>A non-loopback, non-tunnel, non-virtual interface that is up and has a default gateway.</summary>
    public static bool IsRealUp(NetworkInterfaceType type, OperationalStatus status, bool hasGateway, string name, string description) =>
        type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        && status == OperationalStatus.Up
        && hasGateway
        && !VirtualMarkers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase) || description.Contains(m, StringComparison.OrdinalIgnoreCase));

    public static async Task<NetworkState> ReadAsync(CancellationToken ct)
    {
        var tcp = await TcpAsync(ct);
        var up = NetworkInterface.GetAllNetworkInterfaces().Count(n => IsRealUp(n.NetworkInterfaceType, n.OperationalStatus, HasGateway(n), n.Name, n.Description));
        return new NetworkState(up, tcp);
    }

    /// <summary>A TCP connect to OneDrive's host on 443, within 2 s; nothing is sent.</summary>
    public static async Task<bool> TcpAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(TestNotebookGuard.CloudHost, 443, limit.Token);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool HasGateway(NetworkInterface n)
    {
        try
        {
            return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
        }
        catch (NetworkInformationException)
        {
            return false; // it went away while being read
        }
    }
}

/// <summary>Reachable at every look for <paramref name="neededMs"/>; one miss starts again.</summary>
internal sealed class OnlineStreak(long neededMs)
{
    private long? since;

    public bool Observe(bool reachable, long atMs)
    {
        since = reachable ? since ?? atMs : null;
        return since is { } start && atMs - start >= neededMs;
    }
}

/// <summary>Backlog 26's steps.</summary>
internal sealed class CloudCreateSteps(ProbeSession s, string stamp, string cloudBase)
{
    private const string Q = "backlog 26";
    private static readonly int[] CreateSeconds = [0, 1, 2, 5, 10];
    private static readonly int[] ShortSeconds = [0, 1, 2];
    private static readonly int[] ReopenSeconds = [0, 1, 2, 5, 10, 20, 30, 60, 120, 180];

    private string Url(char letter) => TestNotebookGuard.CloudProbeUrl(cloudBase, letter, stamp);

    private string Name(char letter) => TestNotebookGuard.CloudProbeName(letter, stamp);

    /// <summary>How a pause names the OneDrive place.</summary>
    private static string OneDrivePlace => $"OneDrive on the web, the folder that holds \"{TestNotebook.CloudNotebookName}\"";

    private static string SyncText(string name) =>
        $"In OneNote open File > Info > View Sync Status, press Sync Now on \"{name}\" and on \"{TestNotebook.CloudNotebookName}\", wait about 30 seconds and expand both. "
        + "Tell the team lead whether each says \"Up to date\" or shows an error (with its code; report 0xE0000644 at once).";

    // --- A ----------------------------------------------------------------------------------------------------------

    public async Task MissingFirstAsync()
    {
        if (await OpenIdAsync('A') is not null)
        {
            NotProbed("a", "notebook A is already open");
            return;
        }

        var missing = await OpenAsync("a-none-missing", "a URL that never existed", Url('A'), 'A', CreateFileType.cftNone, CreateSeconds);
        if (!await PauseAsync(
                "a-nothing-appeared",
                $"The probe just asked OneNote whether \"{Name('A')}\" exists. Nothing should have been made. Open {OneDrivePlace}, refresh it, and look for \"{Name('A')}\"; look in OneNote's notebook list too. "
                + "Tell the team lead what you see in each. If it is in neither place, continue: the probe then creates that notebook. If it is in either place, don't touch it and answer \"skip\"."))
        {
            return;
        }

        if (missing.Attempt.Ok)
        {
            s.Recorder.Row("a-notebook", Q, "OpenHierarchy(cftNotebook)", null, null, new { notProbed = "cftNone opened something at the missing URL, so this isn't the missing-first sequence any more" });
            return;
        }

        var made = await OpenAsync("a-notebook", "the same URL, straight after the miss", Url('A'), 'A', CreateFileType.cftNotebook, CreateSeconds);
        if (made.Id is not null)
        {
            await SyncAsync("a-sync", made.Id);
        }

        await PauseAsync(
            "a-created",
            $"The probe asked OneNote to create the notebook \"{Name('A')}\" (the call {(made.Id is null ? "FAILED" : "succeeded")}). Check three things and tell the team lead each: "
            + $"(1) whether OneNote's notebook list shows \"{Name('A')}\", and whether OneNote came to the front or showed a dialog; "
            + $"(2) {SyncText(Name('A'))} (3) in {OneDrivePlace}, whether \"{Name('A')}\" is there. Don't open, rename or change it. Then continue.");
    }

    // --- B ----------------------------------------------------------------------------------------------------------

    public async Task SameNameOpenAsync()
    {
        if (await OpenIdAsync('A') is null)
        {
            NotProbed("b", "notebook A isn't open");
            return;
        }

        await OpenAsync("b-notebook-open", "A's URL while A is open", Url('A'), 'A', CreateFileType.cftNotebook, ShortSeconds);
        await s.SettleAsync("b-notebook-open", Q);
        await OpenAsync("b-none-open", "A's URL while A is open", Url('A'), 'A', CreateFileType.cftNone, ShortSeconds);
        await s.SettleAsync("b-none-open", Q);
    }

    // --- C ----------------------------------------------------------------------------------------------------------

    public async Task ClosedContentAsync()
    {
        if (await OpenIdAsync('A') is not { } id)
        {
            NotProbed("c", "notebook A isn't open");
            return;
        }

        if (!await ContentAsync(id))
        {
            return;
        }

        await SyncAsync("c-sync", id);
        if (!await PauseAsync(
                "c-up-to-date",
                $"The probe put a section \"{TestNotebookGuard.CloudProbeSectionName}\" with one page \"{CloudCreate.PageTitle}\" into \"{Name('A')}\". {SyncText(Name('A'))} "
                + $"Also check in OneNote for the web that \"{Name('A')}\" shows that section and page. Then click the page {ProbeSession.SafePage(cloud: true)} in OneNote, so that \"{Name('A')}\" isn't on screen. "
                + "Only if it says \"Up to date\" and the web shows the page, continue: the probe then closes the notebook and opens it again (a \"OneNote is syncing changes\" box may show; leave it alone). Otherwise answer \"skip\"."))
        {
            return;
        }

        if (!await CloseAsync("c-close-1", 'A'))
        {
            return;
        }

        await OpenAsync("c-notebook-closed", "A's URL while A is closed, with content", Url('A'), 'A', CreateFileType.cftNotebook, ReopenSeconds);
        if (await OpenIdAsync('A') is { } reopened)
        {
            await SyncAsync("c-sync-2", reopened);
        }

        if (!await PauseAsync(
                "c-up-to-date-2",
                $"The probe reopened \"{Name('A')}\" with the create call. Tell the team lead whether OneNote's list shows \"{Name('A')}\" once, whether it still holds the section \"{TestNotebookGuard.CloudProbeSectionName}\" with its page, "
                + $"and whether {OneDrivePlace} still shows one folder \"{Name('A')}\" (no second one, such as \"{Name('A')} 1\"). {SyncText(Name('A'))} "
                + $"Then click the page {ProbeSession.SafePage(cloud: true)} in OneNote. If it says \"Up to date\", continue: the probe closes it and opens it once more, the other way. If it shows an error, a duplicate or lost content, answer \"skip\"."))
        {
            return;
        }

        if (await CloseAsync("c-close-2", 'A'))
        {
            await OpenAsync("c-none-closed", "A's URL while A is closed, with content (the check-first hit)", Url('A'), 'A', CreateFileType.cftNone, ReopenSeconds);
        }
    }

    /// <summary>The section and its page in A, made once (a rerun finds them).</summary>
    private async Task<bool> ContentAsync(string notebookId)
    {
        if (!await NotShownAsync(notebookId, 'A', "c-content"))
        {
            return false;
        }

        var tree = await s.TreeAsync(notebookId);
        var sectionId = TestNotebookGuard.FindSectionId(tree.ToString(), TestNotebookGuard.CloudProbeSectionName);
        if (sectionId is null)
        {
            var (attempt, id) = await CallAsync("OpenHierarchy-cftSection", () => TestNotebook.CreateCloudProbeSectionAsync(s.Gateway, notebookId, stamp, ProbeSession.Ct));
            s.Recorder.Row("c-section", Q, "OpenHierarchy(cftSection)", new { relativeName = TestNotebookGuard.CloudProbeSectionName + ".one" }, attempt, new { id });
            if (!attempt.Ok || string.IsNullOrEmpty(id))
            {
                return false;
            }

            sectionId = id;
            tree = await s.TreeAsync(notebookId);
        }

        var pages = ById(tree, sectionId)?.Elements(One + "Page").ToList() ?? [];
        if (pages.Any(x => (string?)x.Attribute("name") == CloudCreate.PageTitle))
        {
            s.Recorder.Row("c-page", Q, "-", null, null, new { alreadyThere = true });
            return true;
        }

        var section = sectionId;
        var (created, page) = await CallAsync("CreateNewPage", () => TestNotebook.WriteCloudProbeContentAsync(
            s.Gateway,
            notebookId,
            section,
            app =>
            {
                app.CreateNewPage(section, out var newId, OneNoteMcp.Com.Interop.NewPageStyle.npsBlankPageWithTitle);
                return newId;
            },
            "CreateNewPage",
            stamp,
            ProbeSession.Ct));
        s.Recorder.Row("c-page-create", Q, "CreateNewPage", null, created, new { id = page });
        if (!created.Ok || string.IsNullOrEmpty(page))
        {
            return false;
        }

        var date = ParseUtc(Lmt(await s.PageAsync(page)) ?? throw new InvalidOperationException("The new page has no lastModifiedTime."));
        var xml = Page(page, Title(CloudCreate.PageTitle) + Outline(null, Oe(null, "probe26 text")));
        var (titled, _) = await CallAsync("UpdatePageContent", () => TestNotebook.WriteCloudProbeContentAsync(
            s.Gateway,
            notebookId,
            page,
            app =>
            {
                app.UpdatePageContent(xml, date, XMLSchema.xs2013, force: false);
                return true;
            },
            "UpdatePageContent",
            stamp,
            ProbeSession.Ct));
        s.Recorder.Row("c-page-title", Q, "UpdatePageContent", null, titled, new { children = CloudCreate.Children(await s.TreeAsync(notebookId)) });
        return titled.Ok;
    }

    // --- D, E -------------------------------------------------------------------------------------------------------

    public async Task PlainFolderAsync(char letter, CreateFileType type)
    {
        var tag = char.ToLowerInvariant(letter);
        if (await OpenIdAsync(letter) is not null)
        {
            NotProbed($"{tag}", $"notebook {letter} is already open");
            return;
        }

        if (!await PauseAsync(
                $"{tag}-make-folder",
                $"In {OneDrivePlace}, make a new folder there named exactly \"{Name(letter)}\" (copy the name from here). Open it and upload one small text file of your own making into it, such as note.txt with the word test. "
                + "Put nothing else in it. Then continue: the probe opens that folder's address in OneNote, and it may become a notebook. If you don't want this, answer \"skip\"."))
        {
            NotProbed($"{tag}", "pause skipped: the folder wasn't made");
            return;
        }

        var opened = await OpenAsync($"{tag}-plain-folder", "a plain OneDrive folder holding one text file", Url(letter), letter, type, CreateSeconds);
        if (opened.Id is not null)
        {
            await SyncAsync($"{tag}-sync", opened.Id);
        }

        await PauseAsync(
            $"{tag}-after",
            $"The call on the folder \"{Name(letter)}\" {(opened.Id is null ? "FAILED" : "succeeded")}. Open that folder in OneDrive on the web, refresh it, and tell the team lead: is your text file still there and unchanged, and what other files are there now? "
            + $"Also say whether OneNote's notebook list shows \"{Name(letter)}\". {(opened.Id is null ? string.Empty : SyncText(Name(letter)) + " ")}Change nothing. Then continue.");
    }

    // --- F ----------------------------------------------------------------------------------------------------------

    public async Task NameVariantsAsync()
    {
        if (await OpenIdAsync('A') is null)
        {
            NotProbed("f", "notebook A isn't open, so it can't be shown to exist before its close");
            return;
        }

        if (!await PauseAsync(
                "f-up-to-date",
                $"The probe is about to close \"{Name('A')}\" and open it again twice, from two other spellings of its address. {SyncText(Name('A'))} "
                + $"Then click the page {ProbeSession.SafePage(cloud: true)} in OneNote. If it says \"Up to date\", continue; otherwise answer \"skip\"."))
        {
            return;
        }

        if (!await CloseAsync("f-close-1", 'A'))
        {
            return;
        }

        var (noSlash, otherCase) = TestNotebookGuard.CloudProbeVariants(cloudBase, stamp);
        var first = await OpenAsync("f-no-slash", "A's URL without the trailing slash, A closed", noSlash, 'A', CreateFileType.cftNone, CreateSeconds);
        if (first.Id is not null && !await CloseAsync("f-close-2", 'A'))
        {
            return;
        }

        if (await OpenIdAsync('A') is not null)
        {
            NotProbed("f-other-case", "notebook A is open");
            return;
        }

        await OpenAsync("f-other-case", "A's URL with the folder's letters in upper case, A closed", otherCase, 'A', CreateFileType.cftNone, CreateSeconds);
        await PauseAsync(
            "f-after",
            $"Tell the team lead how OneNote's notebook list names the notebook now (\"{Name('A')}\" or \"{Name('A').ToUpperInvariant()}\", once or twice, or not at all), and whether {OneDrivePlace} still holds just one such folder. Change nothing. Then continue.");
    }

    // --- H ----------------------------------------------------------------------------------------------------------

    /// <summary>The limit of A's offline call: being offline may make it slow.</summary>
    private const int OfflineCallSeconds = 100;

    /// <summary>
    /// With the network off: what <c>cftNone</c> returns at closed A's URL, which exists, and at H's, which never did; then
    /// both again online. <c>cftNotebook</c> is never sent here. Between the pause and the wait's end no OneNote call is made.
    /// </summary>
    public async Task OfflineAsync()
    {
        if (await OpenIdAsync('A') is null)
        {
            NotProbed("h", "notebook A isn't open, so it can't be shown to exist before its close");
            return;
        }

        if (!await PauseAsync(
                "h-up-to-date",
                $"The probe is about to close \"{Name('A')}\", then try to open it with the network off. {SyncText(Name('A'))} "
                + $"Then click the page {ProbeSession.SafePage(cloud: true)} in OneNote. If it says \"Up to date\", continue (a \"OneNote is syncing changes\" box may show; leave it alone); otherwise answer \"skip\"."))
        {
            return;
        }

        if (!await CloseAsync("h-close-1", 'A'))
        {
            return;
        }

        // A's offline call has its own limit, so its own gateway: activated now, so the timed call doesn't include that.
        var slow = s.CreateSideGateway(OfflineCallSeconds);
        _ = await s.NotebooksAsync(slow);

        var hint = s.RerunHint;
        s.RerunHint = "If the network is off, turn it back on. " + hint; // in the pause and message if the run stops meanwhile
        if (!await PauseAsync("h-go-offline", "Run the command the main session sent you, then just leave it. (If you don't want the network to go off, answer \"skip\".)"))
        {
            NotProbed("h-offline", "pause skipped: the network wasn't turned off");
        }
        else
        {
            await WhileOfflineAsync(slow);
        }

        await BackOnlineAsync();
        s.RerunHint = hint;
    }

    private async Task WhileOfflineAsync(ComGateway slow)
    {
        var watch = Stopwatch.StartNew();
        var state = await NetworkState.ReadAsync(ProbeSession.Ct);
        while (!state.Off && watch.ElapsedMilliseconds < 180_000)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ProbeSession.Ct);
            state = await NetworkState.ReadAsync(ProbeSession.Ct);
        }

        s.Recorder.Row("h-network-off", Q, "-", null, null, new { state.Off, network = state, waitedMs = watch.ElapsedMilliseconds });
        if (!state.Off)
        {
            NotProbed("h-offline", "the network never went off within 180 s");
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(5), ProbeSession.Ct);
        await OpenAsync("h-none-closed-offline", "A's URL while A is closed and the network is off", Url('A'), 'A', CreateFileType.cftNone, CreateSeconds, offline: true, callGateway: slow);
        await OpenAsync("h-none-missing-offline", "a URL that never existed, while the network is off", Url(TestNotebookGuard.CloudProbeNeverLetter), TestNotebookGuard.CloudProbeNeverLetter, CreateFileType.cftNone, CreateSeconds, offline: true);
    }

    private async Task BackOnlineAsync()
    {
        var watch = Stopwatch.StartNew();
        var streak = new OnlineStreak(10_000);
        var online = streak.Observe(await NetworkState.TcpAsync(ProbeSession.Ct), watch.ElapsedMilliseconds);
        while (!online && watch.ElapsedMilliseconds < 300_000)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ProbeSession.Ct);
            online = streak.Observe(await NetworkState.TcpAsync(ProbeSession.Ct), watch.ElapsedMilliseconds);
        }

        s.Recorder.Row("h-network-on", Q, "-", null, null, new { online, waitedMs = watch.ElapsedMilliseconds });
        if (!online)
        {
            NotProbed("h-online", "OneDrive wasn't reachable for 10 s in a row within 300 s");
            await PauseAsync(
                "h-still-offline",
                $"OneDrive still can't be reached, so the probe makes no more calls in this step. Turn the network back on, then tell the team lead whether OneNote's list shows \"{Name('A')}\". Change nothing in OneNote. Then continue.");
            return;
        }

        await s.SettleAsync("h-network-on", Q);
        if (await OpenIdAsync('A') is not null)
        {
            await CloseAsync("h-close-2", 'A'); // opened while offline
        }

        if (await OpenIdAsync('A') is null)
        {
            await OpenAsync("h-none-closed-online", "A's URL while A is closed, back online", Url('A'), 'A', CreateFileType.cftNone, CreateSeconds);
        }
        else
        {
            NotProbed("h-none-closed-online", "notebook A is still open");
        }

        var never = TestNotebookGuard.CloudProbeNeverLetter;
        await OpenAsync("h-none-missing-online", "a URL that never existed, back online", Url(never), never, CreateFileType.cftNone, CreateSeconds);
        await PauseAsync(
            "h-after",
            $"Tell the team lead: (1) whether OneNote's notebook list shows \"{Name('A')}\" once, with its content, and nothing named \"{Name(never)}\"; any dialog or error you saw; "
            + $"(2) whether {OneDrivePlace} holds one \"{Name('A')}\" and no \"{Name(never)}\"; (3) {SyncText(Name('A'))} Change nothing. Then continue.");
    }

    // --- G ----------------------------------------------------------------------------------------------------------

    public async Task LeftoversAsync()
    {
        var open = (await s.NotebooksAsync()).Elements(One + "Notebook").Select(n => CloudCreate.Letter(n, cloudBase, stamp)).OfType<char>().Select(Name).ToList();
        var folders = TestNotebookGuard.CloudProbeLetters.Select(Name).ToList();
        s.Recorder.Row("g-leftovers", Q, "GetHierarchy", null, null, new { openInOneNote = open, closeByHand = open, deleteFromOneDriveIfThere = folders, shouldNotExist = Name(TestNotebookGuard.CloudProbeNeverLetter) });
        await PauseAsync(
            "g-leftovers",
            (open.Count == 0
                ? "None of this run's notebooks is open in OneNote. "
                : $"Still open in OneNote: {Quoted(open)}. In OneNote, right-click each of these and choose Close This Notebook; close nothing else. ")
            + $"Then in {OneDrivePlace}, delete whichever of these folders exist: {Quoted(folders)} (and any numbered copy of them you reported). Delete nothing else. "
            + $"\"{Name(TestNotebookGuard.CloudProbeNeverLetter)}\" should not exist in either place: if it does, tell the team lead first. "
            + $"Then {SyncText(TestNotebook.CloudNotebookName)} Then continue.");
    }

    private static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"\"{n}\""));

    // --- Calls ------------------------------------------------------------------------------------------------------

    private sealed record OpenedNotebook(Attempt Attempt, string? Id);

    /// <summary>
    /// One guarded open or create and its row. Straight after the call returns it reads the returned ID's children (the read
    /// <c>create_notebook</c> makes for its emptiness check), before anything else; then it judges whose notebook that is,
    /// and, for ours, reads it at each of <paramref name="seconds"/>. A notebook that isn't ours stops the run. With
    /// <paramref name="offline"/> the call is sent only while the network reads as off, and is marked valid only if it still
    /// does after. <paramref name="callGateway"/> makes the one call under its own limit.
    /// </summary>
    private async Task<OpenedNotebook> OpenAsync(string probe, string shape, string url, char letter, CreateFileType type, int[] seconds, bool offline = false, ComGateway? callGateway = null)
    {
        var method = $"OpenHierarchy({type})";
        var before = await s.NotebooksAsync();
        var openBefore = before.Elements(One + "Notebook").Select(n => (string?)n.Attribute("ID")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var oursBefore = Ours(before, letter);
        var stateBefore = oursBefore is null ? null : CloudCreate.State(await s.TreeAsync(oursBefore, CoreScope.Sections));
        var (allowed, check) = await CallAsync(method, () => TestNotebook.CheckCloudProbeOpenAsync(s.Gateway, url, type, stamp, ProbeSession.Ct));
        if (check is null)
        {
            s.Recorder.Row(probe, Q, method, new { shape }, allowed, new { notSent = true });
            return new OpenedNotebook(allowed, null);
        }

        var networkBefore = offline ? await NetworkState.ReadAsync(ProbeSession.Ct) : null;
        if (networkBefore is { Off: false })
        {
            s.Recorder.Row(probe, Q, method, new { shape }, null, new { notSent = true, invalid = true, stillOfflineBefore = false, networkBefore });
            return new OpenedNotebook(ProbeSession.NotShownRefusal with { Message = "not sent: the network was on" }, null);
        }

        var limit = s.LimitOf(callGateway);
        var focus = ProbeSession.Foreground();
        var (attempt, id) = await ProbeSession.TryValueAsync(() => TestNotebook.OpenCloudProbeAsync(callGateway ?? s.Gateway, check, ProbeSession.Ct));
        var watch = Stopwatch.StartNew();
        var networkRead = offline ? NetworkState.ReadAsync(ProbeSession.Ct) : null; // started now, so it doesn't delay the first read
        var focusKept = ProbeSession.Foreground() == focus;
        if (ProbeSession.Blocked(attempt, limit))
        {
            var atTimeout = networkRead is null ? null : await networkRead;
            s.Recorder.Row($"{probe}-blocked", Q, method, new { shape }, attempt, new { limitSeconds = limit, networkBefore, networkAfter = atTimeout });
        }

        await s.CheckTimeoutAsync(method, attempt, limit); // stops the run on a timeout

        XElement? first = null;
        Attempt? firstRead = null;
        var firstAtMs = watch.ElapsedMilliseconds;
        if (!string.IsNullOrEmpty(id))
        {
            (firstRead, first) = await ProbeSession.TryValueAsync(() => s.TreeAsync(id, CoreScope.Children));
        }

        var firstDoneMs = watch.ElapsedMilliseconds;
        if (firstRead is { Ok: false })
        {
            // Recorded first, because a blocked read stops the run before the row below. The ID stays out: it isn't known to be ours.
            firstRead = firstRead with { Message = null };
            s.Recorder.Row($"{probe}-first-read", Q, "GetHierarchy", new { shape }, firstRead, new { open = attempt.Outcome, openMs = attempt.Ms });
            await s.CheckTimeoutAsync("GetHierarchy", firstRead);
        }

        var networkAfter = networkRead is null ? null : await networkRead;
        var after = await s.NotebooksAsync();
        var verdict = CloudCreate.Judge(id, first, after, openBefore, letter, cloudBase, stamp);
        if (verdict == CloudOpenVerdict.Unexpected)
        {
            s.Recorder.Row(probe, Q, method, new { shape }, attempt, new { notebook = "unexpected", focusKept });
            Stop($"{probe}: an unexpected notebook was returned or appeared");
        }

        var ours = verdict == CloudOpenVerdict.Ours ? id : null;
        var path = ours is null ? null : (string?)(after.Elements(One + "Notebook").FirstOrDefault(n => (string?)n.Attribute("ID") == ours) ?? first)?.Attribute("path");
        var points = new List<object>();
        if (ours is not null)
        {
            foreach (var at in seconds)
            {
                var wait = (at * 1000L) - watch.ElapsedMilliseconds;
                if (wait > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(wait), ProbeSession.Ct);
                }

                points.Add(await PointAsync(ours, at, watch, url));
            }
        }

        s.Recorder.Row(probe, Q, method, new { shape, url, type = type.ToString() }, attempt, new
        {
            id = ours,
            limitSeconds = limit,
            stillOfflineBefore = networkBefore?.Off,
            stillOfflineAfter = networkAfter?.Off,
            invalid = offline ? networkAfter is not { Off: true } : (bool?)null,
            networkBefore,
            networkAfter,
            emptyId = attempt.Ok && string.IsNullOrEmpty(id),
            wasOpenBefore = oursBefore is not null,
            sameIdAsBefore = ours is null || oursBefore is null ? (bool?)null : ours == oursBefore,
            sameIdAsLastSeen = ours is null || !lastSeen.TryGetValue(letter, out var last) ? (bool?)null : ours == last,
            readBackPath = path,
            pathKeyEqualsUrl = path is null ? (bool?)null : GrantKeys.Comparer.Equals(GrantKeys.NotebookKey(path), GrantKeys.NotebookKey(url)),
            pathExactlyUrl = path is null ? (bool?)null : path == url,
            appearedInList = ours is not null && after.Elements(One + "Notebook").Any(n => (string?)n.Attribute("ID") == ours),
            firstRead = first is null || ours is null ? null : new { startedMs = firstAtMs, doneMs = firstDoneMs, scope = "Children", children = CloudCreate.Children(first), pathKnown = first.Attribute("path") is not null },
            timeline = points,
            oursAtPathInList = after.Elements(One + "Notebook").Count(n => CloudCreate.Letter(n, cloudBase, stamp) == letter),
            stateBefore,
            stateAfter = ours is null ? null : await StateAsync(ours),
            focusKept,
        });
        if (ours is not null)
        {
            lastSeen[letter] = ours;
        }

        return new OpenedNotebook(attempt, ours);
    }

    /// <summary>The ID each letter's notebook last had in this process (a closed notebook's ID is otherwise gone).</summary>
    private readonly Dictionary<char, string> lastSeen = [];

    private async Task<object> PointAsync(string id, int atSeconds, Stopwatch watch, string url)
    {
        var startedMs = watch.ElapsedMilliseconds;
        try
        {
            var tree = await s.TreeAsync(id);
            var path = (string?)tree.Attribute("path");
            if (CloudCreate.Letter(tree, cloudBase, stamp) is null)
            {
                s.Recorder.Row($"{s.CurrentStep}-timeline", Q, "GetHierarchy", null, null, new { notebook = "unexpected" });
                Stop($"{s.CurrentStep}: the notebook's path is no longer this run's");
            }

            return new
            {
                atSeconds,
                startedMs,
                doneMs = watch.ElapsedMilliseconds,
                pathKeyEqualsUrl = path is not null && GrantKeys.Comparer.Equals(GrantKeys.NotebookKey(path), GrantKeys.NotebookKey(url)),
                children = CloudCreate.Children(tree),
                listed = (await s.NotebooksAsync()).Elements(One + "Notebook").Any(n => (string?)n.Attribute("ID") == id),
            };
        }
        catch (OneNoteException ex) when (ex.Code is not (ErrorCode.Timeout or ErrorCode.ComBusy))
        {
            return new { atSeconds, startedMs, error = ex.Code.ToString(), hresult = ex.ComHResult is { } h ? ProbeValue.HResultText(h) : null };
        }
    }

    private async Task<object> StateAsync(string id)
    {
        try
        {
            return CloudCreate.State(await s.TreeAsync(id, CoreScope.Sections));
        }
        catch (OneNoteException ex) when (ex.Code is not (ErrorCode.Timeout or ErrorCode.ComBusy))
        {
            return new { error = ex.Code.ToString() };
        }
    }

    private async Task SyncAsync(string probe, string id)
    {
        var before = await StateAsync(id);
        var focus = ProbeSession.Foreground();
        var (attempt, _) = await CallAsync("SyncHierarchy", async () =>
        {
            await TestNotebook.SyncCloudProbeAsync(s.Gateway, id, stamp, ProbeSession.Ct);
            return true;
        });
        s.Recorder.Row(probe, Q, "SyncHierarchy", null, attempt, new { before, after = await StateAsync(id), focusKept = ProbeSession.Foreground() == focus });
    }

    /// <summary>The guarded close, and whether the notebook left the list with every other notebook still there (if not, the run stops).</summary>
    private async Task<bool> CloseAsync(string probe, char letter)
    {
        if (await OpenIdAsync(letter) is not { } id)
        {
            NotProbed(probe, $"notebook {letter} isn't open");
            return false;
        }

        if (!await NotShownAsync(id, letter, probe))
        {
            return false;
        }

        var tree = await s.TreeAsync(id);
        var others = Ids(await s.NotebooksAsync()).Where(x => x != id).ToList();
        lastSeen[letter] = id;
        var focus = ProbeSession.Foreground();
        var (attempt, _) = await CallAsync("CloseNotebook", async () =>
        {
            await TestNotebook.CloseCloudProbeAsync(s.Gateway, id, stamp, ProbeSession.Ct);
            return true;
        });
        var focusKept = ProbeSession.Foreground() == focus;
        var watch = Stopwatch.StartNew();
        var after = Ids(await s.NotebooksAsync());
        while (after.Contains(id) && watch.ElapsedMilliseconds < 10_000)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ProbeSession.Ct);
            after = Ids(await s.NotebooksAsync());
        }

        var leftList = !after.Contains(id);
        var othersKept = others.All(after.Contains);
        s.Recorder.Row(probe, Q, "CloseNotebook", new { force = false, letter = letter.ToString() }, attempt, new
        {
            id,
            childrenBefore = CloudCreate.Children(tree),
            leftList,
            leftListMs = watch.ElapsedMilliseconds,
            othersKept,
            focusKept,
        });
        if (!othersKept)
        {
            Stop($"{probe}: another notebook left the list too");
        }

        await s.SettleAsync(probe, Q);
        return attempt.Ok && leftList;
    }

    /// <summary>A guarded call. A timeout stops the run, and so does a guard refusal (none is expected).</summary>
    private async Task<(Attempt Attempt, T? Value)> CallAsync<T>(string method, Func<Task<T>> call)
    {
        var (attempt, value) = await ProbeSession.TryValueAsync(call);
        await s.CheckTimeoutAsync(method, attempt);
        if (attempt.Outcome == "refused")
        {
            s.Recorder.Row($"{s.CurrentStep}-refused", Q, method, null, attempt, null);
            Stop($"{s.CurrentStep}: the guard refused {method}");
        }

        return (attempt, value);
    }

    /// <summary>Trips the breaker, so no further COM call is made, and stops the run.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private void Stop(string why)
    {
        s.Probe.Trip(why);
        s.Echo($"STOPPED: {why}. {s.RerunHint}");
        throw new ProbeSession.ProbeStoppedException($"Stopped: {why}. {s.RerunHint}");
    }

    /// <summary>A pause; one nobody answers stops the run rather than letting the next step go on alone.</summary>
    private async Task<bool> PauseAsync(string step, string instruction)
    {
        try
        {
            return await s.PauseAsync(step, instruction);
        }
        catch (TimeoutException)
        {
            s.Recorder.Row(step, "hitl", "unanswered", null, null, null);
            Stop($"nobody answered the pause {step}");
            return false;
        }
    }

    /// <summary>Whether the notebook is off screen, after a pause when it wasn't (a shown cloud notebook can raise "OneNote is syncing changes").</summary>
    private async Task<bool> NotShownAsync(string id, char letter, string probe)
    {
        if (ProbeSession.Shown(await s.TreeAsync(id)).Count == 0)
        {
            return true;
        }

        await PauseAsync($"{probe}-show-elsewhere", $"In OneNote, click the page {ProbeSession.SafePage(cloud: true)}, so that nothing of \"{Name(letter)}\" is on screen. Don't type. Then continue.");
        var off = ProbeSession.Shown(await s.TreeAsync(id)).Count == 0;
        s.Recorder.Row($"{probe}-shown-check", Q, "GetHierarchy", null, off ? null : ProbeSession.NotShownRefusal, new { offScreen = off });
        return off;
    }

    private async Task<string?> OpenIdAsync(char letter) => Ours(await s.NotebooksAsync(), letter);

    private string? Ours(XElement notebooks, char letter) =>
        notebooks.Elements(One + "Notebook").Where(n => CloudCreate.Letter(n, cloudBase, stamp) == letter).Select(n => (string?)n.Attribute("ID")).FirstOrDefault();

    private static HashSet<string> Ids(XElement notebooks) =>
        notebooks.Elements(One + "Notebook").Select(n => (string?)n.Attribute("ID")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private void NotProbed(string probe, string why) => s.Recorder.Row(probe, Q, "-", null, null, new { notProbed = why });
}
