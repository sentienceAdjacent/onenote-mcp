using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OneNoteMcp.Tests;

/// <summary>
/// MCP client options that make a connection one of AD-6 Form route's roles: the Claude desktop app's chat connection
/// (asker), its form connection (answerer), Claude Code (elicitation) or a client with neither.
/// </summary>
internal static class FormClients
{
    public const string UiExtension = "io.modelcontextprotocol/ui";

    public static McpClientOptions Asker() => Options("local-agent-mode-test", ui: true, elicitation: false);

    public static McpClientOptions Answerer() => Options("claude-ai", ui: true, elicitation: false);

    public static McpClientOptions Elicitation() => Options("claude-code", ui: false, elicitation: true);

    public static McpClientOptions Neither() => Options("some-client", ui: false, elicitation: false);

    public static McpClientOptions Options(string name, bool ui, bool elicitation)
    {
        var capabilities = new ClientCapabilities();
        if (ui)
        {
            capabilities.Extensions = new Dictionary<string, object>
            {
                [UiExtension] = new JsonObject { ["mimeTypes"] = new JsonArray("text/html;profile=mcp-app") },
            };
        }

        var options = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = name, Version = "1.0" },
            Capabilities = capabilities,
        };
        if (elicitation)
        {
            capabilities.Elicitation = new ElicitationCapability();
            options.Handlers = new McpClientHandlers
            {
                ElicitationHandler = (_, _) => ValueTask.FromResult(new ElicitResult { Action = "decline" }),
            };
        }

        return options;
    }
}
