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
        Assert.Equal(role switch { "asker" => 38, "answerer" => 40, _ => 37 }, names.Count);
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

        Assert.Equal("ui://onenote/permission-form.html", tools[FormRoute.RequestPermission].Meta!["ui"]!["resourceUri"]!.GetValue<string>());
        Assert.Null(tools[FormRoute.RequestPermission].Meta!["ui"]!["visibility"]);
        foreach (var name in new[] { FormRoute.GetPermissionRequest, FormRoute.AnswerPermission })
        {
            Assert.Equal(["app"], tools[name].Meta!["ui"]!["visibility"]!.AsArray().Select(v => v!.GetValue<string>()));
        }

        var resource = await client.ReadResourceAsync("ui://onenote/permission-form.html", cancellationToken: Ct);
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
                sp.GetRequiredService<FormConnection>()));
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
