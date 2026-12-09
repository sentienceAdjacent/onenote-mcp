using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// Story 5.3's <c>OpenHierarchy</c> creates, one tool per kind (Phill, 2026-11-13, 5.3 plan Q1). Thin (AD-5): the policy is
/// in <see cref="CreateHierarchyUseCase"/> and the write pipeline (AD-7); the envelope comes from <see cref="ToolRunner"/>,
/// so no tool throws.
/// </summary>
[McpServerToolType]
public sealed class CreateSectionTool(ToolRunner runner, CreateHierarchyUseCase useCase)
{
    public const string Name = "create_section";

    [McpServerTool(
        Name = Name,
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ToolEnvelope))]
    [McpMeta(ToolMetaKeys.MaxResultSizeChars, ToolMetaKeys.MaxResultSizeCharsValue)]
    [Description(
        "Writes to OneNote: adds an empty section to a notebook or section group; returns meta.objectId and meta.parentId. "
        + "Call only when the user asks for a new section. name is the section's name as OneNote shows it (no path characters, at most 128 characters). "
        + "If a section of that name is already there, its ID comes back with the warning alreadyExisted. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the hierarchy before trying again.")]
    public Task<CallToolResult> CreateSection(
        [Description("OneNote ID of the notebook or section group to add the section to.")] string parentId,
        [Description("The new section's name, such as Ideas.")] string name,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.CreateSectionAsync(context, parentId ?? string.Empty, name ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}

