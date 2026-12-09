using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>QuickFiling</c> (story 4.9). Thin (AD-5): the policy is in <see cref="QuickFilingUseCase"/>. User-visible (AD-11).</summary>
[McpServerToolType]
public sealed class QuickFilingTool(ToolRunner runner, QuickFilingUseCase useCase)
{
    public const string Name = "quick_filing";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "User-visible: shows OneNote's own section picker so the user can point at a section instead of naming it. "
        + "It may bring OneNote forward, and doesn't block OneNote while open. "
        + "Call only when the user asks to choose a place in their notebooks; never on your own to find something (get_hierarchy and find_pages do). "
        + "It waits up to 300 s; a pick returns meta.objectId and the section's xml. "
        + "Cancel gives the warning pickerCancelled; no answer gives pickerLeftOpen (ask the user to close it). "
        + "A second waiting call fails with ComBusy. "
        + "On outcomeUnknown a picker may be on screen: ask the user.")]
    public Task<CallToolResult> QuickFiling(
        [Description("The picker's title, plain text on one line, at most 255 characters. Omit for \"Choose a section\".")]
        string? title = null,
        [Description("A line under the title saying what the section is for, plain text on one line, at most 1024 characters. Omit for none.")]
        string? description = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, title, description, ct),
            cancellationToken);
}
