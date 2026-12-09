using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.LargeResults;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server;

/// <summary>
/// Runs one tool call: creates the correlationId, runs the use case, hands an oversized result to the result store
/// (AD-20), turns every outcome into the AD-9 envelope and never throws. Logs one stderr line per call with the
/// correlationId, tool, code, HRESULT and duration, the result store's IDs and sizes, and the search page-text cache's
/// counts and sizes, never XML or page content (AD-13). A call whose arguments don't fit its tool's input schema never
/// gets here: the call-tool filter refuses it through <see cref="Refuse"/> before the SDK binds it (story 2.14, AD-9).
/// </summary>
public sealed partial class ToolRunner
{
    private readonly ILogger<ToolRunner> logger;
    private readonly ResultDelivery delivery;
    private readonly Core.Access.FormConnection? connection;
    private readonly Core.Updates.UpdateCheck? updates;
    private readonly ToolActivity? activity;

    /// <param name="logger">The stderr log.</param>
    /// <param name="delivery">The result store and sizing (AD-20).</param>
    /// <param name="connection">
    /// This process's form-route role (AD-6): on an asker, every <c>userAction</c> that names the grant command points to
    /// the in-chat permission form instead (<see cref="Core.Access.FormRouteWords"/>).
    /// </param>
    /// <param name="updates">
    /// The update notice (#279, AD-22): a successful result takes its `updateAvailable` warning, if one is due. Memory only;
    /// a call never waits on the check. Null adds none.
    /// </param>
    /// <param name="activity">
    /// Marks each call as running while its use case runs, so the background search-cache fill yields to it (#317). Null marks none.
    /// </param>
    public ToolRunner(ILogger<ToolRunner> logger, ResultDelivery delivery, Core.Access.FormConnection? connection = null, Core.Updates.UpdateCheck? updates = null, ToolActivity? activity = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(delivery);
        this.logger = logger;
        this.delivery = delivery;
        this.connection = connection;
        this.updates = updates;
        this.activity = activity;
    }

    private bool Asker => connection?.Role == Core.Access.ConnectionRole.Asker;

    /// <summary>
    /// #279 (AD-22): the permission form's app-only tools never carry the update notice; the model doesn't see their results,
    /// so a pending notice stays for the next eligible success.
    /// </summary>
    internal static bool TakesUpdateNotice(string tool) =>
        tool is not (Core.Access.FormRoute.GetPermissionRequest or Core.Access.FormRoute.AnswerPermission);

    /// <summary>A runner with its own result store on the default settings, for tests and tools built by hand.</summary>
    public ToolRunner(ILogger<ToolRunner> logger)
        : this(logger, new ResultDelivery(ResultStore.WithDefaults(), EnvelopeMeasure.Instance))
    {
    }

    public async Task<CallToolResult> RunAsync(
        string tool,
        IUseCase useCase,
        Func<ToolCallContext, CancellationToken, Task<ToolSuccess>> run,
        CancellationToken cancellationToken,
        Core.Access.IGrantPrompt? prompt = null)
    {
        ArgumentNullException.ThrowIfNull(useCase);
        ArgumentNullException.ThrowIfNull(run);

        // results{} is read once per call (AD-10), so the store, the sizing and the oversize check agree.
        var settings = delivery.Store.Settings;
        var context = new ToolCallContext(Guid.NewGuid().ToString("N"), settings, prompt);
        var stopwatch = Stopwatch.StartNew();
        ToolEnvelope envelope;
        Exception? failure = null;
        StoredEvent? stored = null;
        IReadOnlyList<StoredEvent> moved = [];
        PageTextCacheUse? searchCache = null;
        try
        {
            ToolSuccess success;
            using (activity?.Enter())
            {
                success = await run(context, cancellationToken).ConfigureAwait(false);
            }

            if (Asker && success.Warnings.Any(w => w.UserAction is not null))
            {
                success = success with { Warnings = [.. success.Warnings.Select(w => w with { UserAction = Core.Access.FormRouteWords.ForAsker(w.UserAction) })] };
            }

            // #279: the update notice goes on a success only, after the asker rewrite (it names no grant command).
            if (TakesUpdateNotice(tool) && updates?.TakeNotice() is { } notice)
            {
                success = success with { Warnings = [.. success.Warnings, notice] };
            }

            searchCache = success.SearchCache;
            var outcome = delivery.Deliver(success, settings);
            stored = outcome.Stored;
            moved = outcome.MovedLists;
            envelope = ToolEnvelope.Success(outcome.Success);
        }
        catch (OneNoteException ex)
        {
            failure = ex;
            envelope = Failure(ex, useCase.Class, context);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // The client cancelled this call (AD-9).
            failure = ex;
            envelope = Failure(new OneNoteException(ErrorCode.Cancelled, "The call was cancelled.", innerException: ex), useCase.Class, context);
        }
        catch (OperationCanceledException ex)
        {
            // A cancellation the client didn't ask for is unexpected: Internal, with the exception logged.
            failure = ex;
            envelope = Failure(new OneNoteException(ErrorCode.Internal, "The call was cancelled.", innerException: ex), useCase.Class, context);
        }
#pragma warning disable CA1031 // Tools never throw (AD-9): anything unexpected becomes Internal.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            failure = ex;
            envelope = Failure(new OneNoteException(ErrorCode.Internal, $"Unexpected {ex.GetType().Name}.", innerException: ex), useCase.Class, context);
        }

        stopwatch.Stop();
        LogCall(
            logger,
            context.CorrelationId,
            tool,
            envelope.Error is { } e ? e.Code.ToString() : "ok",
            envelope.Error?.HResult ?? "-",
            stopwatch.ElapsedMilliseconds);
        if (envelope.Error?.Code == ErrorCode.Internal && failure is not null)
        {
            // Unmapped failures keep their exception in the log so a reported correlationId can be traced.
            LogInternal(logger, context.CorrelationId, tool, failure);
        }

        if (searchCache is { } c)
        {
            LogSearchCache(logger, context.CorrelationId, tool, c.Hits, c.Misses, c.Evicted, c.Entries, c.Bytes);
        }

        // A list moved out of the header (D188) was stored before the main result, so it is logged first, the same way.
        foreach (var list in moved)
        {
            LogStoredEvent(context.CorrelationId, tool, list);
        }

        if (stored is not null)
        {
            LogStoredEvent(context.CorrelationId, tool, stored);
        }

        var result = ToResult(envelope);
        var textChars = ((TextContentBlock)result.Content[0]).Text.Length;
        var inlineMax = settings.InlineMaxChars;
        if (textChars > inlineMax)
        {
            // AD-20 moves meta.filtered and then meta.withheld out of the header; a header still over the threshold after both
            // (warnings or other meta) is only logged (spine Deferred row "A header line over the inline threshold").
            LogOversize(logger, context.CorrelationId, tool, textChars, inlineMax);
        }

        return result;
    }

    private void LogStoredEvent(string correlationId, string tool, StoredEvent stored)
    {
        LogStored(logger, correlationId, tool, stored.ResultId, stored.TotalChars, stored.Change.TotalBytes);
        foreach (var evicted in stored.Change.Evicted)
        {
            LogEvicted(logger, evicted, stored.Change.TotalBytes);
        }
    }

    /// <summary>structuredContent with the full envelope, plus the AD-9 text block.</summary>
    public static CallToolResult ToResult(ToolEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var element = JsonSerializer.SerializeToElement(envelope, EnvelopeJson.Options);
        return new CallToolResult
        {
            StructuredContent = element,
            Content = [new TextContentBlock { Text = TextBlock(envelope, element) }],
            IsError = !envelope.Ok,
        };
    }

    /// <summary>
    /// AD-9's text content block. A success with a body (<c>xml</c>, <c>markdown</c> or <c>meta.binary</c>) is the compact JSON of the
    /// envelope without the body, a <c>\n</c>, then the body unchanged. Anything else is the whole envelope JSON.
    /// </summary>
    public static string TextBlock(ToolEnvelope envelope) =>
        TextBlock(envelope, JsonSerializer.SerializeToElement(envelope, EnvelopeJson.Options));

    /// <summary>The length of <see cref="TextBlock(ToolEnvelope)"/>, without building the body into a string.</summary>
    public static int TextBlockLength(ToolEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return Body(envelope) is { } body
            ? JsonSerializer.Serialize(Header(envelope), EnvelopeJson.Options).Length + 1 + body.Length
            : JsonSerializer.Serialize(envelope, EnvelopeJson.Options).Length;
    }

    private static string TextBlock(ToolEnvelope envelope, JsonElement whole) =>
        Body(envelope) is { } body
            ? JsonSerializer.Serialize(Header(envelope), EnvelopeJson.Options) + "\n" + body
            : whole.GetRawText();

    private static string? Body(ToolEnvelope envelope) => envelope.Ok ? envelope.Xml ?? envelope.Markdown ?? envelope.Meta.Binary : null;

    /// <summary>The envelope without its body: everything else, <c>meta.basis</c>, <c>meta.result</c> and <c>warnings</c> included, stays.</summary>
    private static ToolEnvelope Header(ToolEnvelope envelope) => new()
    {
        Ok = envelope.Ok,
        Error = envelope.Error,
        Index = envelope.Index,
        Meta = envelope.Meta with { Binary = null },
        Warnings = envelope.Warnings,
    };

    /// <summary>
    /// Story 2.14 (AD-9): a call refused before anything ran, such as one whose arguments don't fit the tool's input
    /// schema. The failure envelope gets a fresh correlationId and the error's own <c>retryable</c>; the call is logged as
    /// one call line with the code, never the error's message (it names the caller's arguments, AD-13). No use case, so
    /// no gateway call, grant prompt or write lock.
    /// </summary>
    public CallToolResult Refuse(string tool, OneNoteException error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var correlationId = Guid.NewGuid().ToString("N");
        var envelope = ToolEnvelope.Failure(ToolErrors.From(error, OperationClass.Read), new ToolMeta(correlationId));
        LogCall(logger, correlationId, tool, error.Code.ToString(), envelope.Error?.HResult ?? "-", 0);
        return ToResult(envelope);
    }

    private ToolEnvelope Failure(OneNoteException ex, OperationClass operationClass, ToolCallContext context)
    {
        var error = ToolErrors.From(ex, operationClass);
        if (Asker)
        {
            error = error with { UserAction = Core.Access.FormRouteWords.ForAsker(error.UserAction)! };
        }

        return ToolEnvelope.Failure(error, new ToolMeta(context.CorrelationId));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "tool call correlationId={CorrelationId} tool={Tool} result={Result} hresult={HResult} ms={ElapsedMs}")]
    private static partial void LogCall(ILogger logger, string correlationId, string tool, string result, string hresult, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "tool call failed with an unmapped error correlationId={CorrelationId} tool={Tool}")]
    private static partial void LogInternal(ILogger logger, string correlationId, string tool, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "result stored correlationId={CorrelationId} tool={Tool} resultId={ResultId} totalChars={TotalChars} storeBytes={StoreBytes}")]
    private static partial void LogStored(ILogger logger, string correlationId, string tool, string resultId, int totalChars, long storeBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "result evicted resultId={ResultId} storeBytes={StoreBytes}")]
    private static partial void LogEvicted(ILogger logger, string resultId, long storeBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "search page-text cache correlationId={CorrelationId} tool={Tool} hits={Hits} misses={Misses} evicted={Evicted} entries={Entries} cacheBytes={CacheBytes}")]
    private static partial void LogSearchCache(ILogger logger, string correlationId, string tool, int hits, int misses, int evicted, int entries, long cacheBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "text block over the inline threshold correlationId={CorrelationId} tool={Tool} chars={Chars} inlineMaxChars={InlineMaxChars}")]
    private static partial void LogOversize(ILogger logger, string correlationId, string tool, int chars, int inlineMaxChars);
}

/// <summary>The server's <see cref="ITextBlockMeasure"/>: sizes are those of <see cref="ToolRunner.ToResult"/>'s output.</summary>
public sealed class EnvelopeMeasure : ITextBlockMeasure
{
    public static EnvelopeMeasure Instance { get; } = new();

    public int TextBlock(ToolSuccess success) => ToolRunner.TextBlockLength(ToolEnvelope.Success(success));

    public int Json<T>(T value) => JsonSerializer.Serialize(value, EnvelopeJson.Options).Length;
}
