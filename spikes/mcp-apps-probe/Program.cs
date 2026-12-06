// Throwaway spike probe: what the Claude desktop app's MCP clients declare, and whether an MCP App
// (io.modelcontextprotocol/ui) renders for a local .mcpb extension. Not product code.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services
    .AddMcpServer(o => o.ServerInfo = new Implementation { Name = "onenote-probe", Version = "0.0.2" })
    .WithStdioServerTransport()
    .WithTools<ProbeTools>()
    .WithResources<ProbeResources>()
    .WithMcpApps()
    .WithSkillPackages([SkillSource.Package()])
    .WithMessageFilters(f => f.AddIncomingFilter(next => async (context, ct) =>
    {
        Probe.LogIncoming(context.JsonRpcMessage);
        await next(context, ct);
    }));

await builder.Build().RunAsync();

static class Probe
{
    private static readonly ConcurrentDictionary<string, byte> SeenMetaCaps = new();

    public static void Log(string line)
    {
        Console.Error.WriteLine(line);
        Console.Error.Flush();
    }

    public static string ClientName(McpServer server) => server.ClientInfo?.Name ?? "?";

    // Logs the initialize request's raw capabilities (unknown fields included), and, for protocol
    // revisions without initialize (2026-07-28+), the per-request _meta client capabilities once per distinct value.
    public static void LogIncoming(JsonRpcMessage message)
    {
        if (message is not JsonRpcRequest req) return;
        var p = req.Params as JsonObject;
        var short_ = p?.ToJsonString() ?? "null";
        if (short_.Length > 200) short_ = short_[..200] + "...";
        var who = req.Method == "initialize" ? p?["clientInfo"]?["name"]?.ToString() : p?["_meta"]?["io.modelcontextprotocol/clientInfo"]?["name"]?.ToString();
        Log($"PROBE req client={who ?? "-"} method={req.Method} params={short_}");
        if (req.Method == "initialize")
        {
            var info = p?["clientInfo"];
            var caps = p?["capabilities"]?.ToJsonString() ?? "null";
            Log($"PROBE client={info?["name"]} {info?["version"]} caps={caps} protocol={p?["protocolVersion"]}");
            return;
        }
        var meta = p?["_meta"] as JsonObject;
        var metaCaps = meta?["io.modelcontextprotocol/clientCapabilities"];
        if (metaCaps is not null)
        {
            var metaInfo = meta?["io.modelcontextprotocol/clientInfo"];
            var key = $"{metaInfo?["name"]} {metaInfo?["version"]} caps={metaCaps.ToJsonString()}";
            if (SeenMetaCaps.TryAdd(key, 0)) Log($"PROBE meta-client={key} method={req.Method}");
        }
    }
}

static class SkillSource
{
    public static McpServerSkillPackage Package()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("skill/SKILL.md")!;
        using var r = new StreamReader(s);
        return McpServerSkillPackage.Create([McpServerSkillFile.FromText("SKILL.md", r.ReadToEnd(), "text/markdown")], new McpServerSkillPackageCreateOptions());
    }
}

sealed record Answer(bool Allowed, string Typed, DateTime AtUtc, string Client);

[McpServerToolType]
public sealed class ProbeTools
{
    private const string FormUri = "ui://onenote-probe/form.html";
    private static Answer? last;
    private static int answerCount;

    [McpServerTool(Name = "probe_ask_permission")]
    [Description("Shows a test permission form in the chat. Use it when the user asks for the probe form.")]
    [McpAppUi(ResourceUri = FormUri)]
    public static string AskPermission(
        McpServer server,
        [Description("Notebook name to show in the form. Optional; defaults to MCP Test Desktop.")] string? notebook = null)
    {
        Probe.Log($"PROBE call probe_ask_permission client={Probe.ClientName(server)} notebook={notebook} ui-cap={(McpApps.GetUiCapability(server.ClientCapabilities) is null ? "no" : "yes")}");
        return "The form is shown in the chat; the user answers it there.";
    }

    [McpServerTool(Name = "probe_record_answer")]
    [Description("Records the answer from the probe form. Called by the form only.")]
    [McpAppUi(ResourceUri = FormUri, Visibility = [McpUiToolVisibility.App])]
    public static string RecordAnswer(McpServer server, bool allowed, string typed)
    {
        var client = Probe.ClientName(server);
        last = new Answer(allowed, typed, DateTime.UtcNow, client);
        Interlocked.Increment(ref answerCount);
        Probe.Log($"PROBE call probe_record_answer client={client} allowed={allowed} typed={typed}");
        return "recorded";
    }

    [McpServerTool(Name = "probe_status")]
    [Description("Says whether the probe form ever recorded an answer, and the last one.")]
    public static string Status(McpServer server)
    {
        Probe.Log($"PROBE call probe_status client={Probe.ClientName(server)}");
        var a = last;
        return a is null
            ? "probe_record_answer has not been called since this server started."
            : $"probe_record_answer called {answerCount} time(s). Last: allowed={a.Allowed}, typed=\"{a.Typed}\", at {a.AtUtc:O} UTC, by client {a.Client}.";
    }

    [McpServerTool(Name = "probe_try_elicitation")]
    [Description("Tries an MCP elicitation form (one field) if the calling client declared elicitation support.")]
    public static async Task<string> TryElicitation(McpServer server, CancellationToken ct)
    {
        var client = Probe.ClientName(server);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            Probe.Log($"PROBE call probe_try_elicitation client={client} elicitation=none");
            return "this client declared no elicitation";
        }
        Probe.Log($"PROBE call probe_try_elicitation client={client} elicitation=declared, sending form");
        var result = await server.ElicitAsync(new ElicitRequestParams
        {
            Message = "Probe elicitation: type yes",
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    ["answer"] = new ElicitRequestParams.StringSchema { Title = "Type yes" },
                },
                Required = ["answer"],
            },
        }, ct);
        var content = result.Content is null ? "null" : string.Join(", ", result.Content.Select(kv => $"{kv.Key}={kv.Value}"));
        Probe.Log($"PROBE elicitation result client={client} action={result.Action} content={content}");
        return $"elicitation action={result.Action} content={content}";
    }
}

[McpServerResourceType]
public sealed class ProbeResources
{
    private static readonly Lazy<string> Html = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("form.html")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    [McpServerResource(UriTemplate = "ui://onenote-probe/form.html", Name = "probe_form", MimeType = McpApps.HtmlMimeType)]
    [Description("The probe's permission form (MCP App).")]
    public static string Form() => Html.Value;
}
