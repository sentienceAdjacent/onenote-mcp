using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.Access;

namespace OneNoteMcp.Server.Grants;

/// <summary>
/// <c>create_notebook</c>'s location dialog over MCP elicitation (Phill, 2026-11-13, 5.3 plan Q3): the
/// <see cref="INotebookLocationPrompt"/> adapter, so Core never sees the SDK. The form names the notebook and offers a
/// <c>location</c> choice (a local folder always, and each OneDrive folder the question lists; backlog 26) and an editable <c>folder</c> field, prefilled with the
/// question's folder. The user, not the model, decides where the notebook goes; that is what makes a new local
/// notebook's automatic write grant safe. A notebook in OneDrive gets none, and the dialog says so. Supported means the client declared elicitation; an <see cref="InvalidOperationException"/>
/// from the SDK also counts as unsupported.
/// </summary>
public sealed class ElicitationNotebookLocationPrompt(McpServer server) : INotebookLocationPrompt
{
    public const string LocationField = "location";
    public const string FolderField = "folder";

    /// <summary>The prompt for a tool call: null when the SDK bound no server (a tool built by hand), so the call can't ask.</summary>
    public static INotebookLocationPrompt? For(McpServer? server) => server is null ? null : new ElicitationNotebookLocationPrompt(server);

    public async Task<NotebookLocationResult> AskAsync(NotebookLocationQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return NotebookLocationResult.Unsupported;
        }

        ElicitResult result;
        try
        {
            result = await server.ElicitAsync(Request(question), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return NotebookLocationResult.Unsupported;
        }
        catch (McpException)
        {
            // The client answered the request with an error: nothing is created.
            return new NotebookLocationResult(GrantPromptStatus.Cancelled);
        }

        return Read(result, question.OneDriveFolders.Count);
    }

    /// <summary>
    /// Asks, one click, whether to create a chosen folder that doesn't exist yet, with any missing folders above it, and the
    /// notebook in it (Phill, 2026-12-06, story #255). Decline or dismiss creates nothing.
    /// </summary>
    public async Task<GrantPromptStatus> ConfirmCreateFolderAsync(MissingFolderQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return GrantPromptStatus.Unsupported;
        }

        try
        {
            var result = await server.ElicitAsync(CreateFolderRequest(question), ct).ConfigureAwait(false);
            return ElicitationGrantPrompt.ReadAllowOrDeny(result).Status;
        }
        catch (InvalidOperationException)
        {
            return GrantPromptStatus.Unsupported;
        }
        catch (McpException)
        {
            return GrantPromptStatus.Cancelled;
        }
    }

    /// <summary>The missing-folder confirmation: one click, nothing typed. Public for tests.</summary>
    public static ElicitRequestParams CreateFolderRequest(MissingFolderQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return new ElicitRequestParams
        {
            Message = PermissionWords.MissingFolder(question),
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>(),
            },
        };
    }

    /// <summary>
    /// The elicitation form. It says what will happen first and names the notebook last (5.6 follow-up): the model chose
    /// the name, so it is shown cleaned (<see cref="DialogText.Shown"/>) and can't open the sentence with facts of its own.
    /// Public for tests, which have no in-process MCP client.
    /// </summary>
    public static ElicitRequestParams Request(NotebookLocationQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        var name = DialogText.Shown(question.NotebookName, out _);
        List<ElicitRequestParams.EnumSchemaOption> options =
        [
            new() { Const = NotebookLocations.Local, Title = "A folder on this PC" },
        ];
        for (var i = 0; i < question.OneDriveFolders.Count; i++)
        {
            options.Add(new() { Const = NotebookLocations.OneDriveFolder(i), Title = question.OneDriveFolders[i] });
        }

        var offerOneDrive = question.OneDriveFolders.Count > 0;

        return new ElicitRequestParams
        {
            Message = PermissionWords.Folder(name, offerOneDrive),
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    [LocationField] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                    {
                        Title = "Location",
                        Description = offerOneDrive ? "Where the notebook is stored. A notebook in OneDrive gets no automatic write access." : "Where the notebook is stored. Only a folder on this PC is available for now.",
                        OneOf = options,
                        Default = NotebookLocations.Local,
                    },
                    [FolderField] = new ElicitRequestParams.StringSchema
                    {
                        Title = offerOneDrive ? "Folder (only for a folder on this PC)" : "Folder",
                        Description = (offerOneDrive ? "Only for a folder on this PC. " : string.Empty)
                            + "The folder on this PC the notebook's folder is created in, such as C:\\Notebooks. It can't be inside OneDrive (your Documents folder may be).",
                        Default = question.Folder,
                    },
                },
                Required = offerOneDrive ? [LocationField] : [LocationField, FolderField],
            },
        };
    }

    /// <summary>
    /// The dialog's outcome from the client's answer, when it offered <paramref name="oneDriveFolders"/> OneDrive folders.
    /// <c>local</c> means a local folder, read from the <c>folder</c> field, as does no location when only a local folder was
    /// offered; the exact value of an offered OneDrive folder means that folder. Anything else is a OneDrive answer with no
    /// index, which Core refuses. Public for tests.
    /// </summary>
    public static NotebookLocationResult Read(ElicitResult result, int oneDriveFolders = 0)
    {
        ArgumentNullException.ThrowIfNull(result);
        switch (result.Action)
        {
            case "decline":
                return new NotebookLocationResult(GrantPromptStatus.Declined);
            case "accept":
                break;
            default:
                return new NotebookLocationResult(GrantPromptStatus.Cancelled);
        }

        string? location = null;
        string? folder = null;
        if (result.Content is { } content)
        {
            if (content.TryGetValue(LocationField, out var l) && l.ValueKind == JsonValueKind.String)
            {
                location = l.GetString();
            }

            if (content.TryGetValue(FolderField, out var f) && f.ValueKind == JsonValueKind.String)
            {
                folder = f.GetString();
            }
        }

        if (location == NotebookLocations.Local || (location is null && oneDriveFolders == 0))
        {
            return new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.Local, folder);
        }

        // Compared as text, so "00", "+1" or a label is never taken for an index.
        int? chosen = null;
        for (var i = 0; i < oneDriveFolders; i++)
        {
            if (location == NotebookLocations.OneDriveFolder(i))
            {
                chosen = i;
            }
        }

        return new NotebookLocationResult(GrantPromptStatus.Accepted, NotebookLocation.OneDrive, OneDriveFolder: chosen);
    }
}
