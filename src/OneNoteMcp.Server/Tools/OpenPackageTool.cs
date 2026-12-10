using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.UseCases;

namespace OneNoteMcp.Server.Tools;

/// <summary>
/// <c>open_package</c> (story 3.8): unpacks a OneNote package into a new folder in the opened-copies folder and opens it as a
/// separate notebook (AD-5 promoted task, AD-7 <c>ExternalWrite</c>). Thin (AD-5): the policy is in
/// <see cref="OpenPackageUseCase"/> and the write pipeline; the envelope comes from <see cref="ToolRunner"/>, so the tool
/// never throws. It raises no dialog and gives no grant.
/// </summary>
[McpServerToolType]
public sealed class OpenPackageTool(ToolRunner runner, OpenPackageUseCase useCase)
{
    public const string Name = OpenPackageUseCase.OperationName;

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
        "Opens a .onepkg package as a separate copy: unpacks it into a new folder in OneNoteMcp's opened-copies folder and opens it as a notebook; the user's notebooks don't change. "
        + "Call only when the user asks to open or import a package. package is the .onepkg's full local path; destination an optional new folder name there. "
        + "The copy's pages need the user's read grant; it gets no write grant. "
        + "Tell the user where it is (meta.outputPath) and to close it in OneNote when done. "
        + "A failure after the folder was made names it and says if it was unpacked: retry with a new destination.")]
    public Task<CallToolResult> OpenPackage(
        [Description("Full local path (C:\\…) of the .onepkg file to open.")] string package,
        [Description("Optional new folder for the copy: a name, which lands in the opened-copies folder, or a full local path inside that folder. It must not exist yet. Leave it out for a folder named after the package with the date and time.")] string? destination = null,
        CancellationToken cancellationToken = default) =>
        runner.RunAsync(
            Name,
            useCase,
            (context, ct) => useCase.ExecuteAsync(context, package ?? string.Empty, destination, ct),
            cancellationToken);
}
