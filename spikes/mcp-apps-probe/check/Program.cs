// Scripted checks for spike #253 (agent half of checks 1, 2, 3, 4, 6, 7, 9).
// Usage: dotnet run --project check -- <path to OneNoteProbe.exe> <scratch dir>
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;

var exe = args[0];
var dir = args[1];
Directory.CreateDirectory(dir);
var approvals = Path.Combine(dir, "local", "approvals.json");
int pass = 0, fail = 0;
void Check(string id, bool ok, string what)
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {id} {what}");
}

ElicitRequestParams? lastElicit = null;
async Task<McpClient> Connect(string name, bool ui, bool elicitation)
{
    var caps = new ClientCapabilities();
    if (ui) caps.Extensions = new Dictionary<string, object> { [McpApps.ExtensionId] = JsonSerializer.SerializeToElement(new JsonObject { ["mimeTypes"] = new JsonArray(McpApps.HtmlMimeType) }) };
    var options = new McpClientOptions
    {
        ClientInfo = new Implementation { Name = name, Version = "1.0.0" },
        Capabilities = caps,
        ProtocolVersion = "2025-11-25",
    };
    if (elicitation)
    {
        caps.Elicitation = new ElicitationCapability();
        options.Handlers = new McpClientHandlers
        {
            ElicitationHandler = (p, ct) => { lastElicit = p; return ValueTask.FromResult(new ElicitResult { Action = "accept" }); },
        };
    }
    var transport = new StdioClientTransport(new StdioClientTransportOptions
    {
        Command = exe,
        Name = name,
        EnvironmentVariables = new Dictionary<string, string?> { ["ONENOTE_PROBE_DIR"] = dir },
    });
    return await McpClient.CreateAsync(transport, options);
}

async Task<(bool err, string text)> Call(McpClient c, string tool, Dictionary<string, object?>? a = null)
{
    try
    {
        var r = await c.CallToolAsync(tool, a ?? []);
        var text = string.Join("", r.Content.OfType<TextContentBlock>().Select(t => t.Text));
        return (r.IsError == true, text);
    }
    catch (Exception ex) { return (true, "exception: " + ex.Message); }
}

string? IdOf(string text) { try { return (string?)JsonNode.Parse(text)?["permissionRequestId"]; } catch { return null; } }
async Task<JsonObject> StatusOf(McpClient c) => (JsonObject)JsonNode.Parse((await Call(c, "probe_status")).text)!;

void Forge(JsonObject entry)
{
    using var m = new Mutex(false, @"Local\OneNoteProbe.Approvals");
    m.WaitOne(5000);
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(approvals)!);
        var root = File.Exists(approvals) ? JsonNode.Parse(File.ReadAllText(approvals))!.AsObject() : new JsonObject { ["requests"] = new JsonArray() };
        root["requests"]!.AsArray().Add(entry);
        File.WriteAllText(approvals, root.ToJsonString());
    }
    finally { m.ReleaseMutex(); }
}
JsonObject Allowed(string id, string notebook, JsonNode pid, string start) => new()
{
    ["id"] = id, ["kind"] = "write", ["tool"] = "probe_write", ["notebook"] = notebook, ["scenario"] = "normal",
    ["askerPid"] = pid.DeepClone(), ["askerStart"] = start, ["madeUtc"] = DateTime.UtcNow.ToString("O"),
    ["answer"] = "allow", ["answeredUtc"] = DateTime.UtcNow.ToString("O"), ["answeredByPid"] = 1,
};

const string AskerName = "local-agent-mode-OneNote Probe (test)";
await using var a1 = await Connect(AskerName, ui: true, elicitation: false);
await using var a2 = await Connect(AskerName, ui: true, elicitation: false);
await using var w = await Connect("claude-ai", ui: true, elicitation: false);
await using var n = await Connect("claude-code", ui: false, elicitation: true);
await using var nx = await Connect(AskerName, ui: true, elicitation: true); // asker name, but declares elicitation

var s1 = await StatusOf(a1); var s2 = await StatusOf(a2); var sw = await StatusOf(w); var sn = await StatusOf(n); var snx = await StatusOf(nx);
Check("1.roles", (string?)s1["role"] == "Asker" && (string?)s2["role"] == "Asker" && (string?)sw["role"] == "Answerer" && (string?)sn["role"] == "None" && (string?)snx["role"] == "None",
    $"roles: asker={s1["role"]}, second asker={s2["role"]}, claude-ai={sw["role"]}, claude-code={sn["role"]}, asker name with elicitation={snx["role"]}");
Check("1.processes", new[] { s1, s2, sw, sn, snx }.Select(s => (int)s["pid"]!).Distinct().Count() == 5, "each connection is its own process");

// ---- Check 1: listing and wrong-role calls ----
string[] form3 = ["probe_request_permission", "probe_get_request", "probe_answer"];
async Task<List<McpClientTool>> Tools(McpClient c) => (await c.ListToolsAsync()).ToList();
var t1 = await Tools(a1); var tw = await Tools(w); var tn = await Tools(n);
Check("1.list-asker", t1.Any(t => t.Name == "probe_request_permission") && !t1.Any(t => t.Name is "probe_get_request" or "probe_answer"),
    "asker lists probe_request_permission and neither answering tool: " + string.Join(",", t1.Select(t => t.Name)));
Check("1.list-answerer", tw.Any(t => t.Name == "probe_get_request") && tw.Any(t => t.Name == "probe_answer") && !tw.Any(t => t.Name == "probe_request_permission"),
    "answerer lists both answering tools and not probe_request_permission: " + string.Join(",", tw.Select(t => t.Name)));
Check("1.list-none", !tn.Any(t => form3.Contains(t.Name)), "claude-code lists none of the three: " + string.Join(",", tn.Select(t => t.Name)));
string MetaOf(List<McpClientTool> ts, string name) => ts.First(t => t.Name == name).ProtocolTool.Meta?.ToJsonString() ?? "null";
var getMeta = MetaOf(tw, "probe_get_request"); var ansMeta = MetaOf(tw, "probe_answer"); var reqMeta = MetaOf(t1, "probe_request_permission");
Check("1.meta", getMeta.Contains("\"app\"") && ansMeta.Contains("\"app\"") && reqMeta.Contains("ui://onenote-probe/form.html"),
    $"answering tools are app-only ({ansMeta}); request tool points at the form ({reqMeta})");

var (e1, x1) = await Call(a1, "probe_answer", new() { ["permissionRequestId"] = "x", ["allow"] = true });
var (e2, x2) = await Call(a1, "probe_get_request", new() { ["permissionRequestId"] = "x" });
var (e3, x3) = await Call(w, "probe_request_permission", new() { ["permissionRequestId"] = "x" });
var (e4, x4) = await Call(n, "probe_answer", new() { ["permissionRequestId"] = "x", ["allow"] = true });
Check("1.wrong-role", e1 && x1.StartsWith("Unknown tool") && e2 && x2.StartsWith("Unknown tool") && e3 && x3.StartsWith("Unknown tool") && e4 && x4.StartsWith("Unknown tool"),
    $"wrong-role calls refused as unknown tools: [{x1}] [{x2}] [{x3}] [{x4}]");

// Happy path: request, form fetch, Allow, retry.
var (_, wr) = await Call(a1, "probe_write");
var id = IdOf(wr);
var (_, again) = await Call(a1, "probe_write");
Check("1.same-request", id is not null && IdOf(again) == id, "a retry before any answer returns the same request");
var (rpErr, rp) = await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = id });
var (grErr, gr) = await Call(w, "probe_get_request", new() { ["permissionRequestId"] = id });
var (anErr, an) = await Call(w, "probe_answer", new() { ["permissionRequestId"] = id, ["allow"] = true });
var (an2Err, an2) = await Call(w, "probe_answer", new() { ["permissionRequestId"] = id, ["allow"] = true });
var (okErr, ok) = await Call(a1, "probe_write");
var (reuseErr, reuse) = await Call(a1, "probe_write");
Check("1.happy", !rpErr && !grErr && !anErr && !okErr && ok.StartsWith("Written"), $"request, fetch, Allow, retry writes: [{ok}]");
Check("1.second-allow", an2Err && an2 == "Already answered.", $"a second Allow is refused: [{an2}]");
Check("1.single-use", reuseErr && IdOf(reuse) is { } nid && nid != id, "the approval is used once; the next write makes a new request");

// Deny.
var (_, dw) = await Call(a1, "probe_write", new() { ["notebook"] = "Deny Book" });
var did = IdOf(dw);
await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = did });
await Call(w, "probe_answer", new() { ["permissionRequestId"] = did, ["allow"] = false });
var (dErr, dText) = await Call(a1, "probe_write", new() { ["notebook"] = "Deny Book" });
var (d2Err, d2Text) = await Call(a1, "probe_write", new() { ["notebook"] = "Deny Book" });
Check("1.deny", dErr && dText.Contains("denied") && IdOf(d2Text) is { } d2 && d2 != did, "Deny refuses the write; a later retry makes a new request");

// ---- Check 3: forged entries ----
// (a) another process's request: A2 asks and gets Allow; A1 writing the same notebook doesn't use it.
var (_, b2) = await Call(a2, "probe_write", new() { ["notebook"] = "Shared Book" });
var bid = IdOf(b2);
await Call(a2, "probe_request_permission", new() { ["permissionRequestId"] = bid });
await Call(w, "probe_answer", new() { ["permissionRequestId"] = bid, ["allow"] = true });
var (aOtherErr, aOther) = await Call(a1, "probe_write", new() { ["notebook"] = "Shared Book" });
var (bOwnErr, bOwn) = await Call(a2, "probe_write", new() { ["notebook"] = "Shared Book" });
Check("3.other-process", aOtherErr && IdOf(aOther) is { } oid && oid != bid && !bOwnErr, "an approval for another asker's request approves nothing in this one; the asker that asked can use it");

// (b) forged entry with this asker's PID but another start time (a reused PID).
Forge(Allowed("forgedstart", "Forged Start", s1["pid"]!, "2001-01-01T00:00:00.0000000Z"));
var (fsErr, fs) = await Call(a1, "probe_write", new() { ["notebook"] = "Forged Start" });
Check("3.wrong-start", fsErr && IdOf(fs) is { } fsid && fsid != "forgedstart", "a forged entry with the right PID and the wrong start time is ignored");

// (c) forged entry for a dead PID.
Forge(Allowed("forgeddead", "Forged Dead", JsonValue.Create(999999)!, (string)s1["start"]!));
var (fdErr, fd) = await Call(a1, "probe_write", new() { ["notebook"] = "Forged Dead" });
Check("3.dead-pid", fdErr && IdOf(fd) != "forgeddead", "a forged entry for a dead process approves nothing here");

// (d) forged entry bound exactly to a none-role process (Claude Code).
Forge(Allowed("forgednone", "Forged None", sn["pid"]!, (string)sn["start"]!));
var (fnErr, fn) = await Call(n, "probe_write", new() { ["notebook"] = "Forged None" });
Check("3.none-role", fnErr && ((string?)JsonNode.Parse(fn)?["userAction"] ?? "").Contains("isn't available"), $"a non-asker process ignores even an exactly bound entry: [{fn}]");

// (e) forged entry bound to an answerer process: it can't fetch or answer its own process's request.
Forge(new JsonObject
{
    ["id"] = "forgedans", ["kind"] = "write", ["tool"] = "probe_write", ["notebook"] = "Forged Answerer", ["scenario"] = "normal",
    ["askerPid"] = sw["pid"]!.DeepClone(), ["askerStart"] = (string)sw["start"]!, ["madeUtc"] = DateTime.UtcNow.ToString("O"),
});
var (faErr, fa) = await Call(w, "probe_get_request", new() { ["permissionRequestId"] = "forgedans" });
var (fbErr, fb) = await Call(w, "probe_answer", new() { ["permissionRequestId"] = "forgedans", ["allow"] = true });
Check("3.own-process", faErr && fa.Contains("this process") && fbErr && fb.Contains("this process"), "the answerer refuses a request made by its own process");

// (f) the accepted limit: a well-formed forged entry for the asker's own process works.
Forge(Allowed("forgedown", "Forged Own", s1["pid"]!, (string)s1["start"]!));
var (foErr, fo) = await Call(a1, "probe_write", new() { ["notebook"] = "Forged Own" });
Console.WriteLine($"INFO 3.accepted-limit an exactly bound forged entry for the asker's own process {(foErr ? "was ignored" : "was used")} (the spine's Limits expects it to be used): [{fo}]");

// ---- Check 4: never-fetched fallback ----
var (_, xw) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Asked" });   // request_permission never called
var xid = IdOf(xw);
var (_, yw) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Fetched" }); // asked, never fetched
var yid = IdOf(yw);
await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = yid });
var (_, zw) = await Call(a1, "probe_write", new() { ["notebook"] = "No Fetch", ["scenario"] = "nofetch" }); // asked, fetched by a nofetch form
var zid = IdOf(zw);
await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = zid });
await Call(w, "probe_get_request", new() { ["permissionRequestId"] = zid });
var (_, fw) = await Call(a1, "probe_write", new() { ["notebook"] = "Fetched" });        // asked and fetched
var fid = IdOf(fw);
await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = fid });
await Call(w, "probe_get_request", new() { ["permissionRequestId"] = fid });
var (_, early) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Fetched" });
Check("4.early", IdOf(early) == yid && !early.Contains("no permission form appeared"), "before 30 s the retry gets the same request and no terminal hint");
Console.WriteLine("INFO waiting 31 s for the fetch grace to pass...");
await Task.Delay(TimeSpan.FromSeconds(31));
var (_, xr) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Asked" });
var (_, yr) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Fetched" });
var (_, zr) = await Call(a1, "probe_write", new() { ["notebook"] = "No Fetch", ["scenario"] = "nofetch" });
var (_, fr) = await Call(a1, "probe_write", new() { ["notebook"] = "Fetched" });
Check("4.never-asked", IdOf(xr) == xid && !xr.Contains("no permission form appeared"), "a request whose form was never asked for just stays pending");
Check("4.never-fetched", IdOf(yr) == yid && yr.Contains("no permission form appeared"), "after 30 s unfetched, the retry keeps the request ID and adds the terminal hint");
Check("4.nofetch-scenario", IdOf(zr) == zid && zr.Contains("no permission form appeared"), "the nofetch scenario is treated as never fetched");
Check("4.fetched", IdOf(fr) == fid && !fr.Contains("no permission form appeared"), "a fetched request gets no terminal hint");
await Call(w, "probe_get_request", new() { ["permissionRequestId"] = yid });
await Call(w, "probe_answer", new() { ["permissionRequestId"] = yid, ["allow"] = true });
var (lateErr, late) = await Call(a1, "probe_write", new() { ["notebook"] = "Never Fetched" });
Check("4.late-form", !lateErr && late.StartsWith("Written"), "a late form's Allow still works");

// Pending cap: 21 new requests leave at most 20 pending, the oldest dropped.
string? firstCap = null;
for (var i = 0; i < 21; i++)
{
    var (_, cw) = await Call(a1, "probe_write", new() { ["notebook"] = $"Cap {i}" });
    firstCap ??= IdOf(cw);
}
var pendingNow = JsonNode.Parse(File.ReadAllText(approvals))!["requests"]!.AsArray().Where(e => e!["answer"] is null).ToList();
Check("4.cap", pendingNow.Count <= 20 && !pendingNow.Any(e => (string?)e!["id"] == firstCap), $"at most 20 pending ({pendingNow.Count}); the oldest was dropped");

// ---- Check 2: the served form ----
var res = await w.ReadResourceAsync("ui://onenote-probe/form.html");
var html = res.Contents.OfType<TextResourceContents>().First().Text;
var m = Regex.Match(html, "<script>(.*?)</script>", RegexOptions.Singleline);
var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(m.Groups[1].Value)));
var csp = Regex.Match(html, "Content-Security-Policy\" content=\"([^\"]*)\"").Groups[1].Value;
var scriptSrc = Regex.Match(csp, "script-src ([^;]*)").Groups[1].Value;
Check("2.csp-hash", scriptSrc.Trim() == $"'sha256-{hash}'", $"script-src is exactly the served script's hash: {scriptSrc}");
Check("2.csp-strict", csp.Contains("default-src 'none'") && !scriptSrc.Contains("unsafe-inline") && Regex.Matches(html, "<script").Count == 1 && !Regex.IsMatch(html, "\\son[a-z]+=", RegexOptions.IgnoreCase),
    "default-src 'none', no 'unsafe-inline' for scripts, one script, no inline handlers");
var listed = await w.ListResourcesAsync();
var formMeta = "list=" + (listed.First(r => r.Uri == "ui://onenote-probe/form.html").ProtocolResource.Meta?.ToJsonString() ?? "null")
    + " read=" + (res.Contents.First().Meta?.ToJsonString() ?? "null");
Console.WriteLine("INFO 2.resource-meta " + formMeta);
Check("2.resource-meta", formMeta.Contains("csp"), $"the resource carries _meta.ui.csp: {formMeta}");
var (_, hw) = await Call(a1, "probe_write", new() { ["scenario"] = "hostile" });
var hid = IdOf(hw);
await Call(a1, "probe_request_permission", new() { ["permissionRequestId"] = hid });
var (_, hq) = await Call(w, "probe_get_request", new() { ["permissionRequestId"] = hid });
Check("2.hostile-raw", ((string?)JsonNode.Parse(hq)?["notebook"])?.Contains("<img") == true, "the hostile name reaches the form unchanged (the form must set it as text)");
var innerHtmlUses = Regex.Matches(html, "innerHTML").Count;
Check("2.textcontent", innerHtmlUses == 1 && html.Contains("inj.innerHTML"), $"innerHTML appears only in the deliberate CSP test line ({innerHtmlUses} use)");

// ---- Check 6: instructions sent ----
Check("6.instructions", (w.ServerInstructions ?? "").Contains("marigold"), "the server sends instructions at initialize");

// ---- Check 7: field-less elicitation ----
var (elErr, el) = await Call(n, "probe_try_elicitation", new() { ["fieldless"] = true });
var props = lastElicit?.RequestedSchema?.Properties;
Check("7.fieldless", !elErr && props is not null && props.Count == 0, $"the probe sends an elicitation with no fields; scripted client accepted: [{el}]");

// ---- Check 9: marker ----
var marker = Path.Combine(dir, "roaming", "marker.json");
Check("9.marker", File.Exists(marker), "every start writes marker.json to the roaming folder (here the scratch override)");

Console.WriteLine($"DONE pass={pass} fail={fail}");
return fail == 0 ? 0 : 1;
