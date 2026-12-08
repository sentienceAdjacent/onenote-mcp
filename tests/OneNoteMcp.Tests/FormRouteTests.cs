using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Com.DarkMode;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Server;
using Xunit;
using V = OneNoteMcp.Tests.VaultGateway;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-6 Form route over the wire (entry 12): the role rule, each role's <c>tools/list</c> against the contract snapshot's
/// per-role lists (AD-14), a wrong-role call refused exactly as an unknown tool, and the whole route with two servers in
/// this process, an asker and an answerer with different process identities, sharing one temporary settings folder.
/// </summary>
public sealed class FormRouteTests : IAsyncDisposable
{
    private readonly TempDirectory temp = new();
    private readonly List<IAsyncDisposable> open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var item in Enumerable.Reverse(open))
        {
            await item.DisposeAsync();
        }

        temp.Dispose();
    }

    // --- The role rule ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("local-agent-mode-abc", "text/html;profile=mcp-app", false, ConnectionRole.Asker)]
    [InlineData("local-agent-mode-abc", "text/html; profile=mcp-app", false, ConnectionRole.Asker)]
    [InlineData("local-agent-mode-abc", "text/html;profile=mcp-app", true, ConnectionRole.None)]
    [InlineData("local-agent-mode-abc", "text/html", false, ConnectionRole.None)]
    [InlineData("local-agent-mode-abc", null, false, ConnectionRole.None)]
    [InlineData("claude-ai", "text/html;profile=mcp-app", false, ConnectionRole.Answerer)]
    [InlineData("claude-ai", "", false, ConnectionRole.Answerer)]
    [InlineData("claude-ai", null, false, ConnectionRole.None)]
    [InlineData("claude-ai-x", "text/html;profile=mcp-app", false, ConnectionRole.None)]
    [InlineData("Claude-AI", "text/html;profile=mcp-app", false, ConnectionRole.None)]
    [InlineData("claude-code", "text/html;profile=mcp-app", true, ConnectionRole.None)]
    [InlineData("my-local-agent-mode-x", "text/html;profile=mcp-app", false, ConnectionRole.None)]
    public void Role_IsDecidedFromNameUiAndElicitation(string name, string? mime, bool elicitation, ConnectionRole expected)
    {
        IReadOnlyList<string>? ui = mime is null ? null : mime.Length == 0 ? [] : [mime];
        Assert.Equal(expected, FormRoute.RoleOf(name, ui, elicitation));
    }

    [Fact]
    public void Role_IsDecidedOnce()
    {
        var connection = new FormConnection();
        Assert.False(connection.Decided);
        Assert.Equal(ConnectionRole.None, connection.Role);

        Assert.Equal(ConnectionRole.Asker, connection.Decide(ConnectionRole.Asker));
        Assert.Equal(ConnectionRole.Asker, connection.Decide(ConnectionRole.Answerer));
        Assert.True(connection.Decided);
    }

    // --- Each role's tools on the wire ----------------------------------------------------------------------------------------

    public static TheoryData<string> Roles() => new() { "elicitation", "asker", "answerer", "neither" };

    private static McpClientOptions OptionsFor(string role) => role switch
    {
        "elicitation" => FormClients.Elicitation(),
        "asker" => FormClients.Asker(),
        "answerer" => FormClients.Answerer(),
        _ => FormClients.Neither(),
    };

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task ToolsList_ForEachRole_IsTheSnapshotsList(string role)
    {
        var client = await ConnectAsync(OptionsFor(role));

        var names = (await client.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(ContractSnapshot.RoleTools(role), names);
        Assert.Equal(role switch { "asker" => 39, "answerer" => 41, _ => 38 }, names.Count);
    }

    [Theory]
    [InlineData("elicitation", "request_permission")]
    [InlineData("neither", "request_permission")]
    [InlineData("asker", "get_permission_request")]
    [InlineData("asker", "answer_permission")]
    [InlineData("neither", "answer_permission")]
    public async Task AFormToolOnARoleThatDoesntListIt_IsTheSdksUnknownToolError_ByteForByte(string role, string tool)
    {
        var client = await ConnectAsync(OptionsFor(role));

        var unknown = await OutcomeAsync(client, "no_such_tool", new Dictionary<string, object?> { ["permissionRequestId"] = "x" });
        var refused = await OutcomeAsync(client, tool, new Dictionary<string, object?> { ["permissionRequestId"] = "x", ["answer"] = "allow" });

        Assert.Equal(unknown.Replace("no_such_tool", tool, StringComparison.Ordinal), refused);
        Assert.Equal($"json-rpc InvalidParams Request failed (remote): Unknown tool: '{tool}'", refused);
    }

    [Fact]
    public async Task TheFormsTools_CarryTheirUiMeta_TheAnsweringTwoAppOnly()
    {
        var client = await ConnectAsync(FormClients.Answerer());
        var tools = (await client.ListToolsAsync(cancellationToken: Ct)).ToDictionary(t => t.Name, t => t.ProtocolTool);

        // Every form tool names the one URI the server serves the form at, which follows the form's HTML (hosts cache by URI).
        var uri = Server.Grants.PermissionForm.Uri;
        Assert.Matches("^ui://onenote/permission-form-[0-9a-f]{12}\\.html$", uri);
        foreach (var name in FormRoute.Tools)
        {
            Assert.Equal(uri, tools[name].Meta!["ui"]!["resourceUri"]!.GetValue<string>());
        }

        Assert.Null(tools[FormRoute.RequestPermission].Meta!["ui"]!["visibility"]);
        foreach (var name in new[] { FormRoute.GetPermissionRequest, FormRoute.AnswerPermission })
        {
            Assert.Equal(["app"], tools[name].Meta!["ui"]!["visibility"]!.AsArray().Select(v => v!.GetValue<string>()));
        }

        var listed = (await client.ListResourcesAsync(cancellationToken: Ct)).Select(r => r.Uri)
            .Concat((await client.ListResourceTemplatesAsync(cancellationToken: Ct)).Select(t => t.UriTemplate));
        Assert.Equal(uri, Assert.Single(listed, u => u.StartsWith("ui://onenote/", StringComparison.Ordinal)));
        var resource = await client.ReadResourceAsync(uri, cancellationToken: Ct);
        var content = Assert.IsType<TextResourceContents>(Assert.Single(resource.Contents));
        Assert.Equal("text/html;profile=mcp-app", content.MimeType);
        Assert.Equal(Server.Grants.PermissionForm.Html, content.Text);
        Assert.Empty(content.Meta!["ui"]!["csp"]!["connectDomains"]!.AsArray());
        Assert.Empty(content.Meta!["ui"]!["csp"]!["resourceDomains"]!.AsArray());
    }

    // --- The whole route ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ProtectedRead_InTheDesktopChat_AsksOnceInTheForm_ThenGoesThrough_AndListGrantsShowsIt()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5001, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5002, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));

        // 1. The read fails with a request ID; nothing names the section.
        var first = await asker.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct);
        var error = ErrorOf(first);
        Assert.Equal("ReadNotGranted", error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("retryable").GetBoolean());
        var id = error.GetProperty("permissionRequestId").GetString()!;
        Assert.Contains("request_permission", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(V.Secret, first.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);

        // 2. request_permission on the asker: no names.
        var shown = await asker.CallToolAsync(FormRoute.RequestPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id }, cancellationToken: Ct);
        Assert.NotEqual(true, shown.IsError);
        var bare = shown.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal("pending", bare.GetProperty("status").GetString());
        Assert.False(bare.TryGetProperty("message", out _));
        Assert.DoesNotContain("Vault", shown.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);

        // 3. The form, on the answerer: the words, then Allow for this section, for N minutes.
        var words = await answerer.CallToolAsync(FormRoute.GetPermissionRequest, new Dictionary<string, object?> { ["permissionRequestId"] = id }, cancellationToken: Ct);
        Assert.Contains("Its name is \"Vault\"", words.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest").GetProperty("message").GetString(), StringComparison.Ordinal);
        var answer = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["lifetime"] = "once" }, cancellationToken: Ct);
        Assert.NotEqual(true, answer.IsError);

        // 4. The retry goes through; list_grants on both shows the form's once grant.
        var retry = await asker.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct);
        Assert.NotEqual(true, retry.IsError);
        foreach (var client in new[] { asker, answerer })
        {
            var grants = (await client.CallToolAsync("list_grants", cancellationToken: Ct)).StructuredContent!.Value.GetProperty("meta").GetProperty("grants");
            var row = Assert.Single(grants.EnumerateArray());
            Assert.Equal(("once", "form"), (row.GetProperty("lifetime").GetString(), row.GetProperty("prompt").GetString()));
        }

        // The asker can't answer, even knowing the ID: it doesn't list the tool.
        Assert.Equal($"json-rpc InvalidParams Request failed (remote): Unknown tool: 'answer_permission'", await OutcomeAsync(asker, FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow" }));
    }

    [Fact]
    public async Task ProtectedRead_DeniedInTheForm_IsReadNotGranted_Retryable()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5101, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5102, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        var id = ErrorOf(await asker.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct)).GetProperty("permissionRequestId").GetString();

        await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "deny" }, cancellationToken: Ct);
        var denied = ErrorOf(await asker.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct));

        Assert.Equal("ReadNotGranted", denied.GetProperty("code").GetString());
        Assert.True(denied.GetProperty("retryable").GetBoolean());
        Assert.False(denied.TryGetProperty("permissionRequestId", out _));
        Assert.Contains("denied", denied.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NeitherRole_GetsTodaysCliOutcome_AndMakesNoRequest()
    {
        var client = await ConnectAsync(FormClients.Neither(), new V());

        var error = ErrorOf(await client.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct));

        Assert.Equal("ReadNotGranted", error.GetProperty("code").GetString());
        Assert.False(error.TryGetProperty("permissionRequestId", out _));
        Assert.Contains("grant --read-section", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.False(File.Exists(temp.Combine(ApprovalsStore.FileName)));
    }

    [Fact]
    public async Task ClaudeCode_TheReadDialog_IsOneClick_WithTheLifetimeList()
    {
        ElicitRequestParams? asked = null;
        var options = FormClients.Elicitation();
        options.Handlers.ElicitationHandler = (request, _) =>
        {
            asked = request;
            return ValueTask.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["lifetime"] = JsonSerializer.SerializeToElement("once") } });
        };
        var client = await ConnectAsync(options, new V());

        var result = await client.CallToolAsync("get_page_content", new Dictionary<string, object?> { ["pageId"] = V.VaultPageId }, cancellationToken: Ct);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(["lifetime"], asked!.RequestedSchema!.Properties.Keys);
        Assert.False(File.Exists(temp.Combine(ApprovalsStore.FileName)));
    }

    private static Dictionary<string, object?> NewSection() => new() { ["parentId"] = V.NotebookId, ["name"] = "New" };

    [Fact]
    public async Task Write_InTheDesktopChat_AsksOnceInTheForm_TheRetryPassesTheGrantCheck_AndListGrantsShowsPromptForm()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5201, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5202, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));

        var first = ErrorOf(await asker.CallToolAsync("create_section", NewSection(), cancellationToken: Ct));
        Assert.Equal("WriteNotGranted", first.GetProperty("code").GetString());
        var id = first.GetProperty("permissionRequestId").GetString();
        await asker.CallToolAsync(FormRoute.RequestPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id }, cancellationToken: Ct);
        var answer = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow" }, cancellationToken: Ct);
        Assert.NotEqual(true, answer.IsError);

        // The retry gets past the grant check (the scripted notebook then can't create a section).
        var retry = await asker.CallToolAsync("create_section", NewSection(), cancellationToken: Ct);
        if (retry.IsError == true)
        {
            Assert.NotEqual("WriteNotGranted", ErrorOf(retry).GetProperty("code").GetString());
        }

        var row = Assert.Single((await asker.CallToolAsync("list_grants", cancellationToken: Ct)).StructuredContent!.Value.GetProperty("meta").GetProperty("grants").EnumerateArray());
        Assert.Equal(("writeNotebook", "elicitation", "form"), (row.GetProperty("kind").GetString(), row.GetProperty("grantedVia").GetString(), row.GetProperty("prompt").GetString()));
    }

    [Fact]
    public async Task Write_NeitherRole_GetsTodaysCliOutcome_AndMakesNoRequest()
    {
        var client = await ConnectAsync(FormClients.Neither(), new V());

        var error = ErrorOf(await client.CallToolAsync("create_section", NewSection(), cancellationToken: Ct));

        Assert.Equal("WriteNotGranted", error.GetProperty("code").GetString());
        Assert.False(error.TryGetProperty("permissionRequestId", out _));
        Assert.Contains("grant --write", error.GetProperty("userAction").GetString(), StringComparison.Ordinal);
        Assert.False(File.Exists(temp.Combine(ApprovalsStore.FileName)));
    }

    [Fact]
    public async Task Write_InClaudeCode_TheDialogIsOneClick_WithNoField()
    {
        ElicitRequestParams? asked = null;
        var options = FormClients.Elicitation();
        options.Handlers.ElicitationHandler = (request, _) =>
        {
            asked = request;
            return ValueTask.FromResult(new ElicitResult { Action = "accept" });
        };
        var client = await ConnectAsync(options, new V());

        var result = await client.CallToolAsync("create_section", NewSection(), cancellationToken: Ct);

        Assert.Empty(asked!.RequestedSchema!.Properties);
        Assert.Contains("Notebook A", asked.Message, StringComparison.Ordinal);
        if (result.IsError == true)
        {
            Assert.NotEqual("WriteNotGranted", ErrorOf(result).GetProperty("code").GetString());
        }

        Assert.Null(new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal")).Read().Notebooks.Values.Single().Prompt);
        Assert.False(File.Exists(temp.Combine(ApprovalsStore.FileName)));
    }

    // --- Entry 13: removing a permission, a new notebook's folder, the asker's userActions ------------------------------------

    [Fact]
    public async Task Revoke_InTheDesktopChat_TheFormRemovesTheGrant_AndListGrantsNoLongerShowsIt()
    {
        var key = GrantKeys.NotebookKey(V.NotebookPath);
        var store = new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal"));
        new SettingsWriter(store, TimeProvider.System).SaveWriteGrant(new NotebookGrant(key, "Notebook A", V.NotebookId, Write: true, PermanentDelete: false, DateTimeOffset.UtcNow, GrantedVia.Cli));
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5301, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5302, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));

        var row = Assert.Single((await asker.CallToolAsync("list_grants", cancellationToken: Ct)).StructuredContent!.Value.GetProperty("meta").GetProperty("grants").EnumerateArray());
        var asked = await asker.CallToolAsync(
            FormRoute.RequestPermission,
            new Dictionary<string, object?> { ["kind"] = "revoke", ["grantKind"] = row.GetProperty("kind").GetString(), ["grantKey"] = row.GetProperty("key").GetString() },
            cancellationToken: Ct);
        Assert.NotEqual(true, asked.IsError);
        var bare = asked.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal(("revoke", "pending"), (bare.GetProperty("kind").GetString(), bare.GetProperty("status").GetString()));
        Assert.DoesNotContain("Notebook A", asked.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);

        // The form, with no ID (decision 2's fallback): by the grant.
        var words = await answerer.CallToolAsync(FormRoute.GetPermissionRequest, new Dictionary<string, object?> { ["grantKind"] = "writeNotebook", ["grantKey"] = key }, cancellationToken: Ct);
        var view = words.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal(bare.GetProperty("permissionRequestId").GetString(), view.GetProperty("permissionRequestId").GetString());
        Assert.Equal("Remove", view.GetProperty("allowLabel").GetString());
        var answer = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = view.GetProperty("permissionRequestId").GetString(), ["answer"] = "allow" }, cancellationToken: Ct);
        Assert.NotEqual(true, answer.IsError);

        Assert.Empty((await asker.CallToolAsync("list_grants", cancellationToken: Ct)).StructuredContent!.Value.GetProperty("meta").GetProperty("grants").EnumerateArray());
    }

    [Fact]
    public async Task RequestPermission_NeedsExactlyOneForm()
    {
        var asker = await ConnectAsync(FormClients.Asker(), new V(), new ProcessIdentity(5401, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));

        var neither = ErrorOf(await asker.CallToolAsync(FormRoute.RequestPermission, new Dictionary<string, object?>(), cancellationToken: Ct));
        var both = ErrorOf(await asker.CallToolAsync(FormRoute.RequestPermission, new Dictionary<string, object?> { ["permissionRequestId"] = "x", ["kind"] = "revoke", ["grantKind"] = "writeNotebook", ["grantKey"] = "k" }, cancellationToken: Ct));
        var otherKind = ErrorOf(await asker.CallToolAsync(FormRoute.RequestPermission, new Dictionary<string, object?> { ["kind"] = "write", ["grantKind"] = "writeNotebook", ["grantKey"] = "k" }, cancellationToken: Ct));

        Assert.All([neither, both, otherKind], e => Assert.Equal("InvalidArgument", e.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task CreateNotebook_InTheDesktopChat_IsWriteNotGranted_WithARequestId_AndTheFormOffersTheFolder()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5501, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5502, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        var folder = temp.Combine("parent");
        Directory.CreateDirectory(folder);
        var args = new Dictionary<string, object?> { ["name"] = "Recipes", ["folder"] = folder };

        var first = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct));
        Assert.Equal("WriteNotGranted", first.GetProperty("code").GetString());
        Assert.True(first.GetProperty("retryable").GetBoolean());
        var id = first.GetProperty("permissionRequestId").GetString();
        var view = (await answerer.CallToolAsync(FormRoute.GetPermissionRequest, new Dictionary<string, object?> { ["permissionRequestId"] = id }, cancellationToken: Ct))
            .StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal((folder, "Create here"), (view.GetProperty("prefill").GetString(), view.GetProperty("allowLabel").GetString()));

        // A folder that fails create_notebook's checks refuses the answer.
        var refused = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["location"] = "local", ["folder"] = "relative-folder" }, cancellationToken: Ct);
        Assert.Equal("InvalidArgument", ErrorOf(refused).GetProperty("code").GetString());

        var allowed = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["location"] = "local", ["folder"] = folder }, cancellationToken: Ct);
        Assert.NotEqual(true, allowed.IsError);

        // The retry gets past the location (the scripted OneNote then can't create a notebook).
        var retry = await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct);
        if (retry.IsError == true)
        {
            Assert.NotEqual("WriteNotGranted", ErrorOf(retry).GetProperty("code").GetString());
            Assert.NotEqual("Cancelled", ErrorOf(retry).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task CreateNotebook_AFolderThatFailsItsChecksByTheRetry_IsInvalidArgument_AndNothingIsCreated()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5801, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5802, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        var folder = temp.Combine("goes-away");
        Directory.CreateDirectory(folder);
        var args = new Dictionary<string, object?> { ["name"] = "Recipes" };
        var id = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct)).GetProperty("permissionRequestId").GetString();
        Assert.NotEqual(true, (await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["location"] = "local", ["folder"] = folder }, cancellationToken: Ct)).IsError);

        Directory.Delete(folder);
        var retry = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct));

        Assert.Equal("InvalidArgument", retry.GetProperty("code").GetString());
        Assert.DoesNotContain(gateway.Calls, c => c.StartsWith("CreateNotebook", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PermanentDelete_InTheDesktopChat_AsksInTheForm_TheRetryPassesTheConfirmation_Once()
    {
        var key = GrantKeys.NotebookKey(V.NotebookPath);
        var store = new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal"));
        new SettingsWriter(store, TimeProvider.System).SaveWriteGrant(new NotebookGrant(key, "Notebook A", V.NotebookId, Write: true, PermanentDelete: false, DateTimeOffset.UtcNow, GrantedVia.Cli));
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5901, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5902, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        var args = new Dictionary<string, object?> { ["objectId"] = V.OpenPageId };

        var first = ErrorOf(await asker.CallToolAsync("permanently_delete_object", args, cancellationToken: Ct));
        Assert.Equal(("PermanentDeleteNotGranted", true), (first.GetProperty("code").GetString(), first.GetProperty("retryable").GetBoolean()));
        var id = first.GetProperty("permissionRequestId").GetString();
        var view = (await answerer.CallToolAsync(FormRoute.GetPermissionRequest, new Dictionary<string, object?> { ["permissionRequestId"] = id }, cancellationToken: Ct))
            .StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal("Delete for good", view.GetProperty("allowLabel").GetString());
        Assert.NotEqual(true, (await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow" }, cancellationToken: Ct)).IsError);

        // The retry gets past the confirmation (the scripted OneNote then can't delete); the next one asks again.
        var retry = await asker.CallToolAsync("permanently_delete_object", args, cancellationToken: Ct);
        if (retry.IsError == true)
        {
            Assert.NotEqual("PermanentDeleteNotGranted", ErrorOf(retry).GetProperty("code").GetString());
        }

        var again = ErrorOf(await asker.CallToolAsync("permanently_delete_object", args, cancellationToken: Ct));
        Assert.Equal("PermanentDeleteNotGranted", again.GetProperty("code").GetString());
        Assert.NotEqual(id, again.GetProperty("permissionRequestId").GetString());
    }

    [Fact]
    public async Task CreateNotebook_NeitherRole_IsTodaysNotSupported_AndMakesNoRequest()
    {
        var client = await ConnectAsync(FormClients.Neither(), new V());

        var error = ErrorOf(await client.CallToolAsync("create_notebook", new Dictionary<string, object?> { ["name"] = "Recipes" }, cancellationToken: Ct));

        Assert.Equal("NotSupported", error.GetProperty("code").GetString());
        Assert.False(error.TryGetProperty("permissionRequestId", out _));
        Assert.False(File.Exists(temp.Combine(ApprovalsStore.FileName)));
    }

    [Fact]
    public async Task CreateNotebook_AMissingFolder_TheFormAsksToCreateIt_AndTheRetryCreatesIt()
    {
        // Phill, 2026-12-06 (story #255): the full path is shown; the folder is made only after the yes, right before the notebook.
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(6001, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(6002, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        // Outside the settings folder (the test's temp folder), which counts as one of OneNoteMcp's own folders.
        using var elsewhere = new TempDirectory();
        var missing = elsewhere.Combine(Path.Combine("to-make", "deeper"));
        var args = new Dictionary<string, object?> { ["name"] = "Recipes" };
        var id = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct)).GetProperty("permissionRequestId").GetString();

        var ask = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["location"] = "local", ["folder"] = missing }, cancellationToken: Ct);
        var view = ask.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest");
        Assert.Equal(("pending", "Create folder and notebook"), (view.GetProperty("status").GetString(), view.GetProperty("allowLabel").GetString()));
        Assert.Equal(missing, view.GetProperty("missingFolder").GetString());
        Assert.False(Directory.Exists(missing));

        var yes = await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "allow", ["location"] = "local", ["folder"] = missing, ["createFolder"] = true }, cancellationToken: Ct);
        Assert.Equal("allowed", yes.StructuredContent!.Value.GetProperty("meta").GetProperty("permissionRequest").GetProperty("status").GetString());
        Assert.False(Directory.Exists(missing));

        // The retry creates the folders, then asks OneNote for the notebook (the scripted OneNote can't make one).
        var retry = await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct);
        if (retry.IsError == true)
        {
            Assert.NotEqual("WriteNotGranted", ErrorOf(retry).GetProperty("code").GetString());
            Assert.NotEqual("InvalidArgument", ErrorOf(retry).GetProperty("code").GetString());
        }

        Assert.True(Directory.Exists(missing));
    }

    [Fact]
    public async Task CreateNotebook_DeniedInTheForm_IsCancelled_NotRetryable()
    {
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5601, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var answerer = await ConnectAsync(FormClients.Answerer(), gateway, new ProcessIdentity(5602, new DateTime(2026, 12, 6, 9, 0, 1, DateTimeKind.Utc)));
        var args = new Dictionary<string, object?> { ["name"] = "Recipes" };
        var id = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct)).GetProperty("permissionRequestId").GetString();

        await answerer.CallToolAsync(FormRoute.AnswerPermission, new Dictionary<string, object?> { ["permissionRequestId"] = id, ["answer"] = "deny" }, cancellationToken: Ct);
        var denied = ErrorOf(await asker.CallToolAsync("create_notebook", args, cancellationToken: Ct));

        Assert.Equal(("Cancelled", false), (denied.GetProperty("code").GetString(), denied.GetProperty("retryable").GetBoolean()));
    }

    [Fact]
    public async Task TheAskersUserActions_PointToTheForm_AndTheOthersKeepTheCommand()
    {
        // A search started in a protected section is refused with the ReadNotGranted text that names the grant command:
        // mapped to the form on the asker, kept elsewhere.
        var gateway = new V();
        var asker = await ConnectAsync(FormClients.Asker(), gateway, new ProcessIdentity(5701, new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc)));
        var neither = await ConnectAsync(FormClients.Neither(), gateway);
        var onAsker = await asker.CallToolAsync("find_pages", new Dictionary<string, object?> { ["query"] = "x", ["startNodeId"] = V.VaultId }, cancellationToken: Ct);
        var onNeither = await neither.CallToolAsync("find_pages", new Dictionary<string, object?> { ["query"] = "x", ["startNodeId"] = V.VaultId }, cancellationToken: Ct);

        var askerText = onAsker.Content.OfType<TextContentBlock>().Single().Text;
        var neitherText = onNeither.Content.OfType<TextContentBlock>().Single().Text;
        // #297 (change §4.9): the asker's text leads with the form, and names the command only after it, for a form the user doesn't see.
        Assert.Contains("OneNoteMcp grant", neitherText, StringComparison.Ordinal);
        Assert.Contains("request_permission", askerText, StringComparison.Ordinal);
        Assert.True(
            askerText.IndexOf("request_permission", StringComparison.Ordinal) < askerText.IndexOf("see the form, they can run", StringComparison.Ordinal)
            && askerText.IndexOf("see the form, they can run", StringComparison.Ordinal) < askerText.IndexOf("OneNoteMcp grant", StringComparison.Ordinal),
            askerText);
    }

    // --- Helpers ---------------------------------------------------------------------------------------------------------------

    private async Task<McpClient> ConnectAsync(McpClientOptions options, IOneNoteGateway? gateway = null, ProcessIdentity? identity = null)
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.ClearProviders();
        builder.Services
            .AddOneNoteMcp()
            .WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
        builder.Services.AddSingleton(gateway ?? new FakeGateway());
        builder.Services.AddSingleton(new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal")));
        if (identity is { } self)
        {
            builder.Services.AddSingleton(sp => new PermissionRequests(
                sp.GetRequiredService<ApprovalsStore>(),
                self,
                TimeProvider.System,
                sp.GetRequiredService<IOneNoteGateway>(),
                sp.GetRequiredService<SettingsWriter>(),
                sp.GetRequiredService<FormConnection>(),
                ServerSetup.FolderCheck(sp)));
        }

        var host = builder.Build();
        await host.StartAsync(Ct);
        open.Add(new HostHandle(host));
        var client = await McpClient.CreateAsync(new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()), options, cancellationToken: Ct);
        open.Add(client);
        return client;
    }

    private static async Task<string> OutcomeAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        try
        {
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: Ct);
            return $"result isError={result.IsError}";
        }
        catch (McpProtocolException ex)
        {
            return $"json-rpc {ex.ErrorCode} {ex.Message}";
        }
    }

    private static JsonElement ErrorOf(CallToolResult result)
    {
        Assert.True(result.IsError);
        return result.StructuredContent!.Value.GetProperty("error");
    }

    private sealed class HostHandle(IHost host) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await host.StopAsync(CancellationToken.None);
            host.Dispose();
        }
    }
}
