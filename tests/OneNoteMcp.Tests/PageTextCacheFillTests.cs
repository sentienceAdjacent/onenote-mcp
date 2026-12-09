using Microsoft.Extensions.Logging;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Server.Search;
using OneNoteMcp.Xml;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// #317: the background fill of find_pages' page-text cache. A fake gateway counts every read; the fill yields to tool
/// calls (<see cref="ToolActivity"/>), skips protected sections (AD-12, AD-21) and never takes the cache past its cap.
/// </summary>
public sealed class PageTextCacheFillTests
{
    private const string Ns = "xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"";
    private const string T1 = "2026-11-05T02:40:26.000Z";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- Fill -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Fill_ReadsEachPageOnce_ThenASearchMakesNoReads_SameResultAsCold()
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"), ("c", "gamma"));
        var cache = new PageTextCache(() => SearchSettings.Default);

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);
        Assert.Equal(["a", "b", "c"], gateway.Reads);
        Assert.Equal((3, 3, 3, 3), (result.Pages, result.Read, result.Cached, result.Entries));
        Assert.Equal(cache.TotalBytes, result.Bytes);

        // #333: listed from the hierarchy at pages scope, never with FindPages.
        Assert.Contains("GetHierarchy:Pages", gateway.Calls);
        Assert.DoesNotContain("FindPages", gateway.Calls);

        gateway.Reads.Clear();
        var search = await new FindPagesUseCase(gateway, cache).ExecuteAsync(new ToolCallContext("c"), "beta", string.Empty, fromRoot: true, Ct);
        Assert.Empty(gateway.Reads);
        var cold = await new FindPagesUseCase(gateway, new PageTextCache(() => new SearchSettings(0))).ExecuteAsync(new ToolCallContext("c"), "beta", string.Empty, fromRoot: true, Ct);
        Assert.Equal(cold.Xml, search.Xml);
        Assert.Equal(cold.Meta.Filtered, search.Meta.Filtered);
    }

    [Fact]
    public async Task ToolCallDuringATurn_WaitsForThatTurnOnly_ThenGoesFirst()
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"), ("c", "gamma"), ("d", "delta"), ("e", "epsilon"), ("f", "phi"), ("g", "rho"));
        var held = gateway.Hold("a");
        var activity = new ToolActivity();
        var cache = new PageTextCache(() => SearchSettings.Default);
        var fill = Task.Run(() => Fill(gateway, cache, activity).RunAsync(Ct), Ct);

        // The fill's first turn is in OneNote when a tool call starts.
        await Until(() => gateway.Reads.Count == 1);
        var call = activity.Enter();
        held.SetResult();
        await Until(() => gateway.Reads.Count == 5);
        await Task.Delay(200, Ct);
        Assert.Single(gateway.Turns); // the turn already sent ends; no other starts while the call runs
        Assert.Equal(["a", "b", "c", "d", "e"], gateway.Reads);

        // The call's own reads go first.
        await gateway.GetPageContentAsync("f", PageInfo.Basic, Ct);
        call.Dispose();

        var result = await fill.WaitAsync(Patience, Ct);
        Assert.Equal(["a", "b", "c", "d", "e", "f", "f", "g"], gateway.Reads);
        Assert.Equal(2, gateway.Turns.Count);
        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);

        // The call may have written a page of the first turn while the fill read it, so none of that turn's text is
        // cached (AD-7, spike 1); the next turn's is.
        Assert.Equal(2, cache.Count);
        Assert.False(cache.Contains("a", Time(T1)));
        Assert.False(cache.Contains("e", Time(T1)));
        Assert.True(cache.Contains("f", Time(T1)));
        Assert.True(cache.Contains("g", Time(T1)));
    }

    [Fact]
    public async Task Order_MostRecentlyModifiedFirst()
    {
        var gateway = Notebook(("old", "o"), ("new", "n"), ("mid", "m"), ("mid2", "m2"));
        gateway.SearchXml = Hierarchy(
            Page("old", "2026-01-01T00:00:00.000Z"),
            Page("new", "2026-12-01T00:00:00.000Z"),
            Page("mid", "2026-06-01T00:00:00.000Z"),
            Page("mid2", "2026-06-01T00:00:00.000Z"));

        await Fill(gateway, new PageTextCache(() => SearchSettings.Default)).RunAsync(Ct);

        // Equal times keep the listing's order.
        Assert.Equal(["new", "mid", "mid2", "old"], gateway.Reads);
    }

    [Fact]
    public async Task Turns_ReadUpToFivePagesEach_WithTheBudget()
    {
        var gateway = Notebook([.. Enumerable.Range(1, 12).Select(i => ($"p{i:00}", $"text {i}"))]);
        var cache = new PageTextCache(() => SearchSettings.Default);

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);
        Assert.Equal(new[] { 5, 5, 2 }, gateway.Turns.Select(t => t.Count));
        Assert.All(gateway.Budgets, b => Assert.Equal(TimeSpan.FromMilliseconds(200), b));
        Assert.Equal(12, result.Cached);
        Assert.Equal(12, gateway.Reads.Distinct().Count());
    }

    [Fact]
    public async Task TurnStoppedByItsBudget_TheRestGoFirstInTheNextTurn()
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"), ("c", "gamma"), ("d", "delta"), ("e", "epsilon"));
        gateway.ReadsPerTurn = 2;
        var cache = new PageTextCache(() => SearchSettings.Default);

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);
        Assert.Equal(new List<List<string>> { new() { "a", "b", "c", "d", "e" }, new() { "c", "d", "e" }, new() { "e" } }, gateway.Turns);
        Assert.Equal(["a", "b", "c", "d", "e"], gateway.Reads);
        Assert.Equal(5, cache.Count);
    }

    [Fact]
    public async Task ToolCallRunningAtStart_FillMakesNoCallUntilItEnds()
    {
        var gateway = Notebook(("a", "alpha"));
        var activity = new ToolActivity();
        var call = activity.Enter();
        var fill = Task.Run(() => Fill(gateway, new PageTextCache(() => SearchSettings.Default), activity).RunAsync(Ct), Ct);

        await Task.Delay(200, Ct);
        Assert.Empty(gateway.Calls);
        call.Dispose();
        call.Dispose(); // a second dispose changes nothing

        Assert.Equal(PageTextCacheFillOutcome.Done, (await fill.WaitAsync(Patience, Ct)).Outcome);
        Assert.False(activity.Busy);
        Assert.Equal(["a"], gateway.Reads);
    }

    // --- Protected sections ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProtectedSections_NeverRead_NeverCached_GrantedOrNot(bool granted)
    {
        using var h = new VaultHarness();
        if (granted)
        {
            h.Grant(V.VaultPath, V.VaultId);
        }

        var cache = new PageTextCache(() => SearchSettings.Default);
        var result = await new PageTextCacheFill(h.Gateway, cache, h.Access, new ToolActivity(), h.Clock).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);
        Assert.Equal([$"GetPageContent:{V.OpenPageId}"], h.Gateway.ContentCalls);
        Assert.Equal(1, cache.Count); // the open page; the recycle-bin page is skipped too
        Assert.False(cache.Contains(V.VaultPageId, Time("2026-11-07T00:00:00.000Z")));
        Assert.True(cache.Contains(V.OpenPageId, Time("2026-11-07T00:00:00.000Z")));
    }

    [Fact]
    public async Task DefaultBatch_OneReadPerPage_KeepsADeletedPage_StopsAtTheBudget()
    {
        using var h = new VaultHarness();
        IOneNoteGateway gateway = h.Gateway;

        var reads = await gateway.GetPageContentsAsync([V.OpenPageId, "{missing}", V.OpenPageId], PageInfo.Basic, TimeSpan.FromMinutes(1), Ct);
        Assert.Equal([V.OpenPageId, "{missing}", V.OpenPageId], reads.Select(r => r.PageId));
        Assert.Equal([true, false, true], reads.Select(r => r.Xml is not null));

        var one = await gateway.GetPageContentsAsync([V.OpenPageId, V.OpenPageId], PageInfo.Basic, TimeSpan.Zero, Ct);
        Assert.Single(one);
    }

    // --- Cap and off --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cap_FillStopsAtTheFirstPageThatWouldNotFit_EvictsNothing()
    {
        // cacheMaxMB 1 holds two of these 200,000-char pages, not three.
        var big = new string('x', 200_000);
        var gateway = Notebook(("a", big + " alpha"), ("b", big + " beta"), ("c", big + " gamma"), ("d", "delta"));
        var cache = new PageTextCache(() => new SearchSettings(1));

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Full, result.Outcome);
        Assert.Equal(["a", "b", "c", "d"], gateway.Reads); // one turn
        Assert.Equal(2, cache.Count);
        Assert.Equal(2, result.Cached);
        Assert.True(cache.TotalBytes <= 1024L * 1024);
        Assert.True(cache.Contains("a", Time(T1)));
        Assert.True(cache.Contains("b", Time(T1)));
    }

    [Theory]
    [InlineData(64, false)]
    [InlineData(0, true)]
    public async Task Off_NoGatewayCall(int cacheMaxMB, bool fillCacheAtStart)
    {
        var gateway = Notebook(("a", "alpha"));
        var result = await Fill(gateway, new PageTextCache(() => new SearchSettings(cacheMaxMB, fillCacheAtStart))).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Off, result.Outcome);
        Assert.Empty(gateway.Calls);
    }

    [Fact]
    public async Task CacheTurnedOffDuringATurn_CachesNothingFromIt_NoOtherTurn()
    {
        var gateway = Notebook([.. Enumerable.Range(1, 7).Select(i => ($"p{i}", $"text {i}"))]);
        var maxMB = 64;
        gateway.OnRead = _ => maxMB = 0;
        var cache = new PageTextCache(() => new SearchSettings(maxMB));
        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Off, result.Outcome);
        Assert.Single(gateway.Turns);
        Assert.Equal(5, gateway.Reads.Count);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void TryAddWithinCap_NeverEvicts_ReplacesTheSamePage()
    {
        var cache = new PageTextCache(() => SearchSettings.Default);
        var cap = PageTextCache.SizeOf("a", "xx") + PageTextCache.SizeOf("b", "yy");
        Assert.True(cache.TryAddWithinCap("a", Time(T1), "xx", cap));
        Assert.True(cache.TryAddWithinCap("b", Time(T1), "yy", cap));
        Assert.False(cache.TryAddWithinCap("c", Time(T1), "z", cap));
        Assert.Equal(2, cache.Count);

        // A new time for a cached page replaces its entry; its old size is freed first.
        Assert.True(cache.TryAddWithinCap("a", Time("2026-11-05T02:41:00.000Z"), "zz", cap));
        Assert.Equal(cap, cache.TotalBytes);
        Assert.False(cache.Contains("a", Time(T1)));
    }

    // --- Skips and errors ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AlreadyCached_RecycleBin_NoTime_AreNotRead()
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"));
        gateway.SearchXml = Hierarchy(
            Page("a", T1),
            Page("b", T1),
            Page("bin", T1, inRecycleBin: true),
            Page("untimed", null));
        gateway.PageText["bin"] = "x";
        gateway.PageText["untimed"] = "y";
        var cache = new PageTextCache(() => SearchSettings.Default);
        cache.Set("a", Time(T1), "cached", SearchSettings.Default.CacheMaxBytes);

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(["b"], gateway.Reads);
        Assert.Equal((4, 1, 1), (result.Pages, result.Read, result.Cached));
        Assert.True(cache.TryGet("a", Time(T1), out var kept));
        Assert.Equal("cached", kept);
    }

    [Fact]
    public async Task PageDeletedSinceTheListing_IsSkipped_FillGoesOn()
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"));
        gateway.SearchXml = Hierarchy(Page("gone", T1), Page("a", T1), Page("b", T1));

        var result = await Fill(gateway, new PageTextCache(() => SearchSettings.Default)).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Done, result.Outcome);
        Assert.Equal(["gone", "a", "b"], gateway.Reads);
        Assert.Equal(2, result.Cached);
    }

    [Theory]
    [InlineData(ErrorCode.ComBusy)]
    [InlineData(ErrorCode.Timeout)]
    public async Task OtherError_EndsTheFill(ErrorCode code)
    {
        var gateway = Notebook(("a", "alpha"), ("b", "beta"), ("c", "gamma"));
        gateway.Failures["b"] = new OneNoteException(code, "failed");
        var cache = new PageTextCache(() => SearchSettings.Default);

        var result = await Fill(gateway, cache).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Failed, result.Outcome);
        Assert.Equal(code, result.Error);
        Assert.Equal(["a", "b"], gateway.Reads);
        Assert.Equal(0, cache.Count); // the failed turn's reads are lost
    }

    [Fact]
    public async Task ListingFails_EndsTheFill_NoRead()
    {
        var gateway = Notebook(("a", "alpha"));
        gateway.ListingFailure = new OneNoteException(ErrorCode.ComUnavailable, "OneNote is not running.");

        var result = await Fill(gateway, new PageTextCache(() => SearchSettings.Default)).RunAsync(Ct);

        Assert.Equal(PageTextCacheFillOutcome.Failed, result.Outcome);
        Assert.Equal(ErrorCode.ComUnavailable, result.Error);
        Assert.Empty(gateway.Reads);
    }

    // --- The hosted service -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ConnectionRole.Answerer, true, "permissionForm")]
    [InlineData(ConnectionRole.None, false, "oneNoteNotRunning")]
    [InlineData(ConnectionRole.Asker, false, "oneNoteNotRunning")]
    [InlineData(ConnectionRole.None, true, null)]
    [InlineData(ConnectionRole.Asker, true, null)]
    public async Task Service_SkipsTheFormsProcessAndAClosedOneNote(ConnectionRole role, bool running, string? expected)
    {
        var probed = false;
        var service = Service(Notebook(), () => role, () => { probed = true; return running; }, TimeProvider.System, new CapturingLogger());

        Assert.Equal(expected, await service.SkipReasonAsync(Ct));
        Assert.Equal(role != ConnectionRole.Answerer, probed); // the form's process never even looks for OneNote
    }

    [Fact]
    public async Task Service_WaitsForTheClient_ThenGivesUp()
    {
        var calls = 0;
        ConnectionRole? Role() => ++calls < 3 ? null : ConnectionRole.None;
        Assert.Null(await Service(Notebook(), Role, () => true, TimeProvider.System, new CapturingLogger()).SkipReasonAsync(Ct));
        Assert.Equal(3, calls);

        Assert.Equal("noClient", await Service(Notebook(), () => null, () => true, new JumpingClock(), new CapturingLogger()).SkipReasonAsync(Ct));
    }

    [Fact]
    public async Task Service_LogsOneLineWhenTheFillEnds_AndOneWhenSkipped()
    {
        var logger = new CapturingLogger();
        var gateway = Notebook(("a", "alpha"), ("b", "beta"));
        await Service(gateway, () => ConnectionRole.None, () => true, TimeProvider.System, logger).RunOnceAsync(Ct);

        var line = Assert.Single(logger.Lines);
        Assert.StartsWith("search cache fill finished outcome=Done pages=2 read=2 cached=2 ms=", line, StringComparison.Ordinal);
        Assert.Matches(@" started=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z finished=\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z entries=", line);
        Assert.EndsWith("error=-", line, StringComparison.Ordinal);
        Assert.DoesNotContain("alpha", line, StringComparison.Ordinal);

        var skipped = new CapturingLogger();
        await Service(Notebook(), () => ConnectionRole.Answerer, () => true, TimeProvider.System, skipped).RunOnceAsync(Ct);
        Assert.Equal(["search cache fill skipped reason=permissionForm"], skipped.Lines);
    }

    [Fact]
    public async Task Result_CarriesStartAndFinishTimes_LogLineShowsThemInUtc()
    {
        var clock = new SteppingClock(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(-5)));
        var gateway = Notebook(("a", "alpha"));
        var fill = new PageTextCacheFill(gateway, new PageTextCache(() => SearchSettings.Default), ReadAccess.WithoutStoredGrants(gateway), new ToolActivity(), clock);

        var result = await fill.RunAsync(Ct);

        Assert.Equal(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero), result.StartedAt);
        Assert.True(result.FinishedAt > result.StartedAt);

        var logger = new CapturingLogger();
        await new PageTextCacheFillService(
            new PageTextCacheFill(gateway, new PageTextCache(() => SearchSettings.Default), ReadAccess.WithoutStoredGrants(gateway), new ToolActivity(), new SteppingClock(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero))),
            () => ConnectionRole.None,
            () => true,
            TimeProvider.System,
            logger).RunOnceAsync(Ct);
        Assert.Contains(" started=2026-12-09T15:00:00.000Z finished=2026-12-09T15:00:00.250Z ", Assert.Single(logger.Lines), StringComparison.Ordinal);
    }

    // --- Helpers ------------------------------------------------------------------------------------------------------

    private static PageTextCacheFill Fill(FillGateway gateway, PageTextCache cache, ToolActivity? activity = null) =>
        new(gateway, cache, ReadAccess.WithoutStoredGrants(gateway), activity ?? new ToolActivity(), TimeProvider.System);

    private static PageTextCacheFillService Service(FillGateway gateway, Func<ConnectionRole?> role, Func<bool> running, TimeProvider clock, CapturingLogger logger) =>
        new(Fill(gateway, new PageTextCache(() => SearchSettings.Default)), role, running, clock, logger);

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting");
            await Task.Delay(10, Ct);
        }
    }

    private static DateTimeOffset Time(string value) => System.Xml.XmlConvert.ToDateTimeOffset(value);

    private static FillGateway Notebook(params (string Id, string Text)[] pages)
    {
        var gateway = new FillGateway { SearchXml = Hierarchy([.. pages.Select(p => Page(p.Id, T1))]) };
        foreach (var page in pages)
        {
            gateway.PageText[page.Id] = page.Text;
        }

        return gateway;
    }

    private static string Page(string id, string? time, bool inRecycleBin = false) =>
        $"<one:Page ID=\"{id}\" name=\"Untitled\"{(time is null ? string.Empty : $" lastModifiedTime=\"{time}\"")}{(inRecycleBin ? " isInRecycleBin=\"true\"" : string.Empty)} isIndexed=\"false\"/>";

    private static string Hierarchy(params string[] pages) =>
        "<?xml version=\"1.0\"?>\n<one:Notebooks " + Ns + "><one:Notebook name=\"N\" ID=\"{n}\"><one:Section name=\"S\" ID=\"{s}\">"
        + string.Concat(pages) + "</one:Section></one:Notebook></one:Notebooks>";

    private static string PageXml(string body) =>
        "<?xml version=\"1.0\"?>\n<one:Page " + Ns + " ID=\"{p}\" name=\"Untitled\"><one:Title><one:OE><one:T><![CDATA[]]></one:T></one:OE></one:Title>"
        + "<one:Outline><one:OEChildren><one:OE><one:T><![CDATA[" + body + "]]></one:T></one:OE></one:OEChildren></one:Outline></one:Page>";

    /// <summary>A clock that starts at a fixed time; each read of the time after the first is 250 ms later.</summary>
    private sealed class SteppingClock(DateTimeOffset start) : TimeProvider
    {
        private int reads;

        public override DateTimeOffset GetUtcNow() => start.ToUniversalTime().AddMilliseconds(250 * Math.Min(reads++, 1));
    }

    /// <summary>A clock whose every timestamp is 30 s after the last, so the client wait gives up after two looks.</summary>
    private sealed class JumpingClock : TimeProvider
    {
        private long ticks;

        public override long GetTimestamp() => ticks += 30 * TimestampFrequency;
    }

    private sealed class CapturingLogger : ILogger<PageTextCacheFillService>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    /// <summary>
    /// Answers <c>FindPages</c> with <see cref="SearchXml"/> and each piBasic read with a page holding
    /// <see cref="PageText"/>[id], recording every call. An ID with no text is <see cref="ErrorCode.ObjectNotFound"/>. A read
    /// of a page passed to <see cref="Hold"/> waits until the test releases it.
    /// </summary>
    private sealed class FillGateway : IOneNoteGateway
    {
        private readonly Lock gate = new();
        private readonly Dictionary<string, TaskCompletionSource> holds = new(StringComparer.Ordinal);

        public string SearchXml { get; set; } = string.Empty;

        public OneNoteException? ListingFailure { get; set; }

        public Dictionary<string, string> PageText { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, OneNoteException> Failures { get; } = new(StringComparer.Ordinal);

        public List<string> Reads { get; } = [];

        public List<string> Calls { get; } = [];

        /// <summary>The page IDs of each batch read (#333), in order.</summary>
        public List<List<string>> Turns { get; } = [];

        public List<TimeSpan> Budgets { get; } = [];

        /// <summary>When set, a batch read returns after this many pages, as a real one does once its budget is spent.</summary>
        public int? ReadsPerTurn { get; set; }

        /// <summary>Runs after each read is recorded, before it returns.</summary>
        public Action<string>? OnRead { get; set; }

        public TaskCompletionSource Hold(string pageId)
        {
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            holds[pageId] = held;
            return held;
        }

        public Task<string> FindPagesAsync(string startNodeId, string query, bool includeUnindexed, CancellationToken ct)
        {
            Assert.True(includeUnindexed);
            Assert.Equal(string.Empty, startNodeId);
            lock (gate)
            {
                Calls.Add("FindPages");
            }

            return Task.FromResult(SearchXml);
        }

        public async Task<IReadOnlyList<PageContentRead>> GetPageContentsAsync(IReadOnlyList<string> pageIds, PageInfo pageInfo, TimeSpan budget, CancellationToken ct)
        {
            lock (gate)
            {
                Turns.Add([.. pageIds]);
                Budgets.Add(budget);
            }

            var reads = new List<PageContentRead>();
            foreach (var pageId in pageIds.Take(ReadsPerTurn ?? int.MaxValue))
            {
                try
                {
                    reads.Add(new PageContentRead(pageId, await GetPageContentAsync(pageId, pageInfo, ct).ConfigureAwait(false)));
                }
                catch (OneNoteException ex) when (ex.Code == ErrorCode.ObjectNotFound)
                {
                    reads.Add(new PageContentRead(pageId, null));
                }
            }

            return reads;
        }

        public async Task<string> GetPageContentAsync(string pageId, PageInfo pageInfo, CancellationToken ct)
        {
            Assert.Equal(PageInfo.Basic, pageInfo);
            TaskCompletionSource? held;
            lock (gate)
            {
                Calls.Add("GetPageContent");
                Reads.Add(pageId);
                holds.Remove(pageId, out held);
            }

            if (held is not null)
            {
                await held.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            OnRead?.Invoke(pageId);

            if (Failures.TryGetValue(pageId, out var failure))
            {
                throw failure;
            }

            return PageText.TryGetValue(pageId, out var text)
                ? PageXml(text)
                : throw new OneNoteException(ErrorCode.ObjectNotFound, "GetPageContent failed: hrObjectDoesNotExist (0x80042014).", unchecked((int)0x80042014));
        }

        public Task<string> FindMetaAsync(string startNodeId, string name, bool includeUnindexed, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>At pages scope the listing (#333), <see cref="SearchXml"/>; otherwise the scope's sections (AD-21): none protected.</summary>
        public Task<string> GetHierarchyAsync(string startNodeId, HierarchyScope scope, CancellationToken ct)
        {
            lock (gate)
            {
                Calls.Add($"GetHierarchy:{scope}");
            }

            if (scope == HierarchyScope.Pages)
            {
                Assert.Equal(string.Empty, startNodeId);
                return ListingFailure is { } failure ? Task.FromException<string>(failure) : Task.FromResult(SearchXml);
            }

            return Task.FromResult("<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\" />");
        }

        public Task<string> GetHierarchyParentAsync(string objectId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetBinaryPageContentAsync(string pageId, string callbackId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetWebHyperlinkToObjectAsync(string hierarchyId, string pageContentObjectId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> GetSpecialLocationAsync(SpecialLocation location, CancellationToken ct) => throw new NotSupportedException();

        public Task NavigateToAsync(string hierarchyId, string objectId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNewPageAsync(string sectionId, NewPageStyle style, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateSectionAsync(string parentId, string sectionFileName, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateSectionGroupAsync(string parentId, string groupName, CancellationToken ct) => throw new NotSupportedException();

        public Task<string> CreateNotebookAsync(string folderPath, CancellationToken ct) => throw new NotSupportedException();

        public Task<ColourSwitchOutcome> UpdatePageContentAsync(string pageXml, string expectedLastModified, CancellationToken ct) => throw new NotSupportedException();

        public Task DeletePageContentAsync(string pageId, string objectId, string expectedLastModified, CancellationToken ct) => throw new NotSupportedException();

        public Task UpdateHierarchyAsync(string changesXml, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteHierarchyAsync(string objectId, string expectedLastModified, bool permanent, CancellationToken ct) => throw new NotSupportedException();

        public Task WaitForAbandonedWritesAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
