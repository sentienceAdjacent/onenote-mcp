using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Updates;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>#279's I/O matrix for the update check, with a fake releases source and a hand-moved clock: no network call.</summary>
public sealed class UpdateCheckTests
{
    private const string Running = "0.13.0-rc.1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class FakeSource : IReleaseSource
    {
        private readonly Func<CancellationToken, Task<IReadOnlyList<ReleaseInfo>>> answer;

        public FakeSource(params ReleaseInfo[] releases)
            : this(_ => Task.FromResult<IReadOnlyList<ReleaseInfo>>(releases))
        {
        }

        public FakeSource(Func<CancellationToken, Task<IReadOnlyList<ReleaseInfo>>> answer) => this.answer = answer;

        public int Calls { get; private set; }

        public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return answer(cancellationToken);
        }

        /// <summary>A source that never answers and ignores its token.</summary>
        public static FakeSource Hanging() => new(_ => new TaskCompletionSource<IReadOnlyList<ReleaseInfo>>().Task);
    }

    private static ReleaseInfo Rc(string tag) => new(tag, Prerelease: true, Draft: false);

    private static ReleaseInfo Stable(string tag) => new(tag, Prerelease: false, Draft: false);

    private static UpdateCheck Check(IReleaseSource source, string running = Running, bool plugin = false, Func<bool>? enabled = null, TimeProvider? clock = null, TimeSpan? timeout = null) =>
        new(running, plugin, enabled ?? (() => true), source, clock ?? new FakeClock(), timeout);

    [Fact]
    public async Task NewerRelease_FirstNoticeOnly_ThenAgainAfter24Hours()
    {
        var clock = new FakeClock();
        var check = Check(new FakeSource(Rc("v0.14.0-rc.1"), Rc("v0.13.0-rc.1")), clock: clock);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.NewerFound, outcome.Result);
        Assert.Equal("v0.14.0-rc.1", outcome.Tag);
        var notice = check.TakeNotice();
        Assert.NotNull(notice);
        Assert.Equal(ToolWarnings.UpdateAvailable, notice.Code);
        Assert.Contains("v0.14.0-rc.1", notice.Message, StringComparison.Ordinal);
        Assert.Contains(Running, notice.Message, StringComparison.Ordinal);

        clock.Advance(TimeSpan.FromHours(23));
        Assert.Null(check.TakeNotice());

        clock.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(check.TakeNotice());
        Assert.Null(check.TakeNotice());
    }

    [Theory]
    [InlineData("v0.12.0-rc.1")]
    [InlineData("v0.13.0-rc.1")]
    [InlineData("0.13.0-beta.9")]
    public async Task SameOrOlder_NoNotice(string newest)
    {
        var check = Check(new FakeSource(Rc(newest)));

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.UpToDate, outcome.Result);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task StableAboveItsOwnRc_IsNewer()
    {
        var check = Check(new FakeSource(Stable("v0.13.0")));

        Assert.Equal(UpdateCheckResult.NewerFound, (await check.CheckAsync(Ct)).Result);
        Assert.NotNull(check.TakeNotice());
    }

    [Fact]
    public async Task From1_0_Prereleases_AreIgnored()
    {
        var check = Check(new FakeSource(Rc("v1.1.0-rc.1"), Stable("v1.0.0"), new ReleaseInfo("v1.2.0-rc.1", Prerelease: false, Draft: false)), running: "1.0.0");

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.UpToDate, outcome.Result);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task From1_0_AStableRelease_Counts()
    {
        var check = Check(new FakeSource(Rc("v1.2.0-rc.1"), Stable("v1.1.0")), running: "1.0.0");

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.NewerFound, outcome.Result);
        Assert.Equal("v1.1.0", outcome.Tag);
    }

    [Fact]
    public async Task DraftsAndBadTags_AreSkipped()
    {
        var check = Check(new FakeSource(
            new ReleaseInfo("v0.99.0", Prerelease: false, Draft: true),
            Stable("latest"),
            Stable("v0.20"),
            Stable("v0.20.0+build"),
            Rc("v0.12.0-rc.1")));

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.UpToDate, outcome.Result);
        Assert.Equal("v0.12.0-rc.1", outcome.Tag);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task SettingOff_TheSourceIsNeverCalled_AndNoNotice()
    {
        var source = new FakeSource(Rc("v0.14.0-rc.1"));
        var check = Check(source, enabled: () => false);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.Disabled, outcome.Result);
        Assert.Equal(0, source.Calls);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task SettingTurnedOff_DropsANoticeFoundEarlier()
    {
        var on = true;
        var source = new FakeSource(Rc("v0.14.0-rc.1"));
        var check = Check(source, enabled: () => on);
        await check.CheckAsync(Ct);

        on = false;
        await check.CheckAsync(Ct);

        Assert.Equal(1, source.Calls);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task TakeNotice_NeverReadsTheSetting_ItIsReadAtEachCheckOnly()
    {
        var reads = 0;
        var on = true;
        var check = Check(new FakeSource(Rc("v0.14.0-rc.1")), enabled: () => { reads++; return on; });
        await check.CheckAsync(Ct);
        Assert.Equal(1, reads);

        // Turned off after the check: the notice found still shows once, until the next check drops it.
        on = false;
        Assert.NotNull(check.TakeNotice());
        Assert.Null(check.TakeNotice());
        Assert.Equal(1, reads);

        await check.CheckAsync(Ct);
        Assert.Equal(2, reads);
        Assert.Null(check.TakeNotice());
    }

    [Theory]
    [InlineData("0.13.0-rc.1")]
    [InlineData("0.14.0")]
    [InlineData("1.0.0-rc.1")]
    public async Task Plugin_BelowOne_IgnoresPrereleases_TheCatalogNeverOffersThem(string running)
    {
        // #338: the catalog pins stable releases only, so under the plugin an rc is an update /plugin marketplace update can't get.
        var check = Check(new FakeSource(Rc("v1.0.0-rc.9"), new ReleaseInfo("v1.0.0-rc.10", Prerelease: false, Draft: false)), running: running, plugin: true);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.UpToDate, outcome.Result);
        Assert.Null(outcome.Tag);
        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public async Task Plugin_BelowOne_SeesTheNewestStableRelease_NotALaterRc()
    {
        var check = Check(new FakeSource(Rc("v1.1.0-rc.1"), Stable("v1.0.0"), Rc("v0.14.0-rc.5")), running: "0.14.0-rc.5", plugin: true);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.NewerFound, outcome.Result);
        Assert.Equal("v1.0.0", outcome.Tag);
    }

    [Fact]
    public async Task NotPlugin_BelowOne_StillSeesARc()
    {
        var check = Check(new FakeSource(Rc("v0.14.0-rc.1")), running: Running, plugin: false);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.NewerFound, outcome.Result);
        Assert.Equal("v0.14.0-rc.1", outcome.Tag);
    }

    [Fact]
    public async Task Running1_0_0Rc_StillSeesALaterRc()
    {
        var check = Check(new FakeSource(Rc("v1.0.0-rc.2")), running: "1.0.0-rc.1");

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.NewerFound, outcome.Result);
        Assert.Equal("v1.0.0-rc.2", outcome.Tag);
    }

    [Fact]
    public async Task SourceThrows_FailsWithItsReason_OneCallNoRetry()
    {
        var source = new FakeSource(_ => throw new HttpRequestException("network down"));
        var check = Check(source);

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.Failed, outcome.Result);
        Assert.Equal(nameof(HttpRequestException), outcome.Reason);
        Assert.Equal(1, source.Calls);
        Assert.Null(check.TakeNotice());
    }

    [Theory]
    [InlineData("HTTP 403")]
    [InlineData("HTTP 429")]
    [InlineData("HTTP 503")]
    public async Task SourceStatusFailure_IsReportedWithTheStatus(string reason)
    {
        var check = Check(new FakeSource(_ => throw new ReleaseSourceException(reason)));

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.Failed, outcome.Result);
        Assert.Equal(reason, outcome.Reason);
    }

    [Fact]
    public async Task SourceNeverAnswers_TheCheckEndsAtItsTimeout()
    {
        var check = Check(FakeSource.Hanging(), clock: TimeProvider.System, timeout: TimeSpan.FromMilliseconds(200));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var outcome = await check.CheckAsync(Ct);

        Assert.Equal(UpdateCheckResult.Failed, outcome.Result);
        Assert.Equal("timed out", outcome.Reason);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public void DefaultTimeout_Is10Seconds() => Assert.Equal(TimeSpan.FromSeconds(10), UpdateCheck.DefaultTimeout);

    [Fact]
    public async Task Plugin_NamesTheMarketplaceUpdateCommand()
    {
        var check = Check(new FakeSource(Stable("v0.14.0")), plugin: true);
        await check.CheckAsync(Ct);

        var notice = check.TakeNotice();

        Assert.NotNull(notice);
        Assert.Contains("/plugin marketplace update sentienceadjacent", notice.UserAction, StringComparison.Ordinal);
        Assert.Contains("within a few minutes", notice.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("up to a day", notice.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", notice.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherClients_GetTheReleasePage()
    {
        var check = Check(new FakeSource(Rc("v0.14.0-rc.1")));
        await check.CheckAsync(Ct);

        var notice = check.TakeNotice();

        Assert.NotNull(notice);
        Assert.Contains("https://github.com/sentienceAdjacent/onenote-mcp/releases/tag/v0.14.0-rc.1", notice.UserAction, StringComparison.Ordinal);
        Assert.DoesNotContain("/plugin", notice.UserAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewerGone_AtTheNextCheck_NoNotice()
    {
        var releases = new List<ReleaseInfo> { Rc("v0.14.0-rc.1") };
        var check = Check(new FakeSource(_ => Task.FromResult<IReadOnlyList<ReleaseInfo>>([.. releases])));
        await check.CheckAsync(Ct);

        releases.Clear();
        releases.Add(Rc("v0.13.0-rc.1"));
        await check.CheckAsync(Ct);

        Assert.Null(check.TakeNotice());
    }

    [Fact]
    public void NoCheckYet_NoNotice() => Assert.Null(Check(new FakeSource()).TakeNotice());

    [Theory]
    [InlineData("0.13.0", "0.13.0-rc.1", 1)]
    [InlineData("0.13.0-rc.2", "0.13.0-rc.1", 1)]
    [InlineData("0.13.0-rc.10", "0.13.0-rc.9", 1)]
    [InlineData("0.13.0-rc", "0.13.0-rc.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-beta", "1.0.0-alpha", 1)]
    [InlineData("v1.0.0", "1.0.0", 0)]
    [InlineData("0.14.0-rc.1", "0.13.9", 1)]
    [InlineData("2.0.0", "10.0.0", -1)]
    [InlineData("1.0.0-rc.0", "1.0.0-rc.1", -1)]
    [InlineData("1.0.0-0a", "1.0.0-1", 1)]
    public void ReleaseVersion_FollowsSemverPrecedence(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(ReleaseVersion.Parse(a).CompareTo(ReleaseVersion.Parse(b))));

    [Theory]
    [InlineData("latest")]
    [InlineData("")]
    [InlineData("v1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-rc..1")]
    [InlineData("1.2.3+build")]
    [InlineData("-1.2.3")]
    [InlineData("1.x.3")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("1.2.3-rc.01")]
    [InlineData("1.2.3-00")]
    public void ReleaseVersion_RejectsWhatIsntAVersion(string text) => Assert.False(ReleaseVersion.TryParse(text, out _));

    [Fact]
    public void GitHubReleases_Parse_KeepsTagAndFlags_SkipsEntriesWithoutATag()
    {
        const string Json = """
            [
              {"tag_name": "v0.14.0-rc.1", "prerelease": true, "draft": false, "body": "notes"},
              {"tag_name": "v0.13.0", "draft": true},
              {"name": "no tag"},
              {"tag_name": 5},
              "junk"
            ]
            """;

        var releases = GitHubReleases.Parse(Json);

        Assert.Equal([new ReleaseInfo("v0.14.0-rc.1", true, false), new ReleaseInfo("v0.13.0", false, true)], releases);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"message": "Not Found"}""")]
    public void GitHubReleases_Parse_RefusesWhatIsntAList(string json) =>
        Assert.Throws<ReleaseSourceException>(() => GitHubReleases.Parse(json));

    [Fact]
    public async Task TakeNotice_IsThreadSafe_OneNoticeAmongManyCallers()
    {
        var check = Check(new FakeSource(Rc("v0.14.0-rc.1")));
        await check.CheckAsync(Ct);

        var notices = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(check.TakeNotice, Ct)));

        Assert.Single(notices, n => n is not null);
    }
}
