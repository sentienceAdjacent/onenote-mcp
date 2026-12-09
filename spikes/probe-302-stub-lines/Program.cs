// Spike #302: does a line (OE) sent as an ID-only stub <one:OE objectID="..."/> keep (a) its text and formatting
// and (b) its author / lastModifiedBy, while another line in the same Outline is edited?
//
//   new      --section <sectionId> --out <dir> [--no-tag]
//   existing --page <pageId> --oe <objectId to edit> --out <dir>
//
// Writes to OneNote: run against a test notebook only. Output: JSON lines on stdout; XML snapshots in --out.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;
using Probe302;

XNamespace one = "http://schemas.microsoft.com/office/onenote/2013/onenote";
var json = new JsonSerializerOptions { WriteIndented = false };
void Emit(string evt, object data) =>
    Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object?> { ["event"] = evt, ["data"] = data }, json));

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var mode = args.FirstOrDefault();
var outDir = Arg("--out");
if (mode is not ("new" or "existing") || outDir is null
    || (mode == "new" && Arg("--section") is null)
    || (mode == "existing" && (Arg("--page") is null || Arg("--oe") is null)))
{
    Emit("usage", new { text = "new --section <sectionId> --out <dir> [--no-tag] | existing --page <pageId> --oe <objectId> --out <dir>" });
    return 2;
}

// Never start a windowless -Embedding OneNote (CLAUDE.md).
if (Process.GetProcessesByName("ONENOTE").Length == 0)
{
    Emit("error", new { message = "OneNote is not running" });
    return 3;
}

Directory.CreateDirectory(outDir);
var exit = 0;
var t = new Thread(() =>
{
    IApplication? app = null;
    try
    {
        app = (IApplication)Activator.CreateInstance(Type.GetTypeFromCLSID(OneNoteClsid.Application)!)!;
        exit = mode == "new" ? RunNew(app) : RunExisting(app);
    }
    catch (Exception ex)
    {
        Emit("error", new { stage = "unhandled", hresult = Hr(ex), type = ex.GetType().Name, message = ex.Message });
        exit = 1;
    }
    finally
    {
        if (app is not null) Marshal.FinalReleaseComObject(app);
    }
});
t.SetApartmentState(ApartmentState.STA);
t.Start();
t.Join();
return exit;

// ---- modes -------------------------------------------------------------------------------------------------------

int RunNew(IApplication app)
{
    var sectionId = Arg("--section")!;
    var withTag = !args.Contains("--no-tag");
    app.CreateNewPage(sectionId, out var pageId, NewPageStyle.npsBlankPageWithTitle);
    Emit("created", new { pageId });

    var blank = Read(app, pageId);
    var title = "Probe 302 stub lines " + DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture);
    var page = new XElement(one + "Page", new XAttribute("ID", pageId));
    if (withTag)
    {
        page.Add(new XElement(one + "TagDef", new XAttribute("index", "0"), new XAttribute("type", "0"), new XAttribute("symbol", "3"),
            new XAttribute("fontColor", "automatic"), new XAttribute("highlightColor", "none"), new XAttribute("name", "To Do")));
    }
    page.Add(new XElement(one + "Title", new XElement(one + "OE", new XElement(one + "T", new XCData(title)))));
    var c = new XElement(one + "OE");
    if (withTag) c.Add(new XElement(one + "Tag", new XAttribute("index", "0"), new XAttribute("completed", "false")));
    c.Add(new XElement(one + "T", new XCData("Line C")));
    page.Add(new XElement(one + "Outline", new XElement(one + "OEChildren",
        new XElement(one + "OE", new XElement(one + "T", new XCData("<span style='font-weight:bold'>Line A</span>"))),
        new XElement(one + "OE", new XElement(one + "T", new XCData("Line B"))),
        c)));
    var seed = new XDocument(page);
    Save("seed-sent.xml", seed);
    if (!Write(app, "seed", seed, PageDate(blank))) return 1;
    Thread.Sleep(2000);

    var before = Read(app, pageId);
    Save("before.xml", before);
    var outline = before.Root!.Elements(one + "Outline").FirstOrDefault();
    var oes = outline?.Descendants(one + "OE").ToList() ?? [];
    string? IdOf(string text) => oes.FirstOrDefault(o => PlainText(o) == text)?.Attribute("objectID")?.Value;
    var (a, b, cc) = (IdOf("Line A"), IdOf("Line B"), IdOf("Line C"));
    if (outline is null || a is null || b is null || cc is null)
    {
        Emit("error", new { stage = "locate", message = "seeded lines not found in the read-back", a, b, c = cc });
        return 1;
    }

    return StubAndCompare(app, pageId, before, outline, b, oe =>
    {
        foreach (var tEl in oe.Elements(one + "T")) tEl.ReplaceNodes(new XCData("Line B edited"));
    });
}

int RunExisting(IApplication app)
{
    var pageId = Arg("--page")!;
    var editId = Arg("--oe")!;
    var before = Read(app, pageId);
    Save("before.xml", before);
    var outline = before.Root!.Elements(one + "Outline").FirstOrDefault();
    if (outline is null)
    {
        Emit("error", new { stage = "locate", message = "page has no Outline" });
        return 1;
    }
    if (!outline.Descendants(one + "OE").Any(o => (string?)o.Attribute("objectID") == editId))
    {
        Emit("error", new { stage = "locate", message = "--oe is not in the page's first Outline", editId });
        return 1;
    }

    return StubAndCompare(app, pageId, before, outline, editId, oe =>
    {
        var tEl = oe.Elements(one + "T").FirstOrDefault();
        if (tEl is null)
        {
            Emit("warning", new { message = "edited OE has no T element; sent unchanged", editId });
            return;
        }
        tEl.ReplaceNodes(new XCData(tEl.Value + " (edited)"));
    });
}

// ---- the experiment ----------------------------------------------------------------------------------------------

// Sends the Outline with every OE as an ID-only stub except editId, which is sent whole with editT applied.
// A stub keeps only objectID, plus an OEChildren of stubs when the OE has nested lines (so children aren't dropped
// by omission); this is recorded in the report as stubHadChildren.
int StubAndCompare(IApplication app, string pageId, XDocument before, XElement outline, string editId, Action<XElement> editT)
{
    var sentOutline = new XElement(one + "Outline", new XAttribute("objectID", (string)outline.Attribute("objectID")!));
    foreach (var child in outline.Elements().Where(e => e.Name != one + "OEChildren"))
        sentOutline.Add(new XElement(child)); // Position, Size, Indents, Meta as read
    foreach (var kids in outline.Elements(one + "OEChildren"))
        sentOutline.Add(StubChildren(kids, editId, editT));

    var sent = new XDocument(new XElement(one + "Page", new XAttribute("ID", pageId), sentOutline));
    Save("sent.xml", sent);
    Emit("sent", new { xml = sent.ToString(SaveOptions.DisableFormatting) });

    var refused = !Write(app, "stub-update", sent, PageDate(before));
    Thread.Sleep(2000);
    var after = Read(app, pageId);
    Save("after.xml", after);

    var beforeOes = Index(before);
    var afterOes = Index(after);
    var reports = new List<object>();
    bool aHolds = true, bHolds = true;
    foreach (var (id, b) in beforeOes)
    {
        afterOes.TryGetValue(id, out var a);
        var edited = id == editId;
        var textKept = a is not null && PlainText(a) == PlainText(b);
        var formatKept = a is not null && Format(a) == Format(b);
        var byKept = a is not null && Attr(a, "lastModifiedBy") == Attr(b, "lastModifiedBy")
            && Attr(a, "lastModifiedByInitials") == Attr(b, "lastModifiedByInitials")
            && Attr(a, "lastModifiedByResolutionID") == Attr(b, "lastModifiedByResolutionID");
        if (!edited)
        {
            aHolds &= textKept && formatKept;
            bHolds &= byKept;
        }
        reports.Add(new Dictionary<string, object?>
        {
            ["objectID"] = id,
            ["edited"] = edited,
            ["presentAfter"] = a is not null,
            ["stubHadChildren"] = !edited && b.Elements(one + "OEChildren").Any(),
            ["textBefore"] = PlainText(b),
            ["textAfter"] = a is null ? null : PlainText(a),
            ["rawTBefore"] = RawT(b),
            ["rawTAfter"] = a is null ? null : RawT(a),
            ["lastModifiedTimeBefore"] = Attr(b, "lastModifiedTime"),
            ["lastModifiedTimeAfter"] = a is null ? null : Attr(a, "lastModifiedTime"),
            ["authorBefore"] = Attr(b, "author"),
            ["authorAfter"] = a is null ? null : Attr(a, "author"),
            ["authorInitialsBefore"] = Attr(b, "authorInitials"),
            ["authorInitialsAfter"] = a is null ? null : Attr(a, "authorInitials"),
            ["lastModifiedByBefore"] = Attr(b, "lastModifiedBy"),
            ["lastModifiedByAfter"] = a is null ? null : Attr(a, "lastModifiedBy"),
            ["lastModifiedByInitialsBefore"] = Attr(b, "lastModifiedByInitials"),
            ["lastModifiedByInitialsAfter"] = a is null ? null : Attr(a, "lastModifiedByInitials"),
            ["textKept"] = textKept,
            ["formatKept"] = formatKept,
            ["lastModifiedByKept"] = byKept,
            ["lastModifiedTimeKept"] = a is not null && Attr(a, "lastModifiedTime") == Attr(b, "lastModifiedTime"),
        });
    }
    foreach (var report in reports) Emit("oe", report);

    var newIds = afterOes.Keys.Except(beforeOes.Keys).ToList();
    var editedAfter = afterOes.GetValueOrDefault(editId);
    Emit("summary", new
    {
        pageId,
        updateRefused = refused,
        pageLastModifiedBefore = Attr(before.Root!, "lastModifiedTime"),
        pageLastModifiedAfter = Attr(after.Root!, "lastModifiedTime"),
        editedTextAfter = editedAfter is null ? null : PlainText(editedAfter),
        oesBefore = beforeOes.Count,
        oesAfter = afterOes.Count,
        oesAddedAfter = newIds,
        a_untouchedKeptTextAndFormatting = !refused && aHolds,
        b_untouchedKeptLastModifiedBy = !refused && bHolds,
        snapshots = Path.GetFullPath(outDir!),
    });
    return refused ? 1 : 0;
}

XElement StubChildren(XElement kids, string editId, Action<XElement> editT)
{
    var copy = new XElement(one + "OEChildren", kids.Attributes());
    foreach (var oe in kids.Elements(one + "OE"))
    {
        var id = (string?)oe.Attribute("objectID");
        if (id == editId)
        {
            var whole = new XElement(oe);
            editT(whole);
            copy.Add(whole);
            continue;
        }
        var stub = new XElement(one + "OE", new XAttribute("objectID", id ?? ""));
        foreach (var nested in oe.Elements(one + "OEChildren")) stub.Add(StubChildren(nested, editId, editT));
        copy.Add(stub);
    }
    return copy;
}

// ---- helpers -----------------------------------------------------------------------------------------------------

XDocument Read(IApplication app, string pageId)
{
    app.GetPageContent(pageId, out var xml, PageInfo.piAll, XMLSchema.xs2013);
    return XDocument.Parse(xml);
}

bool Write(IApplication app, string stage, XDocument doc, DateTime expectedUtc)
{
    try
    {
        app.UpdatePageContent(doc.ToString(SaveOptions.DisableFormatting), expectedUtc, XMLSchema.xs2013, false);
        Emit("write", new { stage, ok = true, dateExpectedLastModifiedUtc = expectedUtc.ToString("o", CultureInfo.InvariantCulture) });
        return true;
    }
    catch (Exception ex)
    {
        Emit("write", new { stage, ok = false, hresult = Hr(ex), type = ex.GetType().Name, message = ex.Message });
        return false;
    }
}

// As OneNoteDates.ToUtc: the page's lastModifiedTime, read as UTC.
DateTime PageDate(XDocument page) => DateTime.SpecifyKind(
    DateTime.Parse((string)page.Root!.Attribute("lastModifiedTime")!, CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), DateTimeKind.Utc);

Dictionary<string, XElement> Index(XDocument page) =>
    (page.Root!.Elements(one + "Outline").FirstOrDefault()?.Descendants(one + "OE") ?? [])
        .Where(o => o.Attribute("objectID") is not null)
        .GroupBy(o => (string)o.Attribute("objectID")!)
        .ToDictionary(g => g.Key, g => g.First());

string? Attr(XElement e, string name) => (string?)e.Attribute(name);

string RawT(XElement oe) => string.Join("\n", oe.Elements(one + "T").Select(t => t.Value));

string PlainText(XElement oe)
{
    var raw = RawT(oe);
    try
    {
        return string.Concat(XElement.Parse("<x>" + raw.Replace("&nbsp;", " ") + "</x>").DescendantNodes().OfType<XText>().Select(x => x.Value));
    }
    catch (System.Xml.XmlException)
    {
        return System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]+>", "");
    }
}

// Formatting signature: OE attributes that carry style, its Tag/List elements, and the raw T markup (spans and styles).
string Format(XElement oe) => string.Join("|",
    Attr(oe, "quickStyleIndex"), Attr(oe, "style"), Attr(oe, "alignment"),
    string.Join(",", oe.Elements(one + "Tag").Select(t => $"{Attr(t, "index")}:{Attr(t, "completed")}")),
    string.Join(",", oe.Elements(one + "List").Select(l => l.ToString(SaveOptions.DisableFormatting))),
    RawT(oe));

void Save(string name, XDocument doc)
{
    var path = Path.Combine(outDir!, name);
    doc.Save(path);
    Emit("saved", new { file = Path.GetFullPath(path) });
}

static string Hr(Exception ex) => "0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture);
