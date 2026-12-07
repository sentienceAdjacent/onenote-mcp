using Microsoft.Extensions.Logging.Abstractions;
using OneNoteMcp.Core;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Updates;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>#279: the update notice on tool results. A call never waits on the check, and the notice goes on successes only.</summary>
public sealed class UpdateNoticeToolRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ReadUseCase : IUseCase
    {
        public OperationClass Class => OperationClass.Read;
    }

    private static ToolRunner Runner(UpdateCheck check) =>
        new(NullLogger<ToolRunner>.Instance, new ResultDelivery(ResultStore.WithDefaults(), EnvelopeMeasure.Instance), connection: null, updates: check);

    private static Task<ModelContextProtocol.Protocol.CallToolResult> Ok(ToolRunner runner) =>
        runner.RunAsync("t", new ReadUseCase(), (ctx, _) => Task.FromResult(ToolSuccess.WithXml("<x/>", new ToolMeta(ctx.CorrelationId))), Ct);

    private static IReadOnlyList<string> WarningCodes(ModelContextProtocol.Protocol.CallToolResult result)
    {
        var envelope = result.StructuredContent!.Value;
        return envelope.TryGetProperty("warnings", out var warnings)
            ? [.. warnings.EnumerateArray().Select(w => w.GetProperty("code").GetString()!)]
            : [];
    }

    [Fact]
    public async Task NewerRelease_TwoSuccessesTheSameDay_OnlyTheFirstCarriesTheNotice()
    {
        var check = new UpdateCheck("0.13.0-rc.1", plugin: false, () => true, new UpdateCheckTests.FakeSource(new ReleaseInfo("v0.14.0-rc.1", true, false)), new FakeClock());
        await check.CheckAsync(Ct);
        var runner = Runner(check);

        var first = await Ok(runner);
        var second = await Ok(runner);

        Assert.Equal([ToolWarnings.UpdateAvailable], WarningCodes(first));
        Assert.Empty(WarningCodes(second));
    }

    [Fact]
    public async Task AnError_NeverCarriesTheNotice_AndLeavesItForTheNextSuccess()
    {
        var check = new UpdateCheck("0.13.0-rc.1", plugin: false, () => true, new UpdateCheckTests.FakeSource(new ReleaseInfo("v0.14.0-rc.1", true, false)), new FakeClock());
        await check.CheckAsync(Ct);
        var runner = Runner(check);

        var failed = await runner.RunAsync("t", new ReadUseCase(), (_, _) => throw new OneNoteException(ErrorCode.ObjectNotFound, "gone"), Ct);
        var ok = await Ok(runner);

        Assert.True(failed.IsError);
        Assert.DoesNotContain(ToolWarnings.UpdateAvailable, failed.StructuredContent!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Equal([ToolWarnings.UpdateAvailable], WarningCodes(ok));
    }

    [Theory]
    [InlineData(Core.Access.FormRoute.GetPermissionRequest)]
    [InlineData(Core.Access.FormRoute.AnswerPermission)]
    public async Task ThePermissionFormsAppOnlyTools_NeverCarryTheNotice_ItWaitsForTheNextSuccess(string appOnlyTool)
    {
        var check = new UpdateCheck("0.13.0-rc.1", plugin: false, () => true, new UpdateCheckTests.FakeSource(new ReleaseInfo("v0.14.0-rc.1", true, false)), new FakeClock());
        await check.CheckAsync(Ct);
        var runner = Runner(check);

        var formCall = await runner.RunAsync(appOnlyTool, new ReadUseCase(), (ctx, _) => Task.FromResult(ToolSuccess.WithXml("<x/>", new ToolMeta(ctx.CorrelationId))), Ct);
        var next = await Ok(runner);

        Assert.Empty(WarningCodes(formCall));
        Assert.Equal([ToolWarnings.UpdateAvailable], WarningCodes(next));
    }

    [Fact]
    public async Task ASourceThatNeverAnswers_LeavesToolCallsFast()
    {
        var check = new UpdateCheck("0.13.0-rc.1", plugin: false, () => true, UpdateCheckTests.FakeSource.Hanging(), TimeProvider.System);
        var pending = check.CheckAsync(Ct); // runs to its 10 s timeout in the background
        var runner = Runner(check);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var result = await Ok(runner);

        stopwatch.Stop();
        Assert.False(result.IsError);
        Assert.Empty(WarningCodes(result));
        Assert.False(pending.IsCompleted);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
    }
}
