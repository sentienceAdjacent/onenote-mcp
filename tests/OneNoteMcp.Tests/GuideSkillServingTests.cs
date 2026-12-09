// The Skills client API is experimental in SDK 2.4.1 (MCPEXP005); this test is its only user here.
#pragma warning disable MCPEXP005
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-15 over the wire (entry 14): the server serves the plugin's guide as an MCP skill unless the plugin sets
/// ONENOTE_MCP_PLUGIN=1, with bare tool names (Phill, 2026-12-06, decision 1), and sends its instructions on every connection.
/// </summary>
public sealed class GuideSkillServingTests : IAsyncDisposable
{
    private static readonly string[] GuideFiles =
    [
        "SKILL.md",
        "references/app-state.md",
        "references/errors.md",
        "references/exports-and-packages.md",
        "references/hierarchy-writes.md",
        "references/large-results.md",
        "references/links.md",
        "references/page-writes.md",
        "references/protected-sections.md",
        "references/reading-recipes.md",
        "references/reading-xml.md",
        "references/tools.md",
    ];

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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData(" 1 ")]
    public async Task WithoutThePluginVariableSetTo1_TheGuideIsServed_AsOneVerifiedSkill(string? value)
    {
        var client = await ConnectAsync(FormClients.Elicitation(), value);

        Assert.True(client.ServerCapabilities.SupportsSkills());
        var skill = Assert.Single(await client.ListSkillsAsync(cancellationToken: Ct));
        Assert.Equal("guide", skill.Name);
        Assert.False(string.IsNullOrWhiteSpace(skill.Description));
        Assert.EndsWith("/SKILL.md", skill.Uri, StringComparison.Ordinal);

        var entries = skill.Resources.Entries!;
        Assert.Equal(GuideFiles.Length, entries.Count);
        foreach (var entry in entries)
        {
            // Verifies the URI, digest and size against the manifest.
            var contents = await client.ReadSkillResourceAsync(skill, entry.Uri, cancellationToken: Ct);
            var text = Assert.IsType<TextResourceContents>(Assert.Single(contents.Contents)).Text;
            var path = GuideFiles.Single(f => entry.Uri.EndsWith("/" + f, StringComparison.Ordinal));
            Assert.Equal(GuideSkill.Serve(SourceText(path)), text);
            Assert.DoesNotContain(GuideSkill.PluginToolPrefix, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task WithThePluginVariableSetTo1_NoSkillIsServed_AndOnlyTheFormIsAResource()
    {
        var client = await ConnectAsync(FormClients.Elicitation(), "1");

        Assert.False(client.ServerCapabilities.SupportsSkills());
        var resources = await client.ListResourcesAsync(cancellationToken: Ct);
        var only = Assert.Single(resources);
        Assert.StartsWith("ui://onenote/permission-form-", only.Uri, StringComparison.Ordinal);

        var ex = await Assert.ThrowsAsync<McpProtocolException>(() =>
            client.SendRequestAsync(new JsonRpcRequest { Method = "skills/list", Params = new System.Text.Json.Nodes.JsonObject() }, Ct));
        Assert.Equal(McpErrorCode.MethodNotFound, ex.ErrorCode);
    }

    public static TheoryData<string, string?> RolesAndValues()
    {
        var data = new TheoryData<string, string?>();
        foreach (var role in new[] { "elicitation", "asker", "answerer", "neither" })
        {
            data.Add(role, null);
            data.Add(role, "1");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RolesAndValues))]
    public async Task EveryConnection_GetsTheInstructions(string role, string? value)
    {
        var options = role switch
        {
            "elicitation" => FormClients.Elicitation(),
            "asker" => FormClients.Asker(),
            "answerer" => FormClients.Answerer(),
            _ => FormClients.Neither(),
        };
        var client = await ConnectAsync(options, value);

        Assert.Equal(ServerInstructions.Text, client.ServerInstructions);
    }

    [Fact]
    public void TheServedFiles_AreThePluginsFiles_WithBareToolNames()
    {
        var files = GuideSkill.Files();
        Assert.Equal(GuideFiles, files.Select(f => f.Path).Order(StringComparer.Ordinal).ToArray());
        foreach (var (path, text) in files)
        {
            Assert.Equal(SourceText(path).Replace(GuideSkill.PluginToolPrefix, string.Empty, StringComparison.Ordinal), text);
            Assert.DoesNotContain(GuideSkill.PluginToolPrefix, text, StringComparison.Ordinal);

            // The rewrite leaves no empty code span where the prefix stood alone (review, entry 14).
            Assert.DoesNotMatch(@"(^|[^`])``([^`]|$)", text);
        }

        // Every contract tool is still named, now by its bare name in backticks.
        var all = string.Join("\n", files.Select(f => f.Text));
        Assert.All(
            ContractSnapshot.Tools().Select(t => t!["name"]!.GetValue<string>()),
            name => Assert.Contains("`" + name + "`", all, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("1", false)]
    [InlineData("0", true)]
    [InlineData(" 1", true)]
    public void Serves_OnlyExactly1TurnsItOff(string? value, bool serves)
    {
        Assert.Equal(serves, GuideSkill.Serves(name => name == GuideSkill.PluginVariable ? value : null));
    }

    private static string SourceText(string path) =>
        File.ReadAllText(RepoPaths.Combine(["plugin", "skills", "guide", .. path.Split('/')]));

    private async Task<McpClient> ConnectAsync(McpClientOptions options, string? pluginValue)
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.ClearProviders();
        builder.Services
            .AddOneNoteMcp(name => name == GuideSkill.PluginVariable ? pluginValue : null)
            .WithStreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
        builder.Services.AddSingleton<IOneNoteGateway>(new FakeGateway());
        builder.Services.AddSingleton(new SettingsStore(temp.Combine("settings.json"), temp.Combine("journal")));

        var host = builder.Build();
        await host.StartAsync(Ct);
        open.Add(new HostHandle(host));
        var client = await McpClient.CreateAsync(new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()), options, cancellationToken: Ct);
        open.Add(client);
        return client;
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
