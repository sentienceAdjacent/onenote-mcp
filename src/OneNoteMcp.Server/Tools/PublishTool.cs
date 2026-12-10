using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Server.Grants;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>publish</c> (stories 3.3, 3.13 and 3.7): <c>Publish</c> of a page or a section in eight formats, or of a notebook as a package, to a new file under an export root (AD-7 <c>ExternalWrite</c>,
/// AD-11). Thin (AD-5): the policy is in <see cref="PublishUseCase"/> and the write pipeline; the envelope comes from
/// <see cref="ToolRunner"/>, so the tool never throws. Its one question is whether a folder outside the export roots may
/// become one (#337), so it takes the connection's prompt.
/// </summary>
[McpServerToolType]
public sealed class PublishTool(ToolRunner runner, PublishUseCase useCase)
{
    public const string Name = PublishUseCase.OperationName;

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
        "Writes a file on this PC: exports a page, section or notebook. "
        + "Call only when the user asks for an export. format is pdf (default), xps, docx, mhtml, html, emf (a page only), one or onepkg; path's extension must fit it. "
        + "Files go in export folders (default Documents\\OneNote Exports), never overwritten; another folder asks the user. "
        + "A notebook exports only as onepkg. "
        + "A protected section's export needs its read grant and isn't encrypted (exportNotEncrypted: tell the user). "
        + "Tell the user meta.outputPath. "
        + "On outcomeUnknown the file may exist (path in the message): check it before retrying.")]
    public Task<CallToolResult> Publish(
        [Description("OneNote ID of the page, section or notebook to export.")] string objectId,
        [Description("The new file: a name ending in the format's extension, relative to the export root (for example \"Meeting notes.pdf\" or \"Project\\Meeting notes.docx\"), or a full local path. In a folder outside the export folders, the user is asked to add that folder; it must already exist. The file must not exist yet.")] string path,
        [Description("The file format: pdf (the default), xps, docx, mhtml, html, emf, one or onepkg.")] PublishFormatArgument format = PublishFormatArgument.Pdf,
        CancellationToken cancellationToken = default,
        McpServer? server = null) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, objectId ?? string.Empty, path ?? string.Empty, format.ToCore(), ct),
            cancellationToken,
            GrantPrompts.For(server, Name));
}
