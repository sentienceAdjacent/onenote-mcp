using System.Globalization;
using System.Runtime.Versioning;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Core.UseCases;

/// <summary>
/// <c>update_page_elements</c> (#295): edits elements of a page by <c>objectID</c> through the write pipeline (AD-7) as an
/// <see cref="UpdatePageElementsWrite"/>, checked against the targets' basis hashes (AD-17). The result has no XML:
/// <c>meta.basis</c> holds only what the write changed or created (and their ancestors), plus <c>meta.newObjectIds</c> and
/// <c>meta.replacedObjectIds</c>, all from the read-back. AD-11's redraw bounce runs after the pipeline, as for
/// <see cref="UpdatePageContentUseCase"/>.
/// </summary>
/// <param name="bounce">AD-11's redraw bounce; one on <paramref name="services"/>' gateway when null.</param>
[SupportedOSPlatform("windows")]
public sealed class UpdatePageElementsUseCase(PageWriteServices services, WritePipeline pipeline, RedrawBounce? bounce = null) : IUseCase
{
    public OperationClass Class => OperationClass.PageWrite;

    public async Task<ToolSuccess> ExecuteAsync(
        ToolCallContext context,
        string pageId,
        IReadOnlyList<ElementEdit>? edits,
        PageWriteBasis? basis,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(services);

        var write = new UpdatePageElementsWrite(services, context.CorrelationId, pageId ?? string.Empty, edits, basis, services.ReadAccess.Now());
        var result = await pipeline.RunAsync(context, write, ct).ConfigureAwait(false);

        IReadOnlyList<ToolWarning> redraw = [];
        if (write.ColourSwitch.HasFlag(ColourSwitchOutcome.SwitchDone))
        {
            redraw = await (bounce ?? new RedrawBounce(services.Gateway)).RunAsync(pageId ?? string.Empty, write.SectionId, write.NamesPageIds, ct).ConfigureAwait(false);
        }

        return new ToolSuccess(
            null,
            new ToolMeta(
                context.CorrelationId,
                Basis: result.Basis,
                JournalEntryId: write.JournalEntryId?.ToString("D", CultureInfo.InvariantCulture),
                NewObjectIds: write.NewObjectIds,
                ReplacedObjectIds: write.ReplacedObjectIds),
            redraw.Count == 0 ? result.Warnings : [.. result.Warnings, .. redraw]);
    }
}
