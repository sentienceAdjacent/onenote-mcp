using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Core.Access;

namespace OneNoteMcp.Server.Grants;

/// <summary>
/// AD-21's grant dialog over MCP elicitation: the <see cref="IGrantPrompt"/> adapter, so Core never sees the SDK. One click
/// (Phill, Inbox, 2026-12-06, superseding the typed name of 2.6 plan Q2 and of 2026-11-07): the read dialog names the
/// section and its notebook and offers one list of lifetimes: the <c>once</c> window, named with its minutes; 1, 8 or 24
/// hours or 7 days; or until revoked. Other hour counts go through the CLI. Supported means the client declared
/// elicitation; an <see cref="InvalidOperationException"/> from the SDK also counts as unsupported.
/// <para>Every dialog states what the server worked out before any model-writable name, and shows names as Core cleaned
/// them (<see cref="DialogText.Shown"/>); the words are <see cref="PermissionWords"/>', shared with the in-chat form.</para>
/// <para>It also asks for AD-6's write grant (story 2.6): the dialog names the notebook and its path, says the grant lasts
/// until revoked with <c>grant --revoke --write</c>, and has no field: Accept or Decline. Write grants have no lifetime
/// (AD-10).</para>
/// <para>And the one-call permanent-delete confirmation (story 5.6, plan Q1 c): it names the object's kind and name and its
/// notebook, and has one typed-name field (<c>objectName_</c> plus 8 random hex digits, renamed on every request and the
/// only field the answer is read from). The typed name stays for permanent deletes (Phill, Inbox, 2026-12-06). Nothing is
/// stored.</para>
/// </summary>
public sealed class ElicitationGrantPrompt(McpServer server) : IGrantPrompt
{
    public const string LifetimeField = "lifetime";

    /// <summary>The hour counts the dialog's one lifetime list offers (Phill, 2026-11-07); other counts go through the CLI.</summary>
    public static IReadOnlyList<(int Hours, string Title)> HourChoices => PermissionWords.HourChoices;

    /// <summary>The const of an <c>hours</c> option: <c>hours:</c> and the count.</summary>
    public static string HoursConst(int hours) => PermissionWords.HoursValue(hours);

    public async Task<GrantPromptResult> AskAsync(GrantQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return GrantPromptResult.Unsupported;
        }

        ElicitResult result;
        try
        {
            result = await server.ElicitAsync(Request(question), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return GrantPromptResult.Unsupported;
        }
        catch (McpException)
        {
            // The client answered the request with an error: no grant.
            return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        return Read(result);
    }

    /// <summary>The title of the <c>once</c> option, which names its window (AD-21).</summary>
    public static string OnceTitle(int minutes) => PermissionWords.OnceTitle(minutes);

    /// <summary>
    /// The read dialog: <see cref="PermissionWords.Read"/>, and one field, the lifetime, defaulting to the <c>once</c>
    /// window. Nothing to type. Public for tests, which have no in-process MCP client.
    /// </summary>
    public static ElicitRequestParams Request(GrantQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return new ElicitRequestParams
        {
            Message = PermissionWords.Read(question),
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    [LifetimeField] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                    {
                        Title = "Allow for",
                        Description = "How long Claude may read this section.",
                        OneOf = [.. PermissionWords.LifetimeChoices(question.OnceMinutes).Select(c => new ElicitRequestParams.EnumSchemaOption { Const = c.Value, Title = c.Title })],
                        Default = ReadGrantLifetimes.Once,
                    },
                },
                Required = [LifetimeField],
            },
        };
    }

    /// <summary>
    /// The read dialog's outcome from the client's answer: accept with the chosen lifetime, decline, or cancel. A lifetime
    /// that isn't one of the offered options is never widened: it grants the narrowest, the once window. Public for tests.
    /// </summary>
    public static GrantPromptResult Read(ElicitResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        switch (result.Action)
        {
            case "decline":
                return new GrantPromptResult(GrantPromptStatus.Declined);
            case "accept":
                break;
            default:
                return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        string? lifetimeName = null;
        if (result.Content is { } content && content.TryGetValue(LifetimeField, out var lifetime) && lifetime.ValueKind == JsonValueKind.String)
        {
            lifetimeName = lifetime.GetString();
        }

        return PermissionWords.ParseLifetime(lifetimeName) is { } chosen
            ? new GrantPromptResult(GrantPromptStatus.Accepted, Lifetime: chosen.Lifetime, Hours: chosen.Hours)
            : new GrantPromptResult(GrantPromptStatus.Accepted, Lifetime: ReadGrantLifetime.Once);
    }

    // --- The write-grant dialog (AD-6) ------------------------------------------------------------------------------

    public async Task<GrantPromptResult> AskWriteAsync(WriteGrantQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return GrantPromptResult.Unsupported;
        }

        ElicitResult result;
        try
        {
            result = await server.ElicitAsync(WriteRequest(question), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return GrantPromptResult.Unsupported;
        }
        catch (McpException)
        {
            // The client answered the request with an error: no grant.
            return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        return ReadAllowOrDeny(result);
    }

    /// <summary>
    /// The write dialog (AD-6): <see cref="PermissionWords.Write"/>, with no field: Accept or Decline. Write grants have no
    /// lifetime (AD-10). Public for tests, which have no in-process MCP client.
    /// </summary>
    public static ElicitRequestParams WriteRequest(WriteGrantQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return new ElicitRequestParams
        {
            Message = PermissionWords.Write(question),
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>(),
            },
        };
    }

    // --- The permanent-delete confirmation (AD-6; Phill, 2026-11-13, 5.6 plan Q1 c) ------------------------------------

    /// <summary>The prefix of the permanent-delete confirmation's typed-name field's per-request name.</summary>
    public const string ObjectNameField = "objectName";

    public async Task<GrantPromptResult> AskPermanentDeleteAsync(PermanentDeleteQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return GrantPromptResult.Unsupported;
        }

        var field = NewObjectNameField();
        ElicitResult result;
        try
        {
            result = await server.ElicitAsync(PermanentDeleteRequest(question, field), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return GrantPromptResult.Unsupported;
        }
        catch (McpException)
        {
            // The client answered the request with an error: no confirmation.
            return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        // Only the field named in this request counts.
        return ReadWrite(result, field);
    }

    /// <summary>A fresh typed-name field name for the confirmation: <c>objectName_</c> plus 8 random lowercase hex digits.</summary>
    public static string NewObjectNameField() =>
        ObjectNameField + "_" + System.Security.Cryptography.RandomNumberGenerator.GetHexString(8, lowercase: true);

    /// <summary>
    /// The permanent-delete confirmation's form (5.6 plan Q1 c), with the typed-name field named
    /// <paramref name="objectNameField"/>. Its first sentence holds only what the server worked out (the kind, a section's
    /// page count, a same-named page's last-modified date, the notebook's path); the model-writable names (the object's, a
    /// page's section's, the notebook's) follow in the next. It says the delete skips the recycle bin and that this
    /// confirmation covers this one delete only, and asks the user to type the name. The question's texts are already safe
    /// to show (<see cref="DialogText.Shown"/>). The CLI command it suggests holds a placeholder, never the
    /// notebook's name, which a model can choose. Nothing is stored. Public for tests, which have no in-process MCP client.
    /// </summary>
    public static ElicitRequestParams PermanentDeleteRequest(PermanentDeleteQuestion question, string objectNameField)
    {
        ArgumentNullException.ThrowIfNull(question);

        // What the server worked out itself comes first, every model-written name after it (fresh review, 2026-11-14), so
        // no name can open the sentence with facts of its own.
        var facts = new List<string>();
        if (question.PageCount is { } count)
        {
            facts.Add(string.Create(CultureInfo.InvariantCulture, $" with {count} page{(count == 1 ? string.Empty : "s")}"));
        }

        if (question.LastModified is { } modified)
        {
            facts.Add($", last modified {modified},");
        }

        var where = question.NotebookPath.Length > 0
            ? $" from the OneNote notebook stored at {question.NotebookPath}"
            : " from a OneNote notebook";
        var what = question.Kind == "page" ? "title" : "name";
        var named = question.ObjectName.Length > 0 ? $"Its {what} is \"{question.ObjectName}\"" : $"It has no {what}";
        var section = question.SectionName is { } sectionName ? $", it is in the section \"{sectionName}\"" : string.Empty;
        return new ElicitRequestParams
        {
            Message =
                $"Claude wants to permanently delete a {question.Kind}{string.Concat(facts)}{where}. "
                + $"{named}{section}, and the notebook's name is \"{question.NotebookName}\". "
                + "It won't go to OneNote's recycle bin; the server keeps a copy in its recovery journal for 30 days. "
                + $"To allow this one delete, type \"{question.ExpectedText}\". "
                + "Decline to keep it. This covers this delete only; to allow permanent deletes in this notebook without asking, run "
                + GrantCli.Run("--permanent-delete \"<notebook name>\"") + " yourself, with the notebook's name in place of <notebook name>. "
                + "Only you can allow this: the model can't.",
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    [objectNameField] = new ElicitRequestParams.StringSchema
                    {
                        Title = question.ExpectedText == question.ObjectName ? $"The {question.Kind}'s name" : "Confirmation",
                        Description = $"Type \"{question.ExpectedText}\" to confirm.",
                        MinLength = 1,
                    },
                },
                Required = [objectNameField],
            },
        };
    }

    // --- The file-path dialog (AD-7 user-gated file paths; Phill, 2026-11-12, story 2.9 security review) ---------------

    public async Task<GrantPromptResult> AskFilePathsAsync(FilePathQuestion question, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            return GrantPromptResult.Unsupported;
        }

        ElicitResult result;
        try
        {
            result = await server.ElicitAsync(FilePathRequest(question), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return GrantPromptResult.Unsupported;
        }
        catch (McpException)
        {
            return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        return ReadFilePaths(result);
    }

    /// <summary>
    /// The file-path dialog's form: it names each canonical path and asks the user to accept or decline. There is nothing
    /// to type (the 5.2 re-check); AD-6's Limits apply, so a client-side hook could answer it. Public for tests.
    /// </summary>
    public static ElicitRequestParams FilePathRequest(FilePathQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        var list = string.Join("\n", question.Paths.Select(p => "  " + p));
        var links = question.Links ?? [];
        string message;
        if (links.Count == 0)
        {
            message =
                $"Claude wants to change a OneNote page by reading {(question.Paths.Count == 1 ? "this file" : "these files")} from this PC into it:\n{list}\n"
                + "OneNote copies each file's content into the notebook. Accept only if you want that. "
                + "Decline to keep the files out; nothing is written. This covers this one change only. Only you can allow this: the model can't.";
        }
        else
        {
            // Backlog 47 (Phill, 2026-12-02, Q2 and Q3): a new link to a file or a network share.
            var linkList = string.Join("\n", links.Select(p => "  " + p));
            var one = links.Count == 1;
            message =
                (question.Paths.Count == 0
                    ? string.Empty
                    : $"Claude wants to change a OneNote page by reading {(question.Paths.Count == 1 ? "this file" : "these files")} from this PC into it:\n{list}\n"
                        + "OneNote copies each file's content into the notebook.\n")
                + $"Claude wants to {(question.Paths.Count == 0 ? "change a OneNote page by adding" : "also add")} {(one ? "a link" : "links")} to {(one ? "this file or network location" : "these files or network locations")}:\n{linkList}\n"
                + "Clicking a link opens its target; for a network location (\\\\server\\… or a network drive) Windows contacts that server and can send your sign-in to it. "
                + "Accept only if you want that. Decline to keep it all out; nothing is written. This covers this one change only. Only you can allow this: the model can't.";
        }

        return new ElicitRequestParams
        {
            Message = message,
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>(),
            },
        };
    }

    /// <summary>The file-path dialog's outcome: accept confirms every path; decline, cancel or anything else doesn't. Public for tests.</summary>
    public static GrantPromptResult ReadFilePaths(ElicitResult result) => ReadAllowOrDeny(result);

    /// <summary>A one-click dialog's outcome (the write grant's, the file paths'): accept, decline, or anything else as a cancel. Public for tests.</summary>
    public static GrantPromptResult ReadAllowOrDeny(ElicitResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Action switch
        {
            "accept" => new GrantPromptResult(GrantPromptStatus.Accepted),
            "decline" => new GrantPromptResult(GrantPromptStatus.Declined),
            _ => new GrantPromptResult(GrantPromptStatus.Cancelled),
        };
    }

    /// <summary>
    /// The permanent-delete confirmation's outcome from the client's answer. The typed name is read only from
    /// <paramref name="objectNameField"/>, the field named in that request; any other key gives no typed name, so a
    /// mismatch. Public for tests.
    /// </summary>
    public static GrantPromptResult ReadWrite(ElicitResult result, string objectNameField)
    {
        ArgumentNullException.ThrowIfNull(result);
        switch (result.Action)
        {
            case "decline":
                return new GrantPromptResult(GrantPromptStatus.Declined);
            case "accept":
                break;
            default:
                return new GrantPromptResult(GrantPromptStatus.Cancelled);
        }

        string? typed = null;
        if (result.Content is { } content
            && content.TryGetValue(objectNameField, out var name)
            && name.ValueKind == JsonValueKind.String)
        {
            typed = name.GetString();
        }

        return new GrantPromptResult(GrantPromptStatus.Accepted, typed);
    }
}
