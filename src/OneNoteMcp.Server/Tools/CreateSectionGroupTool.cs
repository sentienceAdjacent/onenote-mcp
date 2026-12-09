using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>create_section_group</c>; see <see cref="CreateSectionTool"/>.</summary>
[McpServerToolType]
public sealed class CreateSectionGroupTool(ToolRunner runner, CreateHierarchyUseCase useCase)
{
    public const string Name = "create_section_group";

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
        "Writes to OneNote: adds an empty section group to a notebook or section group; returns meta.objectId and meta.parentId. "
        + "Call only when the user asks for a new section group. name is one name (no path characters, at most 128 characters). "
        + "If a group of that name is already there, its ID comes back with the warning alreadyExisted. "
        + "A name with a '.' fails with NotSupported in a OneDrive notebook. "
        + "Needs the notebook's write grant. "
        + "On outcomeUnknown, re-read the hierarchy before trying again.")]
    public Task<CallToolResult> CreateSectionGroup(
        [Description("OneNote ID of the notebook or section group to add the section group to.")] string parentId,
        [Description("The new section group's name, such as Archive.")] string name,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.CreateSectionGroupAsync(context, parentId ?? string.Empty, name ?? string.Empty, ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
