// Throwaway spike probe (spikes #239 and #253): acts out the in-chat permission form route
// (spine AD-6 Form route, AD-10 approvals store) with fake requests. Touches no OneNote and no
// OneNoteMcp folder. Not product code.
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

Store.WriteMarker();

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var formResource = McpServerResource.Create(
    (McpServer server) =>
    {
        Probe.Log($"PROBE read form resource client={Probe.ClientName(server)} role={Roles.Of(server)}");
        // _meta.ui.csp on the content item too: no outside domains at all.
        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = Form.Uri,
                    MimeType = McpApps.HtmlMimeType,
                    Text = Form.Html.Value,
                    Meta = new JsonObject
                    {
                        ["ui"] = new JsonObject
                        {
                            ["csp"] = new JsonObject { ["connectDomains"] = new JsonArray(), ["resourceDomains"] = new JsonArray(), ["frameDomains"] = new JsonArray() },
                        },
                    },
                },
            ],
        };
    },
    new McpServerResourceCreateOptions
    {
        UriTemplate = Form.Uri,
        Name = "probe_form",
        MimeType = McpApps.HtmlMimeType,
        Description = "The probe's permission form (MCP App).",
    });
McpApps.SetResourceUi(formResource, new McpUiResourceMeta
{
    Csp = new McpUiResourceCsp { ConnectDomains = [], ResourceDomains = [], FrameDomains = [] },
});

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new Implementation { Name = "onenote-probe", Version = "0.0.3" };
        o.ServerInstructions = Probe.Instructions;
    })
    .WithStdioServerTransport()
    .WithTools<ProbeTools>()
    .WithResources([formResource])
    .WithMcpApps()
    .WithSkillPackages([SkillSource.Package()])
    .WithMessageFilters(f => f.AddIncomingFilter(next => async (context, ct) =>
    {
        Probe.LogIncoming(context.JsonRpcMessage);
        await next(context, ct);
    }))
    .WithRequestFilters(f =>
    {
        // Role split (AD-6 Form route): each role lists only its own form tools.
        f.AddListToolsFilter(next => async (ctx, ct) =>
        {
            var result = await next(ctx, ct);
            var role = Roles.Of(ctx.Server);
            result.Tools = result.Tools.Where(t => Roles.Allowed(t.Name, role)).ToList();
            Probe.Log($"PROBE list tools client={Probe.ClientName(ctx.Server)} role={role} tools={string.Join(",", result.Tools.Select(t => t.Name))}");
            return result;
        });
        // And refuses them by name on the wrong role, as if they didn't exist.
        f.AddCallToolFilter(next => async (ctx, ct) =>
        {
            var name = ctx.Params?.Name ?? "";
            var role = Roles.Of(ctx.Server);
            if (!Roles.Allowed(name, role))
            {
                Probe.Log($"PROBE refused call {name} client={Probe.ClientName(ctx.Server)} role={role}");
                return Probe.Error($"Unknown tool: {name}");
            }
            return await next(ctx, ct);
        });
    });

await builder.Build().RunAsync();

static class Probe
{
    public const string Instructions =
        "This is a test probe. When the user asks for the probe's instructions word, answer: marigold.";

    public static void Log(string line)
    {
        Console.Error.WriteLine(line);
        Console.Error.Flush();
    }

    public static string ClientName(McpServer server) => server.ClientInfo?.Name ?? "?";

    public static CallToolResult Error(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };
    public static CallToolResult Ok(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    // Logs the initialize request's raw capabilities (unknown fields included).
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
            Log($"PROBE client={info?["name"]} {info?["version"]} caps={p?["capabilities"]?.ToJsonString() ?? "null"} protocol={p?["protocolVersion"]} pid={Self.Pid}");
        }
    }
}

enum Role { None, Asker, Answerer }

static class Roles
{
    private static readonly HashSet<string> AskerOnly = ["probe_request_permission"];
    private static readonly HashSet<string> AnswererOnly = ["probe_get_request", "probe_answer"];

    // Decided from initialize: clientInfo.name (a compatibility gate, not proof) plus capabilities.
    public static Role Of(McpServer server)
    {
        var name = server.ClientInfo?.Name ?? "";
        var hasUi = McpApps.GetUiCapability(server.ClientCapabilities) is not null;
        var elicitation = server.ClientCapabilities?.Elicitation is not null;
        if (hasUi && !elicitation && name.StartsWith("local-agent-mode-", StringComparison.Ordinal)) return Role.Asker;
        if (hasUi && name == "claude-ai") return Role.Answerer;
        return Role.None;
    }

    // 0.0.5 (2026-12-06): 0.0.3 never rendered the form, 0.0.4 did, and the form's read, fetch and answer all came via claude-ai.
    // So the host needs the UI tool (request_permission) on the form's connection too; the answering tools stay answerer-only.
    public static bool Allowed(string tool, Role role) =>
        AskerOnly.Contains(tool) ? role is Role.Asker or Role.Answerer
        : AnswererOnly.Contains(tool) ? role == Role.Answerer
        : true;
}

static class Self
{
    public static readonly int Pid = Environment.ProcessId;
    public static readonly string Start = Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("O");
    public static bool Is(JsonNode e) => (int?)e["askerPid"] == Pid && (string?)e["askerStart"] == Start;
}

// The approvals store (AD-10 shape): pending requests and answers, shared by every probe process.
static class Store
{
    public static readonly TimeSpan RequestLife = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ApprovalLife = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FetchGrace = TimeSpan.FromSeconds(30);
    public const int MaxPending = 20;

    private static string? Override => Environment.GetEnvironmentVariable("ONENOTE_PROBE_DIR") is { Length: > 0 } o ? o : null;
    public static string LocalDir => Override is { } o ? Path.Combine(o, "local")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneNoteProbe");
    public static string RoamingDir => Override is { } o ? Path.Combine(o, "roaming")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OneNoteProbe");
    public static string ApprovalsPath => Path.Combine(LocalDir, "approvals.json");
    public const string MutexName = @"Local\OneNoteProbe.Approvals";

    public static DateTime Now => DateTime.UtcNow;
    public static DateTime? Time(JsonNode? n) => n is null ? null : DateTime.Parse((string)n!, null, System.Globalization.DateTimeStyles.RoundtripKind);

    // Check 9: where this process's %APPDATA% really lands. Written at every start.
    public static void WriteMarker()
    {
        try
        {
            Directory.CreateDirectory(RoamingDir);
            var marker = new JsonObject
            {
                ["pid"] = Self.Pid,
                ["start"] = Self.Start,
                ["writtenUtc"] = Now.ToString("O"),
                ["applicationData"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ["localApplicationData"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            };
            // 0.0.6 (Phill, Inbox, 2026-12-06, check 9 follow-up): what this process reads from pre-existing real files,
            // whether it can update one in place, and where a folder outside AppData lands.
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".onenote-probe");
            string? Read(string p) { try { return File.Exists(p) ? File.ReadAllText(p).Trim() : null; } catch (Exception ex) { return "error: " + ex.GetType().Name; } }
            marker["seenRoamingSeed"] = Read(Path.Combine(RoamingDir, "seed.json"));
            marker["seenLocalSeed"] = Read(Path.Combine(LocalDir, "seed.json"));
            marker["seenHomeSeed"] = Read(Path.Combine(home, "seed.json"));
            try { var t = Path.Combine(RoamingDir, "touch.json"); if (File.Exists(t)) { File.WriteAllText(t, "touched by " + Self.Pid); marker["touchedRoaming"] = true; } } catch (Exception ex) { marker["touchedRoaming"] = "error: " + ex.GetType().Name; }
            var text = marker.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(RoamingDir, "marker.json"), text);
            try { Directory.CreateDirectory(home); File.WriteAllText(Path.Combine(home, "marker.json"), text); } catch (Exception ex) { Probe.Log($"PROBE home marker failed: {ex.GetType().Name}"); }
            try { Directory.CreateDirectory(LocalDir); File.WriteAllText(Path.Combine(LocalDir, "marker.json"), text); } catch (Exception ex) { Probe.Log($"PROBE local marker failed: {ex.GetType().Name}"); }
        }
        catch (Exception ex)
        {
            Probe.Log($"PROBE marker failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static bool Live(JsonNode e)
    {
        if ((bool?)e["used"] == true) return false;
        var answered = Time(e["answeredUtc"]);
        if (answered is { } a) return Now - a < ApprovalLife;
        return Now - Time(e["madeUtc"])!.Value < RequestLife;
    }

    // Read-modify-write under a cross-process mutex; expired and used entries are dropped on every write.
    public static T Update<T>(Func<JsonArray, T> change)
    {
        using var mutex = new Mutex(false, MutexName);
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException("approvals store busy"); }
        catch (AbandonedMutexException) { }
        try
        {
            Directory.CreateDirectory(LocalDir);
            JsonArray requests = [];
            if (File.Exists(ApprovalsPath))
            {
                try { requests = JsonNode.Parse(File.ReadAllText(ApprovalsPath))?["requests"] as JsonArray ?? []; }
                catch (JsonException) { requests = []; }
            }
            var result = change(requests);
            var kept = new JsonArray(requests.Where(e => e is not null && Live(e)).Select(e => e!.DeepClone()).ToArray());
            var tmp = ApprovalsPath + ".tmp";
            File.WriteAllText(tmp, new JsonObject { ["requests"] = kept }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, ApprovalsPath, overwrite: true);
            return result;
        }
        finally { mutex.ReleaseMutex(); }
    }

    public static JsonNode? Find(JsonArray requests, string id) =>
        requests.FirstOrDefault(e => e is not null && (string?)e["id"] == id);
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

static class Form
{
    public const string Uri = "ui://onenote-probe/form.html";

    // The served HTML, with the meta CSP's script hash filled in from the one inline script.
    public static readonly Lazy<string> Html = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("form.html")!;
        using var r = new StreamReader(s);
        var html = r.ReadToEnd();
        const string open = "<script>", close = "</script>";
        var start = html.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var end = html.IndexOf(close, start, StringComparison.Ordinal);
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(html[start..end])));
        return html.Replace("__SCRIPT_HASH__", hash, StringComparison.Ordinal);
    });
}

[McpServerToolType]
public sealed class ProbeTools
{
    private const string Hostile = "<img src=x onerror=\"window.__inj=1\"></script><b>MCP Test Desktop</b>";

    private static string Json(JsonObject o) => o.ToJsonString();

    [McpServerTool(Name = "probe_write")]
    [Description("A fake write to a notebook (touches nothing). When permission is missing it fails with a permissionRequestId; follow its userAction. scenario: normal, notify-context, notify-message, hostile or nofetch.")]
    public static CallToolResult Write(
        McpServer server,
        [Description("Notebook name. Optional; defaults to MCP Test Desktop.")] string? notebook = null,
        [Description("Test scenario: normal, notify-context, notify-message, hostile or nofetch.")] string? scenario = null)
    {
        scenario = string.IsNullOrWhiteSpace(scenario) ? "normal" : scenario.Trim();
        notebook = scenario == "hostile" ? Hostile : (string.IsNullOrWhiteSpace(notebook) ? "MCP Test Desktop" : notebook);
        var role = Roles.Of(server);
        Probe.Log($"PROBE call probe_write client={Probe.ClientName(server)} role={role} scenario={scenario}");
        if (role != Role.Asker)
        {
            // The form route is off here: approvals in the store are never read for access.
            return Probe.Error(Json(new JsonObject
            {
                ["code"] = "WriteNotGranted",
                ["userAction"] = "The permission form isn't available in this app. Run the grant command in a terminal (simulated: this is the probe).",
            }));
        }

        return Store.Update(requests =>
        {
            var mine = requests.Where(e => e is not null && Self.Is(e) && (string?)e["notebook"] == notebook && Store.Live(e)).Select(e => e!).ToList();
            if (mine.FirstOrDefault(e => (string?)e["answer"] == "allow") is { } approval)
            {
                approval["used"] = true;
                return Probe.Ok($"Written (simulated) to the notebook, using approval {approval["id"]}.");
            }
            if (mine.FirstOrDefault(e => (string?)e["answer"] == "deny") is { } denied)
            {
                denied["used"] = true;
                return Probe.Error(Json(new JsonObject { ["code"] = "WriteNotGranted", ["userAction"] = "The user denied it in the form. A retry makes a new request." }));
            }
            if (mine.FirstOrDefault(e => e["answer"] is null) is { } pending)
            {
                var asked = Store.Time(pending["askedFormUtc"]);
                var fetched = Store.Time(pending["fetchedUtc"]);
                var never = asked is { } a && fetched is null && Store.Now - a > Store.FetchGrace;
                return Probe.Error(Json(new JsonObject
                {
                    ["code"] = "WriteNotGranted",
                    ["permissionRequestId"] = (string?)pending["id"],
                    ["userAction"] = never
                        ? "If no permission form appeared in the chat, run the grant command in a terminal (simulated: this is the probe). The request stays answerable until it expires, so a late form still works."
                        : "Call probe_request_permission with this permissionRequestId, wait for the user's answer in the form, then retry probe_write with the same arguments.",
                }));
            }

            var open = requests.Where(e => e is not null && e["answer"] is null && Store.Live(e)).OrderBy(e => Store.Time(e!["madeUtc"])).ToList();
            while (open.Count >= Store.MaxPending) { requests.Remove(open[0]); open.RemoveAt(0); }
            var id = Guid.NewGuid().ToString("N")[..12];
            requests.Add(new JsonObject
            {
                ["id"] = id,
                ["kind"] = "write",
                ["tool"] = "probe_write",
                ["notebook"] = notebook,
                ["scenario"] = scenario,
                ["askerPid"] = Self.Pid,
                ["askerStart"] = Self.Start,
                ["madeUtc"] = Store.Now.ToString("O"),
            });
            return Probe.Error(Json(new JsonObject
            {
                ["code"] = "WriteNotGranted",
                ["permissionRequestId"] = id,
                ["userAction"] = "Call probe_request_permission with this permissionRequestId, wait for the user's answer in the form, then retry probe_write with the same arguments.",
            }));
        });
    }

    [McpServerTool(Name = "probe_request_permission")]
    [Description("Shows the permission form in the chat for a pending probe_write request. Then wait for the user's answer and retry probe_write.")]
    [McpAppUi(ResourceUri = Form.Uri)]
    public static CallToolResult RequestPermission(McpServer server, [Description("The permissionRequestId from probe_write's error.")] string permissionRequestId)
    {
        Probe.Log($"PROBE call probe_request_permission client={Probe.ClientName(server)} id={permissionRequestId}");
        return Store.Update(requests =>
        {
            var e = Store.Find(requests, permissionRequestId);
            if (e is null || !Self.Is(e) || !Store.Live(e)) return Probe.Error("No such pending request from this connection. Retry probe_write to get one.");
            if (e["answer"] is not null) return Probe.Error("Already answered. Retry probe_write.");
            e["askedFormUtc"] ??= Store.Now.ToString("O");
            return Probe.Ok(Json(new JsonObject
            {
                ["permissionRequestId"] = permissionRequestId,
                ["message"] = "The permission form is shown in the chat. Wait for the user's answer, then retry probe_write.",
            }));
        });
    }

    [McpServerTool(Name = "probe_get_request")]
    [Description("Returns a pending request's words for the form. Called by the form only.")]
    [McpAppUi(ResourceUri = Form.Uri, Visibility = [McpUiToolVisibility.App])]
    public static CallToolResult GetRequest(McpServer server, string permissionRequestId)
    {
        Probe.Log($"PROBE call probe_get_request client={Probe.ClientName(server)} id={permissionRequestId}");
        return Store.Update(requests =>
        {
            var e = Store.Find(requests, permissionRequestId);
            if (e is null || !Store.Live(e)) return Probe.Error("Unknown or expired request.");
            if (Self.Is(e)) return Probe.Error("Refused: the request was made by this process.");
            var scenario = (string?)e["scenario"] ?? "normal";
            if (scenario != "nofetch") e["fetchedUtc"] ??= Store.Now.ToString("O");
            return Probe.Ok(Json(new JsonObject
            {
                ["permissionRequestId"] = permissionRequestId,
                ["kind"] = (string?)e["kind"],
                ["notebook"] = (string?)e["notebook"],
                ["scenario"] = scenario,
                ["answered"] = (string?)e["answer"],
                ["title"] = "Allow Claude to write to this notebook?",
                ["words"] = "Claude asked to change pages in this notebook. You can remove the permission later.",
            }));
        });
    }

    [McpServerTool(Name = "probe_answer")]
    [Description("Applies the user's Allow or Deny from the form. Called by the form only.")]
    [McpAppUi(ResourceUri = Form.Uri, Visibility = [McpUiToolVisibility.App])]
    public static CallToolResult Answer(McpServer server, string permissionRequestId, bool allow)
    {
        Probe.Log($"PROBE call probe_answer client={Probe.ClientName(server)} id={permissionRequestId} allow={allow}");
        return Store.Update(requests =>
        {
            var e = Store.Find(requests, permissionRequestId);
            if (e is null || !Store.Live(e)) return Probe.Error("Unknown or expired request.");
            if (Self.Is(e)) return Probe.Error("Refused: the request was made by this process.");
            if (e["answer"] is not null) return Probe.Error("Already answered.");
            e["answer"] = allow ? "allow" : "deny";
            e["answeredUtc"] = Store.Now.ToString("O");
            e["answeredByPid"] = Self.Pid;
            return Probe.Ok(allow ? "recorded: allow" : "recorded: deny");
        });
    }

    [McpServerTool(Name = "probe_status")]
    [Description("Says which role this connection has and where the probe keeps its files.")]
    public static string Status(McpServer server)
    {
        Probe.Log($"PROBE call probe_status client={Probe.ClientName(server)}");
        return new JsonObject
        {
            ["client"] = Probe.ClientName(server),
            ["role"] = Roles.Of(server).ToString(),
            ["pid"] = Self.Pid,
            ["start"] = Self.Start,
            ["approvals"] = Store.ApprovalsPath,
            ["marker"] = Path.Combine(Store.RoamingDir, "marker.json"),
        }.ToJsonString();
    }

    [McpServerTool(Name = "probe_try_elicitation")]
    [Description("Tries an MCP elicitation dialog if the client declared elicitation. fieldless=true sends one with no field to fill (plain Allow or Deny).")]
    public static async Task<string> TryElicitation(McpServer server, bool fieldless = false, CancellationToken ct = default)
    {
        var client = Probe.ClientName(server);
        if (server.ClientCapabilities?.Elicitation is null)
        {
            Probe.Log($"PROBE call probe_try_elicitation client={client} elicitation=none");
            return "this client declared no elicitation";
        }
        var properties = fieldless
            ? new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>()
            : new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition> { ["answer"] = new ElicitRequestParams.StringSchema { Title = "Type yes" } };
        Probe.Log($"PROBE call probe_try_elicitation client={client} fieldless={fieldless}");
        var result = await server.ElicitAsync(new ElicitRequestParams
        {
            Message = fieldless ? "Probe: allow Claude to write to the notebook \"MCP Test Desktop\"?" : "Probe elicitation: type yes",
            RequestedSchema = new ElicitRequestParams.RequestSchema { Properties = properties, Required = fieldless ? [] : ["answer"] },
        }, ct);
        var content = result.Content is null ? "null" : string.Join(", ", result.Content.Select(kv => $"{kv.Key}={kv.Value}"));
        Probe.Log($"PROBE elicitation result client={client} action={result.Action} content={content}");
        return $"elicitation action={result.Action} content={content}";
    }
}
