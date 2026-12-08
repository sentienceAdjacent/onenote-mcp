using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OneNoteMcp.Server;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-14: tool names, parameter schemas, output schemas, annotations and _meta (AD-20) are a public contract. The snapshot is
/// <c>Contract/tool-contract.json</c>, in <see cref="ContractSnapshot"/>'s compact layout (the shared output schema kept
/// once); <c>description</c> keys are stripped so wording can change freely. On a deliberate change, bump
/// <c>&lt;Version&gt;</c> by AD-14's rules and paste the printed JSON into the snapshot.
/// </summary>
public sealed class ToolContractTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static string SnapshotPath => ContractSnapshot.Path;

    [Fact]
    public void Tools_MatchTheContractSnapshot()
    {
        using var services = BuildServer();
        var expected = ContractSnapshot.ReadCompact();
        var actual = BuildSnapshot(services, expected["contractVersion"]!.GetValue<string>());

        Assert.True(
            MatchesSnapshot(expected, actual, out var replacement),
            $"The tool contract changed. If that is deliberate, bump <Version> per AD-14 and replace {SnapshotPath} with:\n{replacement}");
    }

    [Fact]
    public void Snapshot_WithOneToolsMetaSchemaEdited_FailsTheComparison()
    {
        // The envelope is stored once, so a change to one tool's copy of it must not hide behind the shared one.
        using var services = BuildServer();
        var expected = ContractSnapshot.ReadCompact();
        var actual = BuildSnapshot(services, expected["contractVersion"]!.GetValue<string>());
        var edited = actual["tools"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == "get_page_content")!;
        edited["outputSchema"]!["properties"]!["meta"]!["properties"]!["addedForTheTest"] = new JsonObject { ["type"] = "string" };

        Assert.False(MatchesSnapshot(expected, actual, out var replacement));
        Assert.Contains("addedForTheTest", replacement, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_WithTheSharedMetaSchemaEdited_FailsTheComparison()
    {
        using var services = BuildServer();
        var expected = ContractSnapshot.ReadCompact();
        var actual = BuildSnapshot(services, expected["contractVersion"]!.GetValue<string>());
        foreach (var tool in actual["tools"]!.AsArray())
        {
            tool!["outputSchema"]!["properties"]!["meta"]!["properties"]!["addedForTheTest"] = new JsonObject { ["type"] = "string" };
        }

        Assert.False(MatchesSnapshot(expected, actual, out var replacement));
        Assert.Contains("addedForTheTest", replacement, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_ExpandsToEveryToolWithItsFullOutputSchema_AndCompactsBackToTheFile()
    {
        using var services = BuildServer();
        var compact = ContractSnapshot.ReadCompact();
        var expanded = ContractSnapshot.Load();

        Assert.True(JsonNode.DeepEquals(BuildSnapshot(services, compact["contractVersion"]!.GetValue<string>()), expanded));
        Assert.All(expanded["tools"]!.AsArray(), t => Assert.IsType<JsonObject>(t!["outputSchema"]));
        Assert.True(JsonNode.DeepEquals(compact, ContractSnapshot.Compact(expanded)));
    }

    [Fact]
    public void ServerInfo_NamesTheServer_AndItsMajorMinorIsTheContractVersion()
    {
        using var services = BuildServer();
        var info = services.GetRequiredService<IOptions<McpServerOptions>>().Value.ServerInfo;
        var contractVersion = JsonNode.Parse(File.ReadAllText(SnapshotPath))!["contractVersion"]!.GetValue<string>();

        Assert.NotNull(info);
        Assert.Equal("OneNoteMcp", info.Name);
        var parts = info.Version.Split('.', '-');
        Assert.Equal(contractVersion, $"{parts[0]}.{parts[1]}");
    }

    [Fact]
    public void BothEnvelopeShapes_CarryEveryPropertyTheOutputSchemaRequires()
    {
        // Nulls are omitted on the wire, so a schema property marked required but null would make clients that
        // validate structuredContent reject the result.
        using var services = BuildServer();
        var meta = new Core.Results.ToolMeta("c");
        var success = ToolRunner.ToResult(ToolEnvelope.Success(Core.Results.ToolSuccess.WithXml("<x/>", meta)));
        var scalar = ToolRunner.ToResult(ToolEnvelope.Success(new Core.Results.ToolSuccess(null, meta with { Link = string.Empty }, [])));
        var failure = ToolRunner.ToResult(ToolEnvelope.Failure(
            Core.Results.ToolErrors.From(new Core.OneNoteException(Core.ErrorCode.OneNoteNotRunning, "m"), Core.OperationClass.Read),
            meta));

        var tools = services.GetServices<McpServerTool>().ToList();
        Assert.NotEmpty(tools);
        foreach (var tool in tools)
        {
            var schema = JsonNode.Parse(tool.ProtocolTool.OutputSchema!.Value.GetRawText())!;
            foreach (var result in new[] { success, scalar })
            {
                var node = JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!;
                AssertRequiredPresent(schema, node);
                AssertRequiredPresent(schema["properties"]!["meta"]!, node["meta"]!);
            }

            var failureNode = JsonNode.Parse(failure.StructuredContent!.Value.GetRawText())!;
            AssertRequiredPresent(schema, failureNode);
            AssertRequiredPresent(schema["properties"]!["meta"]!, failureNode["meta"]!);
            AssertRequiredPresent(schema["properties"]!["error"]!, failureNode["error"]!);
        }
    }

    [Fact]
    public void Server_ListsTheReadTools_TheAppStateTools_ListGrants_AndTheWriteTools()
    {
        using var services = BuildServer();

        Assert.Equal(
            ["answer_permission", "close_notebook", "create_notebook", "create_page", "create_section", "create_section_group", "delete_hierarchy_object", "delete_page_content", "find_meta", "find_pages", "get_binary_page_content", "get_hierarchy", "get_hierarchy_parent", "get_hyperlink_to_object", "get_page_content", "get_permission_request", "get_special_location", "get_web_hyperlink_to_object", "get_windows", "list_grants", "list_journal", "list_protected_pages", "merge_sections", "move_hierarchy_object", "navigate_to", "navigate_to_url", "open_notebook", "open_package", "permanently_delete_object", "publish", "quick_filing", "read_result", "rename_hierarchy_object", "reorder_hierarchy_children", "request_permission", "restore_from_journal", "restore_from_recycle_bin", "set_page_level", "sync_hierarchy", "update_page_content", "update_page_elements"],
            services.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryTool_DeclaresClaudeCodesResultSizeCeiling_AsTheWholeNumber500000()
    {
        // AD-20. McpMeta takes a double; the wire must still carry 500000, not 500000.0 or 5E+05.
        using var services = BuildServer();

        foreach (var tool in services.GetServices<McpServerTool>().Select(t => t.ProtocolTool))
        {
            var json = JsonSerializer.Serialize(tool, McpJsonUtilities.DefaultOptions);
            // The form's tools carry _meta.ui after it (AD-6 The form).
            Assert.Contains("\"_meta\":{\"anthropic/maxResultSizeChars\":500000", json, StringComparison.Ordinal);
            Assert.DoesNotContain("500000.0", json, StringComparison.Ordinal);
        }
    }

    /// <summary>Compares in the file's compact layout; <paramref name="replacement"/> is the file <paramref name="actual"/> would need.</summary>
    private static bool MatchesSnapshot(JsonObject expectedCompact, JsonObject actual, out string replacement)
    {
        var compact = ContractSnapshot.Compact(actual);
        replacement = compact.ToJsonString(Indented);
        return JsonNode.DeepEquals(expectedCompact, compact);
    }

    private static void AssertRequiredPresent(JsonNode schema, JsonNode payload)
    {
        foreach (var name in schema["required"]!.AsArray().Select(n => n!.GetValue<string>()))
        {
            Assert.True(payload.AsObject().ContainsKey(name), $"Required property '{name}' is missing from {payload.ToJsonString()}");
        }
    }

    private static ServiceProvider BuildServer()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddOneNoteMcp();
        return collection.BuildServiceProvider();
    }

    private static JsonObject BuildSnapshot(IServiceProvider services, string contractVersion)
    {
        var tools = new JsonArray();
        foreach (var tool in services.GetServices<McpServerTool>().Select(t => t.ProtocolTool).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            tools.Add(SnapshotOf(tool));
        }

        return new JsonObject { ["contractVersion"] = contractVersion, ["roles"] = Roles(services), ["tools"] = tools };
    }

    /// <summary>
    /// AD-14's one tool list per connection role (AD-6 Form route): an elicitation client and a client with neither
    /// elicitation nor the form route are role none; an asker and an answerer list their form tools. Names in order.
    /// </summary>
    internal static JsonObject Roles(IServiceProvider services)
    {
        var names = services.GetServices<McpServerTool>().Select(t => t.ProtocolTool.Name).Order(StringComparer.Ordinal).ToList();
        JsonArray For(Core.Access.ConnectionRole role) => [.. names.Where(n => Core.Access.FormRoute.Lists(n, role)).Select(n => JsonValue.Create(n))];
        return new JsonObject
        {
            ["elicitation"] = For(Core.Access.ConnectionRole.None),
            ["asker"] = For(Core.Access.ConnectionRole.Asker),
            ["answerer"] = For(Core.Access.ConnectionRole.Answerer),
            ["neither"] = For(Core.Access.ConnectionRole.None),
        };
    }

    /// <summary>One tool as the snapshot records it: descriptions stripped. Shared with the SDK test's wire <c>tools/list</c>.</summary>
    internal static JsonObject SnapshotOf(ModelContextProtocol.Protocol.Tool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return new JsonObject
        {
            ["name"] = tool.Name,
            ["inputSchema"] = StripDescriptions(JsonNode.Parse(tool.InputSchema.GetRawText())),
            ["outputSchema"] = tool.OutputSchema is { } output ? StripDescriptions(JsonNode.Parse(output.GetRawText())) : null,
            ["annotations"] = StripDescriptions(JsonSerializer.SerializeToNode(tool.Annotations, McpJsonUtilities.DefaultOptions)),
            ["_meta"] = tool.Meta is { } meta ? StableFormUri(JsonNode.Parse(meta.ToJsonString(McpJsonUtilities.DefaultOptions))) : null,
        };
    }

    /// <summary>The snapshot's stand-in for the form's URI, which changes with the form's HTML (PermissionForm.Uri).</summary>
    internal const string FormUriInSnapshot = "ui://onenote/permission-form-{sha256-12}.html";

    /// <summary>The form's hashed URI written as <see cref="FormUriInSnapshot"/>, so the contract doesn't change with every edit of the form.</summary>
    private static JsonNode? StableFormUri(JsonNode? meta)
    {
        if (meta?["ui"] is JsonObject ui && ui["resourceUri"] is JsonValue uri && uri.TryGetValue<string>(out var text) && text == Server.Grants.PermissionForm.Uri)
        {
            ui["resourceUri"] = FormUriInSnapshot;
        }

        return meta;
    }

    // Strips "description" only as schema metadata. Keys directly under a "properties" object are names of
    // parameters or fields, so a property called "description" stays in the comparison.
    private static JsonNode? StripDescriptions(JsonNode? node, bool isPropertiesMap = false)
    {
        switch (node)
        {
            case JsonObject obj:
                if (!isPropertiesMap)
                {
                    obj.Remove("description");
                }

                foreach (var (key, child) in obj.ToList())
                {
                    StripDescriptions(child, isPropertiesMap: !isPropertiesMap && key == "properties");
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    StripDescriptions(child);
                }

                break;
        }

        return node;
    }
}
