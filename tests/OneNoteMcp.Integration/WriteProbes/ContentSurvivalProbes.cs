using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OneNoteMcp.Com;
using OneNoteMcp.Core;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Core.Journal;
using OneNoteMcp.Core.Results;
using OneNoteMcp.Core.Settings;
using OneNoteMcp.Core.UseCases;
using OneNoteMcp.Core.Writes;
using OneNoteMcp.Xml;
using Xunit;
using CorePageInfo = OneNoteMcp.Core.PageInfo;
using CoreScope = OneNoteMcp.Core.HierarchyScope;

namespace OneNoteMcp.Integration.WriteProbes;

/// <summary>
/// Backlog 46 (spike: does page content survive edits of real OneNote pages?). Two hitl scenarios on the hand-made pages
/// of one local throwaway notebook, named by <see cref="NotebookVariable"/> and adopted by the throwaway guard
/// (<see cref="TestNotebook.AdoptThrowawayNotebookAsync"/>; anything else is refused before any call that writes). Only
/// its section <see cref="RunSectionName"/> is read or edited; <c>Originals</c> is never touched.
/// <list type="bullet">
/// <item><c>content-survival</c>: per page, in order: a stable read (two reads), then for every Outline a resend of it
/// unchanged, a change of one OE's text, an added copy of that OE, and a delete of it; then a restore of the page's first
/// resend journal entry, and a delete of one Outline on the restored copy. Every write goes through the real use cases
/// (<see cref="UpdatePageContentUseCase"/>, <see cref="RestoreFromJournalUseCase"/>, <see cref="DeletePageContentUseCase"/>)
/// after the guard's live check, with a write grant for the throwaway in a temporary <c>settings.json</c>. One row per
/// Outline and operation: the verdict (<see cref="ContentKinds.Verdict"/>), the Outline's content kinds, the error code,
/// the warning codes and the unexpected hash changes; never page text.</item>
/// <item><c>content-snapshot</c>: read-only. Every page in Run: its <c>pageHash</c>, <c>elementHashes</c> and each OE's
/// content kinds, to <c>%LOCALAPPDATA%\OneNoteMcp-Test\probes\content-snapshots\&lt;label&gt;.json</c>, the label from
/// <see cref="SnapshotLabelVariable"/>: the before and after evidence for the headless Claude tasks.</item>
/// </list>
/// Restored copies are listed in <see cref="RestoredListFile"/> so a re-run doesn't edit them as if they were pages Phill made.
/// </summary>
public sealed partial class ContentSurvivalProbes(ITestOutputHelper output)
{
    public const string ScenarioName = "content-survival";
    public const string SnapshotScenarioName = "content-snapshot";
    public const string NotebookVariable = "ONENOTE_MCP_CONTENT_NOTEBOOK";
    public const string SnapshotLabelVariable = "ONENOTE_MCP_SNAPSHOT_LABEL";
    public const string RunSectionName = "Run";

    /// <summary>What the change and add operations append to a text, so the read-back can find it.</summary>
    public const string ChangeMarker = " cs46-edit";
    public const string AddMarker = " cs46-add";

    private const string Q = "Content survival";

    /// <summary>The objects placed directly on a page beside its Outlines (AD-17's page-level objects).</summary>
    private static readonly HashSet<string> PageLevelKinds = new(StringComparer.Ordinal) { "Image", "InkDrawing", "InsertedFile", "MediaFile" };
    private static readonly XNamespace One = OneNoteXml.Namespace2013;

    /// <summary>The page IDs this scenario's restores made, one per line, so later runs leave them out.</summary>
    internal static string RestoredListFile => Path.Combine(ProbeRecorder.ProbesDir, "content-survival-restored.txt");

    private static CancellationToken Ct => ProbeSession.Ct;

    [Fact]
    public async Task ContentSurvival()
    {
        ProbeSession.RequireScenario(ScenarioName);
        var name = RequireThrowawayName(Environment.GetEnvironmentVariable(NotebookVariable));
        using var s = new ProbeSession(ScenarioName, output, ProbeSession.ProbeCallSeconds);
        var (notebookId, sectionId) = await s.SetupAsync("setup", () => AdoptAsync(s, name));
        var tempDir = Path.Combine(Path.GetTempPath(), "onenote-mcp-content-survival", Guid.NewGuid().ToString("N"));
        try
        {
            var rig = await s.SetupAsync("setup-grant", () => Rig.StartAsync(s, notebookId, name, tempDir));
            var restored = LoadRestored();
            var all = await PagesAsync(s, sectionId);
            var pages = all.Where(p => !restored.Contains(p.Id)).ToList();
            s.Recorder.Row("setup", Q, "GetHierarchy", new { section = RunSectionName }, null, new { pages = pages.Count, restoredCopiesLeftOut = all.Count - pages.Count });

            for (var i = 0; i < pages.Count; i++)
            {
                var run = new PageRun(pages[i].Id, sectionId, string.Create(CultureInfo.InvariantCulture, $"p{i:00}"), pages[i].Level);
                await s.StepAsync($"{run.Label}-stable", () => StableAsync(s, run));
                await s.StepAsync($"{run.Label}-resend", () => ForEachOutlineAsync(s, run, "resend", o => ResendAsync(s, rig, run, o)));
                await s.StepAsync($"{run.Label}-change", () => ForEachOutlineAsync(s, run, "change", o => ChangeAsync(s, rig, run, o)));
                await s.StepAsync($"{run.Label}-add", () => ForEachOutlineAsync(s, run, "add", o => AddAsync(s, rig, run, o)));
                await s.StepAsync($"{run.Label}-delete", () => ForEachOutlineAsync(s, run, "delete", o => DeleteOeAsync(s, rig, run, o)));
                await s.StepAsync($"{run.Label}-restore", () => RestoreAsync(s, rig, run));
                await s.StepAsync($"{run.Label}-restored-delete-outline", () => DeleteOutlineAsync(s, rig, run));
            }

            s.Finish();
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task ContentSnapshot()
    {
        ProbeSession.RequireScenario(SnapshotScenarioName);
        var name = RequireThrowawayName(Environment.GetEnvironmentVariable(NotebookVariable));
        var label = RequireSnapshotLabel(Environment.GetEnvironmentVariable(SnapshotLabelVariable));
        using var s = new ProbeSession(SnapshotScenarioName, output, ProbeSession.ProbeCallSeconds);
        var (_, sectionId) = await s.SetupAsync("setup", () => AdoptAsync(s, name));
        await s.StepAsync("snapshot", async () =>
        {
            var restored = LoadRestored();
            var pages = new List<object>();
            foreach (var page in await PagesAsync(s, sectionId))
            {
                var read = await ReadAsync(s, page.Id);
                pages.Add(new
                {
                    id = page.Id,
                    name = page.Name,
                    level = page.Level,
                    restoredCopy = restored.Contains(page.Id),
                    pageHash = read.Basis.PageHash,
                    elementHashes = read.Basis.ElementHashes,
                    pageObjects = ContentKinds.PageObjects(read.Root),
                    outlines = read.Root.Elements(One + "Outline").Select(o => new
                    {
                        objectId = ProbeXml.ObjectId(o),
                        oes = o.Descendants(One + "OE").Select(oe => new { objectId = ProbeXml.ObjectId(oe), features = ContentKinds.Features(oe) }),
                    }),
                });
            }

            var folder = Path.Combine(ProbeRecorder.ProbesDir, "content-snapshots");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, label + ".json");
            var json = JsonSerializer.Serialize(new { label, takenAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), section = RunSectionName, pages }, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(path, ProbeRecorder.Redact(json), Ct);
            s.Recorder.Row("snapshot", Q, "GetPageContent", new { label }, null, new { file = Path.GetFileName(path), pages = pages.Count });
        });
        s.Finish();
    }

    // --- Pure checks (unit-tested in ContentKindsTests) -----------------------------------------------------------

    /// <summary>The notebook name, or a refusal (before anything reads or writes) unless it is a throwaway folder name.</summary>
    internal static string RequireThrowawayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException($"Refusing: set {NotebookVariable} to the local throwaway notebook's exact name.");
        }

        TestNotebookGuard.EnsureThrowawayLeaf(name);
        return name;
    }

    /// <summary>The snapshot label, or a refusal unless it is 1 to 80 letters, digits, dots, dashes or underscores (it becomes a file name).</summary>
    internal static string RequireSnapshotLabel(string? label) =>
        label is not null && SnapshotLabel().IsMatch(label)
            ? label
            : throw new InvalidOperationException($"Refusing: set {SnapshotLabelVariable} to a label of letters, digits, '.', '-' or '_' (1 to 80).");

    /// <summary>
    /// The OE an Outline's change, add and delete use: the first, in document order, whose content kinds are more than a
    /// paragraph style (<see cref="ContentKinds.IsPlain"/>), else the first OE with text, else the first OE.
    /// </summary>
    internal static XElement? PickTarget(XElement outline)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var oes = outline.Descendants(One + "OE").Where(oe => ProbeXml.ObjectId(oe) is not null).ToList();
        return oes.FirstOrDefault(oe => !ContentKinds.IsPlain(ContentKinds.Features(oe)))
            ?? oes.FirstOrDefault(oe => TextOf(oe) is not null)
            ?? oes.FirstOrDefault();
    }

    /// <summary>The OE's first own non-empty <c>one:T</c>, or null.</summary>
    internal static XElement? TextOf(XElement oe) =>
        oe.Elements(One + "T").FirstOrDefault(t => t.Value.Length > 0);

    /// <summary>The union of the content kinds of every OE in <paramref name="outline"/>.</summary>
    internal static IReadOnlyList<string> OutlineFeatures(XElement outline) =>
        [.. outline.Descendants(One + "OE").SelectMany(ContentKinds.Features).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // --- Operations -----------------------------------------------------------------------------------------------

    private static async Task StableAsync(ProbeSession s, PageRun run)
    {
        var first = await ReadAsync(s, run.PageId);
        var second = await ReadAsync(s, run.PageId);
        run.FirstRead = first.Root;
        run.Moving = ContentKinds.Moving(first.Basis.ElementHashes, second.Basis.ElementHashes);
        run.PageUnstable = first.Basis.PageHash != second.Basis.PageHash;
        run.Basis = ToCore(second.Basis);
        s.Recorder.Row($"{run.Label}-page", Q, "GetPageContent", new { page = run.Label, level = run.Level }, null, new
        {
            outlines = first.Root.Elements(One + "Outline").Count(),
            pageObjects = ContentKinds.PageObjects(first.Root),
            pageHashStable = !run.PageUnstable,
            movingKeys = run.Moving.Order(StringComparer.Ordinal),
        }, run.PageUnstable ? ContentKinds.UnstableRead : ContentKinds.Pass);

        foreach (var item in first.Root.Elements().Where(e => PageLevelKinds.Contains(e.Name.LocalName)))
        {
            s.Recorder.Row($"{run.Label}-page-object-{ProbeXml.ObjectId(item) ?? "?"}", Q, "GetPageContent", new { page = run.Label, op = "stable" }, null, new
            {
                kind = item.Name.LocalName,
                objectId = ProbeXml.ObjectId(item),
                reason = "page-level object; the matrix runs per Outline",
            }, ContentKinds.Skipped);
        }

        foreach (var outline in first.Root.Elements(One + "Outline"))
        {
            var id = ProbeXml.ObjectId(outline) ?? "?";
            var keys = ContentKinds.DescendantKeys(outline).Append(id).ToHashSet(StringComparer.Ordinal);
            var target = PickTarget(outline);
            if (target is not null)
            {
                run.Targets[id] = ProbeXml.ObjectId(target)!;
            }

            var moving = keys.Where(run.Moving.Contains).Order(StringComparer.Ordinal).ToList();
            s.Recorder.Row($"{run.Label}-stable-{id}", Q, "GetPageContent", new { page = run.Label, outline = id, op = "stable" }, null, new
            {
                features = OutlineFeatures(outline),
                oes = keys.Count - 1,
                target = target is null ? null : ProbeXml.ObjectId(target),
                targetFeatures = target is null ? null : ContentKinds.Features(target),
                movingKeys = moving,
            }, moving.Count == 0 ? ContentKinds.Pass : ContentKinds.UnstableRead);
        }
    }

    /// <summary>Runs <paramref name="op"/> on every Outline of a fresh read, after the stable read if this run skipped it.</summary>
    private static async Task ForEachOutlineAsync(ProbeSession s, PageRun run, string name, Func<string, Task> op)
    {
        if (run.FirstRead is null)
        {
            await StableAsync(s, run);
        }

        var outlines = (await ReadAsync(s, run.PageId)).Root.Elements(One + "Outline").Select(ProbeXml.ObjectId).OfType<string>().ToList();
        if (outlines.Count == 0)
        {
            s.Recorder.Row($"{run.Label}-{name}", Q, "UpdatePageContent", new { page = run.Label, op = name }, null, new { reason = "the page has no Outline" }, ContentKinds.Skipped);
            return;
        }

        foreach (var outline in outlines)
        {
            await op(outline);
        }
    }

    private static async Task ResendAsync(ProbeSession s, Rig rig, PageRun run, string outlineId)
    {
        var before = await ReadAsync(s, run.PageId);
        var outline = OutlineById(before.Root, outlineId);
        var write = await UpdateAsync(s, rig, run, LocalWriteProbes.PageOf(run.PageId, One, outline), null, "resend");
        run.FirstResendEntry ??= write.JournalEntryId;
        var after = await ReadAsync(s, run.PageId);
        var diff = ContentKinds.Diff(before.Basis.ElementHashes, after.Basis.ElementHashes, moving: run.Moving);
        var pageHashSame = before.Basis.PageHash == after.Basis.PageHash;
        Row(s, run, outlineId, "resend", outline, write, diff, after, new { pageHashSame, pageUnstable = run.PageUnstable }, pageHashSame || run.PageUnstable);
    }

    private static async Task ChangeAsync(ProbeSession s, Rig rig, PageRun run, string outlineId)
    {
        var before = await ReadAsync(s, run.PageId);
        var page = new XElement(before.Root);
        var outline = OutlineById(page, outlineId);
        var (target, repicked) = Target(run, outline);

        // A target with no text of its own (a table's OE) changes the first nested OE with text (a cell's).
        var edited = target is null ? null
            : TextOf(target) is not null ? target
            : target.Descendants(One + "OE").FirstOrDefault(oe => ProbeXml.ObjectId(oe) is not null && TextOf(oe) is not null);
        var text = edited is null ? null : TextOf(edited);
        if (target is null || edited is null || text is null)
        {
            SkippedRow(s, run, outlineId, "change", outline, target is null ? "the Outline has no OE" : "the OE has no text to change, nor any OE inside it");
            return;
        }

        var targetId = ProbeXml.ObjectId(edited)!;
        var featuresBefore = ContentKinds.Features(edited);
        var mayChange = ContentKinds.AncestorKeys(page, targetId).Append(targetId).ToHashSet(StringComparer.Ordinal);
        text.ReplaceNodes(new XCData(text.Value + ChangeMarker));
        var write = await UpdateAsync(s, rig, run, LocalWriteProbes.PageOf(run.PageId, One, outline), null, "change");
        var after = await ReadAsync(s, run.PageId);
        var diff = ContentKinds.Diff(before.Basis.ElementHashes, after.Basis.ElementHashes, mayChange, moving: run.Moving);
        var landedOe = ContentKinds.ByObjectId(after.Root, targetId);
        var markerFound = landedOe is not null && landedOe.Elements(One + "T").Any(t => t.Value.Contains(ChangeMarker, StringComparison.Ordinal));
        var featuresAfter = landedOe is null ? null : ContentKinds.Features(landedOe);
        var featuresKept = featuresAfter is not null && featuresBefore.SequenceEqual(featuresAfter);
        Row(s, run, outlineId, "change", outline, write, diff, after, new { target = ProbeXml.ObjectId(target), changedOe = targetId, nested = edited != target, repicked, markerFound, featuresKept, featuresBefore, featuresAfter }, write.Code is not null || (markerFound && featuresKept));
    }

    private static async Task AddAsync(ProbeSession s, Rig rig, PageRun run, string outlineId)
    {
        var before = await ReadAsync(s, run.PageId);
        var page = new XElement(before.Root);
        var outline = OutlineById(page, outlineId);
        var (target, repicked) = Target(run, outline);
        if (target is null)
        {
            SkippedRow(s, run, outlineId, "add", outline, "the Outline has no OE");
            return;
        }

        var targetId = ProbeXml.ObjectId(target)!;
        var featuresExpected = ContentKinds.Features(target);
        var copy = new XElement(target);
        copy.Elements(One + "OEChildren").Remove();
        foreach (var attribute in copy.DescendantsAndSelf().Attributes("objectID").ToList())
        {
            attribute.Remove();
        }

        foreach (var t in copy.Descendants(One + "T").Where(t => t.Value.Length > 0))
        {
            t.ReplaceNodes(new XCData(t.Value + AddMarker));
        }

        var added = 1 + copy.Descendants(One + "OE").Count();
        var mayChange = ContentKinds.AncestorKeys(page, targetId).ToHashSet(StringComparer.Ordinal);
        var parentKey = mayChange.Count == 0 ? null : ContentKinds.AncestorKeys(page, targetId)[0];
        target.AddAfterSelf(copy);
        var write = await UpdateAsync(s, rig, run, LocalWriteProbes.PageOf(run.PageId, One, outline), null, "add");
        var after = await ReadAsync(s, run.PageId);
        var diff = ContentKinds.Diff(before.Basis.ElementHashes, after.Basis.ElementHashes, mayChange, added: write.Code is null ? added : 0, moving: run.Moving);
        var newOe = diff.Added
            .Select(k => ContentKinds.ByObjectId(after.Root, k))
            .OfType<XElement>()
            .FirstOrDefault(e => e.Name == One + "OE" && parentKey is not null && ContentKinds.AncestorKeys(after.Root, ProbeXml.ObjectId(e)!).FirstOrDefault() == parentKey);
        var featuresGot = newOe is null ? null : ContentKinds.Features(newOe);
        var featuresSame = featuresGot is not null && featuresExpected.SequenceEqual(featuresGot);
        Row(s, run, outlineId, "add", outline, write, diff, after, new { target = targetId, repicked, newOe = newOe is null ? null : ProbeXml.ObjectId(newOe), featuresSame, featuresExpected, featuresGot }, write.Code is not null || featuresSame);
    }

    private static async Task DeleteOeAsync(ProbeSession s, Rig rig, PageRun run, string outlineId)
    {
        var before = await ReadAsync(s, run.PageId);
        var page = new XElement(before.Root);
        var outline = OutlineById(page, outlineId);
        var (target, repicked) = Target(run, outline);
        if (target is null)
        {
            SkippedRow(s, run, outlineId, "delete", outline, "the Outline has no OE");
            return;
        }

        var targetId = ProbeXml.ObjectId(target)!;
        var mustGo = ContentKinds.DescendantKeys(target).Append(targetId).ToHashSet(StringComparer.Ordinal);
        var mayChange = ContentKinds.AncestorKeys(page, targetId).ToHashSet(StringComparer.Ordinal);
        var sent = new XElement(outline);
        ContentKinds.ByObjectId(sent, targetId)!.Remove();
        var write = await UpdateAsync(s, rig, run, LocalWriteProbes.PageOf(run.PageId, One, sent), [targetId], "delete");
        var after = await ReadAsync(s, run.PageId);
        var diff = ContentKinds.Diff(before.Basis.ElementHashes, after.Basis.ElementHashes, mayChange, write.Code is null ? mustGo : null, moving: run.Moving);
        Row(s, run, outlineId, "delete", outline, write, diff, after, new { target = targetId, repicked, removedWithChildren = mustGo.Count }, landed: true);
    }

    private static async Task RestoreAsync(ProbeSession s, Rig rig, PageRun run)
    {
        var probe = $"{run.Label}-restore";
        var args = new { page = run.Label, op = "restore" };
        if (run.FirstResendEntry is null || run.FirstRead is null)
        {
            s.Recorder.Row(probe, Q, "RestoreFromJournal", args, null, new { reason = "no journal entry from this run's first resend of the page (no Outline, the resend failed, or its step was left out)" }, ContentKinds.Skipped);
            return;
        }

        await TestNotebook.EnsureTestTargetAsync(s.Gateway, run.SectionId, "RestoreFromJournal", s.Throwaways, Ct);
        var outcome = await CallAsync(() => rig.Restore.ExecuteAsync(new ToolCallContext($"cs46-{probe}"), run.FirstResendEntry, Ct));
        var newPageId = outcome.Success?.Meta.PageId;
        if (newPageId is not null)
        {
            run.RestoredPageId = newPageId;
            File.AppendAllLines(RestoredListFile, [newPageId]);
        }

        IReadOnlyList<string> differences = [];
        if (newPageId is not null)
        {
            differences = ContentKinds.ComparePages(run.FirstRead, (await ReadAsync(s, newPageId)).Root);
        }

        var warnings = outcome.Warnings;
        var verdict = ContentKinds.Verdict(outcome.Code, warnings, null, landed: newPageId is not null && differences.Count == 0);
        s.Recorder.Row(probe, Q, "RestoreFromJournal", args, outcome.Attempt, new
        {
            features = run.FirstRead.Elements(One + "Outline").SelectMany(OutlineFeatures).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            pageObjects = ContentKinds.PageObjects(run.FirstRead),
            newPage = newPageId,
            sameSection = outcome.Success?.Meta.ParentId == run.SectionId,
            warnings,
            differences,
        }, verdict);
    }

    private static async Task DeleteOutlineAsync(ProbeSession s, Rig rig, PageRun run)
    {
        var probe = $"{run.Label}-restored-delete-outline";
        if (run.RestoredPageId is not { } pageId)
        {
            s.Recorder.Row(probe, Q, "DeletePageContent", new { page = run.Label, op = "delete-outline" }, null, new { reason = "no restored copy in this run" }, ContentKinds.Skipped);
            return;
        }

        var before = await ReadAsync(s, pageId);
        var moving = ContentKinds.Moving(before.Basis.ElementHashes, (await ReadAsync(s, pageId)).Basis.ElementHashes);
        var outline = before.Root.Elements(One + "Outline").FirstOrDefault(o => ProbeXml.ObjectId(o) is not null);
        if (outline is null)
        {
            s.Recorder.Row(probe, Q, "DeletePageContent", new { page = run.Label, op = "delete-outline" }, null, new { reason = "the restored copy has no Outline" }, ContentKinds.Skipped);
            return;
        }

        var outlineId = ProbeXml.ObjectId(outline)!;
        var mustGo = ContentKinds.DescendantKeys(outline).Append(outlineId).ToHashSet(StringComparer.Ordinal);
        await TestNotebook.EnsureTestTargetAsync(s.Gateway, pageId, "DeletePageContent", s.Throwaways, Ct);
        var outcome = await CallAsync(() => rig.Delete.ExecuteAsync(new ToolCallContext($"cs46-{probe}"), pageId, outlineId, ToCore(before.Basis), Ct));
        var after = await ReadAsync(s, pageId);
        var diff = ContentKinds.Diff(before.Basis.ElementHashes, after.Basis.ElementHashes, mustGo: outcome.Code is null ? mustGo : null, moving: moving);
        s.Recorder.Row(probe, Q, "DeletePageContent", new { page = run.Label, restoredPage = pageId, outline = outlineId, op = "delete-outline" }, outcome.Attempt, new
        {
            features = OutlineFeatures(outline),
            warnings = outcome.Warnings,
            unexpected = diff.Unexpected,
            removed = diff.Removed.Count,
        }, ContentKinds.Verdict(outcome.Code, outcome.Warnings, diff));
    }

    // --- Helpers --------------------------------------------------------------------------------------------------

    private static void Row(ProbeSession s, PageRun run, string outlineId, string op, XElement outline, Outcome write, HashDiff diff, Read after, object extra, bool landed)
    {
        var basisMatchesRead = write.Code is null && run.Basis?.PageHash == after.Basis.PageHash;
        var dateMovedOnFailure = write.Code is not null && run.Basis is not null && run.Basis.LastModifiedTime != after.Basis.LastModifiedTime;
        if (write.Code is not null || write.Success?.Meta.Basis is null)
        {
            // No meta.basis came back, or the write failed: the next write uses the read-back's. A refused write can still
            // move the page's lastModifiedTime (measured 2026-12-01: InvalidXml did), so keeping the old basis would make
            // every later operation on the page a StaleWrite that says nothing about its own content.
            run.Basis = ToCore(after.Basis);
        }

        s.Recorder.Row($"{run.Label}-{op}-{outlineId}", Q, "UpdatePageContent", new { page = run.Label, outline = outlineId, op }, write.Attempt, new
        {
            features = OutlineFeatures(outline),
            warnings = write.Warnings,
            unexpected = diff.Unexpected,
            changed = diff.Changed.Count,
            added = diff.Added.Count,
            removed = diff.Removed.Count,
            basisFromResult = write.Success?.Meta.Basis is not null,
            basisMatchesRead,
            dateMovedOnFailure,
            extra,
        }, ContentKinds.Verdict(write.Code, write.Warnings, diff, landed));
    }

    private static void SkippedRow(ProbeSession s, PageRun run, string outlineId, string op, XElement outline, string reason) =>
        s.Recorder.Row($"{run.Label}-{op}-{outlineId}", Q, "UpdatePageContent", new { page = run.Label, outline = outlineId, op }, null, new { features = OutlineFeatures(outline), reason }, ContentKinds.Skipped);

    /// <summary>The run's target OE for the Outline, or a fresh pick when it is gone (<c>repicked</c>).</summary>
    private static (XElement? Target, bool Repicked) Target(PageRun run, XElement outline)
    {
        var outlineId = ProbeXml.ObjectId(outline)!;
        var had = run.Targets.TryGetValue(outlineId, out var id);
        if (had && ContentKinds.ByObjectId(outline, id!) is { } kept)
        {
            return (kept, false);
        }

        var picked = PickTarget(outline);
        if (picked is not null)
        {
            run.Targets[outlineId] = ProbeXml.ObjectId(picked)!;
        }

        return (picked, had);
    }

    private static XElement OutlineById(XElement page, string outlineId) =>
        page.Elements(One + "Outline").FirstOrDefault(o => ProbeXml.ObjectId(o) == outlineId)
            ?? throw new InvalidOperationException($"Outline {outlineId} is gone from the page.");

    /// <summary>A guarded <c>update_page_content</c> through the use case, with the run's basis; the basis follows the result.</summary>
    private static async Task<Outcome> UpdateAsync(ProbeSession s, Rig rig, PageRun run, string xml, IReadOnlyList<string>? remove, string op)
    {
        await TestNotebook.EnsureTestTargetAsync(s.Gateway, run.PageId, "UpdatePageContent", s.Throwaways, Ct);
        var outcome = await CallAsync(() => rig.Update.ExecuteAsync(new ToolCallContext($"cs46-{run.Label}-{op}"), run.PageId, xml, run.Basis, remove, Ct));
        if (outcome.Success?.Meta.Basis is { } basis)
        {
            run.Basis = ToCore(basis);
        }

        return outcome;
    }

    /// <summary>A use-case call as an <see cref="Outcome"/>. A timeout or a busy OneNote still throws, so the session stops (story 5.1).</summary>
    private static async Task<Outcome> CallAsync(Func<Task<ToolSuccess>> call)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var success = await call();
            return new Outcome(success, null, [.. success.Warnings.Select(w => w.Code)], new Attempt("ok", null, null, null, watch.ElapsedMilliseconds, null));
        }
        catch (OneNoteException ex) when (ex.Code is not (ErrorCode.Timeout or ErrorCode.ComBusy))
        {
            var hr = ex.ComHResult is { } h ? string.Create(CultureInfo.InvariantCulture, $"0x{h:x8}") : null;
            return new Outcome(null, ex.Code.ToString(), [], new Attempt("error", hr, ex.ComHResult is { } n ? HResultMap.Name(n) : null, ex.Code.ToString(), watch.ElapsedMilliseconds, ex.Message));
        }
    }

    /// <summary>The temp-copy names this run's reads returned, as the server keeps them (backlog 49).</summary>
    private static readonly IssuedPathCaches IssuedCaches = new();

    private static async Task<Read> ReadAsync(ProbeSession s, string pageId)
    {
        var xml = await s.Gateway.GetPageContentAsync(pageId, CorePageInfo.Basic, Ct);
        IssuedCaches.Remember(pageId, xml); // as get_page_content does, so a resent attachment's temp copy isn't new (backlog 49)
        return new Read(XDocument.Parse(xml).Root!, PageBasis.From(xml));
    }

    private static PageWriteBasis ToCore(PageBasis basis) => new(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes);

    private static PageWriteBasis ToCore(PageBasisResult basis) => new(basis.LastModifiedTime, basis.PageHash, basis.ElementHashes);

    private static async Task<(string NotebookId, string SectionId)> AdoptAsync(ProbeSession s, string name)
    {
        var notebookId = await s.AdoptThrowawayAsync(name)
            ?? throw new InvalidOperationException($"Refusing: no notebook named \"{name}\" is open in OneNote.");
        var sectionId = TestNotebookGuard.FindSectionId((await s.TreeAsync(notebookId, CoreScope.Sections)).ToString(), RunSectionName)
            ?? throw new InvalidOperationException($"Refusing: the notebook has no section named {RunSectionName}.");
        return (notebookId, sectionId);
    }

    private static async Task<IReadOnlyList<(string Id, string? Name, string? Level)>> PagesAsync(ProbeSession s, string sectionId) =>
        [.. (await s.TreeAsync(sectionId)).Elements(One + "Page")
            .Where(p => (string?)p.Attribute("isInRecycleBin") != "true")
            .Select(p => ((string?)p.Attribute("ID") ?? string.Empty, (string?)p.Attribute("name"), (string?)p.Attribute("pageLevel")))
            .Where(p => p.Item1.Length > 0)];

    private static HashSet<string> LoadRestored() =>
        File.Exists(RestoredListFile)
            ? File.ReadAllLines(RestoredListFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,80}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotLabel();

    private sealed record Read(XElement Root, PageBasis Basis);

    private sealed record Outcome(ToolSuccess? Success, string? Code, IReadOnlyList<string> Warnings, Attempt Attempt)
    {
        public string? JournalEntryId => Success?.Meta.JournalEntryId;
    }

    /// <summary>One page's state through its operations.</summary>
    private sealed class PageRun(string pageId, string sectionId, string label, string? level)
    {
        public string PageId { get; } = pageId;

        public string SectionId { get; } = sectionId;

        public string Label { get; } = label;

        public string? Level { get; } = level;

        public XElement? FirstRead { get; set; }

        public IReadOnlySet<string> Moving { get; set; } = new HashSet<string>();

        public bool PageUnstable { get; set; }

        public PageWriteBasis? Basis { get; set; }

        public string? FirstResendEntry { get; set; }

        public string? RestoredPageId { get; set; }

        public Dictionary<string, string> Targets { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// The use cases over the session's gateway, with a temporary <c>settings.json</c> and journal that grant writes to
    /// the throwaway only (as <c>UpdatePageContentIntegrationTests</c> does for MCP Test). Phill's settings are untouched.
    /// </summary>
    private sealed record Rig(UpdatePageContentUseCase Update, DeletePageContentUseCase Delete, RestoreFromJournalUseCase Restore)
    {
        public static async Task<Rig> StartAsync(ProbeSession s, string notebookId, string name, string tempDir)
        {
            Directory.CreateDirectory(tempDir);
            var settingsPath = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(settingsPath, """{ "schemaVersion": 1 }""");
            var store = new SettingsStore(settingsPath, Path.Combine(tempDir, "journal"));
            var self = HierarchyNode.Root(await s.Gateway.GetHierarchyAsync(notebookId, CoreScope.Self, Ct));
            Assert.Equal(name, self.Name);
            new SettingsWriter(store, TimeProvider.System).SaveWriteGrant(new NotebookGrant(
                GrantKeys.NotebookKey(self.Path), name, notebookId, Write: true, PermanentDelete: false, DateTimeOffset.UtcNow, GrantedVia.Cli));

            ComGateway gateway = s.Gateway;
            var access = new WriteAccess(gateway, store.Read);
            var pipeline = new WritePipeline(new WriteLock(), gateway, PageTextCache.WithDefaults(), store.Read, pendingWrites: LivePendingWrites.Of(gateway));
            var services = new PageWriteServices(
                gateway,
                access,
                new ReadAccess(gateway, store.Read, writer: null, TimeProvider.System),
                new PageSnapshot(gateway, new JournalStore(store.Read)),
                IssuedCaches);
            return new Rig(
                new UpdatePageContentUseCase(services, pipeline),
                new DeletePageContentUseCase(services, pipeline),
                new RestoreFromJournalUseCase(gateway, access, pipeline, store.Read));
        }
    }
}
