using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>read_result</c>: the server-only tool that reads parts of an oversized result (AD-20). It never calls COM. Thin
/// (AD-5): the policy is in <see cref="ReadResultUseCase"/>.
/// </summary>
[McpServerToolType]
public sealed class ReadResultTool(ToolRunner runner, ReadResultUseCase useCase)
{
    public const string Name = "read_result";

    [McpServerTool(
        Name = Name,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Read-only. "
        + "Reads a result too large to return whole (one that came back with meta.result and an index instead of the body). "
        + "Give resultId and exactly one of: ref (an element's objectID or ID; / for the whole), run [firstRef, lastRef] for siblings together, expand with a ref (that element's index, page from 0), or a ref with offset and optional length (characters of that element). "
        + "A part too big comes back as its index. "
        + "A Markdown result is indexed by line (/0, /1, …). "
        + "Results expire 30 minutes after their last read by default (ResultExpired: repeat the original call). "
        + "It never calls OneNote.")]
    public Task<CallToolResult> ReadResult(
        [Description("The resultId from meta.result.")] string resultId,
        [Description("An element's ref from an index, or / for the whole result. Alone: read that element. With offset: read part of its text.")] string @ref = "",
        [Description("[firstRef, lastRef]: two sibling refs from an index's run entry, read together.")] string[]? run = null,
        [Description("A ref whose index to return: its child elements.")] string expand = "",
        [Description("The index page, from 0, with expand (or a run returned as an index). Defaults to 0.")] int? page = null,
        [Description("With ref: the first character to read, from 0, counted in that element's span (markup included).")] int? offset = null,
        [Description("With offset: how many characters to read. Defaults to, and is capped at, as many as fit.")] int? length = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, resultId ?? string.Empty, @ref, run, expand, page, offset, length, ct),
            cancellationToken);
}
