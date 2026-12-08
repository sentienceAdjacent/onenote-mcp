using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OneNoteMcp.Xml;

/// <summary>An <c>update_page_elements</c> edit's kind (spine AD-7 Element edits).</summary>
public enum ElementEditOp
{
    /// <summary>An OE's attributes and content, replaced by one OE; its nested OEs are kept as read.</summary>
    Replace,

    /// <summary>An OE before an OE, or a row before a row.</summary>
    InsertBefore,

    /// <summary>An OE after an OE, or a row after a row.</summary>
    InsertAfter,

    /// <summary>An OE as the last child of an Outline, an OE or a cell; a row as the last of a table.</summary>
    Append,

    /// <summary>An OE with its nested OEs (a table's own OE removes the table), or a row.</summary>
    Remove,
}

/// <summary>
/// One edit as the caller sent it: <see cref="Op"/>, <see cref="Target"/> (an <c>objectID</c>) and, for every op but
/// <see cref="ElementEditOp.Remove"/>, <see cref="Xml"/>: one <c>one:OE</c> or <c>one:Row</c> that declares the 2013
/// namespace itself. A null op or target is refused (<see cref="ElementEditProblemKind.MissingOp"/>,
/// <see cref="ElementEditProblemKind.MissingTarget"/>).
/// </summary>
public sealed record ElementEdit(ElementEditOp? Op, string? Target, string? Xml = null);

/// <summary>What <see cref="ElementEdits"/> refused, before COM (spine AD-7 Element edits, AD-9).</summary>
public enum ElementEditProblemKind
{
    /// <summary>The call sends no edit (<c>InvalidArgument</c>).</summary>
    NoEdits,

    /// <summary>An edit without an <c>op</c> (<c>InvalidArgument</c>).</summary>
    MissingOp,

    /// <summary>An edit without a <c>target</c> (<c>InvalidArgument</c>).</summary>
    MissingTarget,

    /// <summary>An edit whose op takes <c>xml</c> sent none (<c>InvalidArgument</c>).</summary>
    MissingXml,

    /// <summary>A <c>remove</c> sent <c>xml</c>, which it doesn't take (<c>InvalidArgument</c>).</summary>
    XmlOnRemove,

    /// <summary>The fragment has a DOCTYPE (<c>InvalidXml</c>).</summary>
    FragmentDoctype,

    /// <summary>The fragment isn't well-formed XML with one root element: broken, empty, several roots, or a prefix it doesn't declare (<c>InvalidXml</c>).</summary>
    FragmentNotXml,

    /// <summary>The fragment's root isn't a <c>one:OE</c> or <c>one:Row</c> in the 2013 namespace (<c>InvalidXml</c>).</summary>
    FragmentRoot,

    /// <summary>A replacing fragment's root binds a prefix of the page to another namespace (<c>InvalidXml</c>).</summary>
    FragmentNamespace,

    /// <summary>The fragment holds an <c>objectID</c> other than a replaced OE's own on its root (<c>InvalidArgument</c>).</summary>
    SentObjectId,

    /// <summary>A replacing OE holds <c>one:OEChildren</c> (<c>InvalidArgument</c>; nested lines go in with <c>append</c>).</summary>
    ReplaceNestedLines,

    /// <summary>The target isn't on the page step 3 read (<c>UnknownObjectId</c>).</summary>
    UnknownTarget,

    /// <summary>The target, or the fragment, is the wrong kind of element for the op (<c>InvalidArgument</c>).</summary>
    WrongKind,

    /// <summary>The target is in the page title (<c>InvalidArgument</c>).</summary>
    InTitle,

    /// <summary>A table's own OE, named for <c>replace</c> (<c>InvalidArgument</c>; edit its rows and cells).</summary>
    ReplaceTableOe,

    /// <summary>A second <c>replace</c> or <c>remove</c> on one target (<c>InvalidArgument</c>).</summary>
    TwoEdits,

    /// <summary>An edit on an element an earlier edit removed, or inside one (<c>InvalidArgument</c>).</summary>
    UnderRemoved,

    /// <summary>Removing an Outline's last OE (<c>InvalidArgument</c>; delete the box with <c>delete_page_content</c>).</summary>
    EmptyOutline,

    /// <summary>Removing a cell's last OE (<c>InvalidArgument</c>; replace it with an empty line).</summary>
    EmptyCell,

    /// <summary>Removing a table's last row (<c>InvalidArgument</c>; remove the table's own OE).</summary>
    LastRow,

    /// <summary>A new row whose cell count isn't its table's column count (<c>InvalidArgument</c>).</summary>
    CellCount,
}

/// <summary>
/// One refusal: its kind, the index of the edit in the call's <c>edits</c> array (from 0; -1 for the call as a whole),
/// the edit's target, and for <see cref="ElementEditProblemKind.CellCount"/> the counts. IDs and counts only (AD-9).
/// </summary>
public sealed record ElementEditProblem(ElementEditProblemKind Kind, int Edit, string? ObjectId = null, int? Expected = null, int? Actual = null);

/// <summary>One step of an <see cref="ElementPosition"/>: an element's local name and its index among its parent's child elements of that name.</summary>
public sealed record ElementStep(string Name, int Index);

/// <summary>Where an inserted element sits in the XML sent: its Outline's <c>objectID</c>, then the steps down from it.</summary>
public sealed record ElementPosition(string OutlineId, IReadOnlyList<ElementStep> Steps);

/// <summary>
/// The rebuilt page (<see cref="PageXml"/>: the read root's prefix and namespace declarations, the page's <c>ID</c>, and only the
/// touched Outlines, each byte outside the edits as read), the OEs it removes (a removed row's cells' top OEs included), the
/// elements whose basis hash the call must match (<see cref="HashTargets"/>: each replaced or removed OE, a removed row's cells'
/// top OEs), one <see cref="ElementPosition"/> per inserting edit in edit order (null when a later edit removed what it went
/// into, so it isn't sent), and the elements of step 3's read the
/// result's basis is anchored on (<see cref="AnchorIds"/>: each replaced OE, and the nearest hashed element above each
/// removed one).
/// </summary>
public sealed record ElementEditsResult(
    string PageXml,
    IReadOnlyList<string> RemovedObjectIds,
    IReadOnlyList<string> HashTargets,
    IReadOnlyList<ElementPosition?> Inserted,
    IReadOnlyList<string> AnchorIds);

/// <summary><see cref="ElementEdits.Apply"/>'s outcome: a problem, or the rebuilt page.</summary>
public sealed record ElementEditsOutcome(ElementEditProblem? Problem, ElementEditsResult? Result);

/// <summary>An inserted element found in the read-back: its <c>objectID</c>, and its descendants' in document order.</summary>
public sealed record LocatedElement(string ObjectId, IReadOnlyList<string> DescendantIds);

/// <summary>
/// <c>update_page_elements</c>'s rebuild (spine AD-7 Element edits, AD-17): the edits are applied in order to step 3's read,
/// all or none, and each touched Outline is rebuilt whole from that read by text span (<see cref="ElementSpans"/>), never
/// re-serialised: every byte outside an edit stays as read, so the whole-Outline rule holds by construction and an OE
/// another writer added before the lock is kept. Fragments are spliced in as sent (only a replaced OE's root gains its
/// target's <c>objectID</c> when it has none). No COM and no messages: Core turns the problems into errors (AD-9).
/// </summary>
public static class ElementEdits
{
    /// <summary>
    /// The checks that need no page: each edit has an op and a target; <c>xml</c> exactly when the op takes it; the fragment
    /// parses with DTDs prohibited and has one <c>one:OE</c> or <c>one:Row</c> root in the 2013 namespace; a <c>replace</c>
    /// sends an OE without <c>one:OEChildren</c>; and no <c>objectID</c> in a fragment but a replaced OE's own on its root.
    /// The first problem, in edit order; null when none.
    /// </summary>
    public static ElementEditProblem? CheckShape(IReadOnlyList<ElementEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0)
        {
            return new ElementEditProblem(ElementEditProblemKind.NoEdits, -1);
        }

        for (var i = 0; i < edits.Count; i++)
        {
            if (Shape(edits[i], i).Problem is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    /// <summary>
    /// Applies <paramref name="edits"/> to <paramref name="readXml"/> (step 3's piBasic read of page <paramref name="pageId"/>)
    /// and rebuilds the touched Outlines. Throws <see cref="OneNoteXmlException"/> only when the read can't be read.
    /// </summary>
    public static ElementEditsOutcome Apply(string readXml, string pageId, IReadOnlyList<ElementEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(readXml);
        ArgumentNullException.ThrowIfNull(edits);
        if (CheckShape(edits) is { } shapeProblem)
        {
            return new ElementEditsOutcome(shapeProblem, null);
        }

        var tree = ElementSpans.Page(readXml);
        var plan = new Plan(tree);
        for (var i = 0; i < edits.Count; i++)
        {
            var (fragment, _) = Shape(edits[i], i);
            if (plan.Add(edits[i], fragment, i) is { } problem)
            {
                return new ElementEditsOutcome(problem, null);
            }
        }

        return new ElementEditsOutcome(null, plan.Build(pageId ?? string.Empty));
    }

    /// <summary>
    /// The inserted elements in <paramref name="afterXml"/>, the read-back, by position: for each, its <c>objectID</c> and
    /// its descendants' (a row's cells and their OEs, an OE's nested OEs), in document order; null when the position holds
    /// no element with an <c>objectID</c>. Throws <see cref="OneNoteXmlException"/> when the XML can't be read.
    /// </summary>
    public static IReadOnlyList<LocatedElement?> Locate(string afterXml, IReadOnlyList<ElementPosition?> positions)
    {
        ArgumentNullException.ThrowIfNull(afterXml);
        ArgumentNullException.ThrowIfNull(positions);
        var after = OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page");
        var outlines = Outlines(after);
        return [.. positions.Select(position =>
            position is not null
            && outlines.TryGetValue(position.OutlineId, out var outline)
            && Resolve(outline, position.Steps) is { } found
            && ObjectId(found) is { } id
                ? new LocatedElement(id, [.. found.Descendants().Select(ObjectId).OfType<string>()])
                : null)];
    }

    /// <summary>
    /// Every element with an <c>objectID</c> in a sent Outline of <paramref name="sentXml"/> whose element at the same
    /// position in <paramref name="afterXml"/> (same kind) has another <c>objectID</c>: old to new, in document order
    /// (spine AD-7, #295 plan D3). Throws <see cref="OneNoteXmlException"/> when either XML can't be read.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReplacedIds(string sentXml, string afterXml)
    {
        ArgumentNullException.ThrowIfNull(sentXml);
        ArgumentNullException.ThrowIfNull(afterXml);
        var sent = OneNoteXml.RequireRoot(OneNoteXml.Parse(sentXml), "Page");
        var after = OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page");
        var outlines = Outlines(after);
        var replaced = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var outline in sent.Elements(OneNoteXml.One + "Outline"))
        {
            if (ObjectId(outline) is not { } outlineId || !outlines.TryGetValue(outlineId, out var back))
            {
                continue;
            }

            foreach (var element in outline.Descendants())
            {
                if (ObjectId(element) is { } oldId
                    && Resolve(back, PathOf(element, outline)) is { } found
                    && found.Name == element.Name
                    && ObjectId(found) is { } newId
                    && !string.Equals(oldId, newId, StringComparison.Ordinal))
                {
                    replaced.TryAdd(oldId, newId);
                }
            }
        }

        return replaced;
    }

    /// <summary>
    /// The <c>objectID</c>s of <paramref name="afterXml"/> a result's basis carries (spine AD-17): each of
    /// <paramref name="anchors"/>, each of <paramref name="newRoots"/> with its descendants, and every OE and Outline above
    /// them, in document order; IDs not found are skipped. Throws <see cref="OneNoteXmlException"/> when the XML can't be read.
    /// </summary>
    public static IReadOnlySet<string> ResultIds(string afterXml, IEnumerable<string> anchors, IEnumerable<string> newRoots)
    {
        ArgumentNullException.ThrowIfNull(afterXml);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(newRoots);
        var after = OneNoteXml.RequireRoot(OneNoteXml.Parse(afterXml), "Page");
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in after.Descendants())
        {
            if (ObjectId(element) is { } id)
            {
                byId.TryAdd(id, element);
            }
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        void WithAncestors(XElement element)
        {
            foreach (var e in element.AncestorsAndSelf())
            {
                if (ObjectId(e) is { } id)
                {
                    ids.Add(id);
                }
            }
        }

        foreach (var anchor in anchors)
        {
            if (byId.TryGetValue(anchor, out var element))
            {
                WithAncestors(element);
            }
        }

        foreach (var root in newRoots)
        {
            if (byId.TryGetValue(root, out var element))
            {
                WithAncestors(element);
                foreach (var id in element.Descendants().Select(ObjectId).OfType<string>())
                {
                    ids.Add(id);
                }
            }
        }

        return ids;
    }

    private static string? ObjectId(XElement? element) => (string?)element?.Attribute("objectID") is { Length: > 0 } id ? id : null;

    private static Dictionary<string, XElement> Outlines(XElement page)
    {
        var outlines = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var outline in page.Elements(OneNoteXml.One + "Outline"))
        {
            if (ObjectId(outline) is { } id)
            {
                outlines.TryAdd(id, outline);
            }
        }

        return outlines;
    }

    private static string StepName(XElement element) =>
        element.Name.Namespace == OneNoteXml.One ? element.Name.LocalName : "#" + element.Name.LocalName;

    private static List<ElementStep> PathOf(XElement element, XElement outline)
    {
        var steps = new List<ElementStep>();
        for (var e = element; e is not null && e != outline; e = e.Parent)
        {
            steps.Add(new ElementStep(StepName(e), e.ElementsBeforeSelf().Count(s => s.Name == e.Name)));
        }

        steps.Reverse();
        return steps;
    }

    private static XElement? Resolve(XElement outline, IReadOnlyList<ElementStep> steps)
    {
        var current = outline;
        foreach (var step in steps)
        {
            current = current.Elements().Where(e => StepName(e) == step.Name).Skip(step.Index).FirstOrDefault();
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>One edit's fragment as sent: the root element's text (prolog and anything after the root dropped) and the offsets the splice needs.</summary>
    private sealed record Fragment(
        string Text,
        string QName,
        string LocalName,
        int StartTagEnd,
        int EndTagStart,
        int? LinkedNoteStart,
        bool HasRootObjectId,
        int Cells,
        IReadOnlyDictionary<string, string> Declarations)
    {
        public bool SelfClosing => EndTagStart < 0;
    }

    private static (Fragment? Fragment, ElementEditProblem? Problem) Shape(ElementEdit edit, int index)
    {
        if (edit is null || edit.Op is not { } op)
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.MissingOp, index, edit?.Target));
        }

        if (string.IsNullOrEmpty(edit.Target))
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.MissingTarget, index));
        }

        if (op == ElementEditOp.Remove)
        {
            return edit.Xml is null ? (null, null) : (null, new ElementEditProblem(ElementEditProblemKind.XmlOnRemove, index, edit.Target));
        }

        if (string.IsNullOrEmpty(edit.Xml))
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.MissingXml, index, edit.Target));
        }

        var (fragment, kind, otherIds, rootId, nestedLines) = Parse(edit.Xml);
        if (fragment is null)
        {
            return (null, new ElementEditProblem(kind, index, edit.Target));
        }

        if (otherIds || (rootId is not null && (op != ElementEditOp.Replace || !string.Equals(rootId, edit.Target, StringComparison.Ordinal))))
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.SentObjectId, index, edit.Target));
        }

        if (op == ElementEditOp.Replace && fragment.LocalName != "OE")
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.WrongKind, index, edit.Target));
        }

        if (op == ElementEditOp.Replace && nestedLines)
        {
            return (null, new ElementEditProblem(ElementEditProblemKind.ReplaceNestedLines, index, edit.Target));
        }

        return (fragment, null);
    }

    private static (Fragment? Fragment, ElementEditProblemKind Problem, bool OtherIds, string? RootId, bool NestedLines) Parse(string xml)
    {
        if (OneNoteXml.HasDoctype(xml))
        {
            return (null, ElementEditProblemKind.FragmentDoctype, false, null, false);
        }

        var positions = new XmlPositions(xml);
        int rootStart = -1, rootEnd = -1, startTagEnd = -1, endTagStart = -1, cells = 0;
        int? linkedNote = null;
        string qname = string.Empty, local = string.Empty, ns = string.Empty;
        string? rootId = null;
        var otherIds = false;
        var nestedLines = false;
        var declarations = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), XmlPositions.ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    var start = positions.StartTagStart(reader);
                    var id = reader.GetAttribute("objectID");
                    if (reader.Depth == 0)
                    {
                        rootStart = start;
                        qname = reader.Name;
                        local = reader.LocalName;
                        ns = reader.NamespaceURI;
                        rootId = string.IsNullOrEmpty(id) ? null : id;
                        startTagEnd = positions.StartTagEnd(start);
                        if (reader.MoveToFirstAttribute())
                        {
                            do
                            {
                                if (reader.Name.StartsWith("xmlns:", StringComparison.Ordinal))
                                {
                                    declarations[reader.Name] = reader.Value;
                                }
                            }
                            while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }

                        if (reader.IsEmptyElement)
                        {
                            rootEnd = startTagEnd;
                        }
                    }
                    else
                    {
                        otherIds |= !string.IsNullOrEmpty(id);
                        if (reader.Depth == 1 && reader.NamespaceURI == OneNoteXml.Namespace2013)
                        {
                            switch (reader.LocalName)
                            {
                                case "OEChildren":
                                    nestedLines = true;
                                    break;
                                case "LinkedNote":
                                    linkedNote ??= start;
                                    break;
                                case "Cell":
                                    cells++;
                                    break;
                            }
                        }
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
                {
                    rootEnd = positions.EndTagEnd(reader);
                    endTagStart = xml.LastIndexOf('<', rootEnd - 1);
                }
            }
        }
        catch (XmlException)
        {
            return (null, ElementEditProblemKind.FragmentNotXml, false, null, false);
        }
        catch (OneNoteXmlException)
        {
            return (null, ElementEditProblemKind.FragmentNotXml, false, null, false);
        }

        if (rootStart < 0 || rootEnd < 0)
        {
            return (null, ElementEditProblemKind.FragmentNotXml, false, null, false);
        }

        if (ns != OneNoteXml.Namespace2013 || local is not ("OE" or "Row"))
        {
            return (null, ElementEditProblemKind.FragmentRoot, false, null, false);
        }

        var fragment = new Fragment(
            xml[rootStart..rootEnd],
            qname,
            local,
            startTagEnd - rootStart,
            endTagStart < 0 ? -1 : endTagStart - rootStart,
            linkedNote - rootStart,
            rootId is not null,
            cells,
            declarations);
        return (fragment, default, otherIds, rootId, nestedLines);
    }

    /// <summary>The edits applied so far, over the read's span tree, and the rebuild they make.</summary>
    private sealed class Plan(SpanTree tree)
    {
        private readonly Dictionary<SpanNode, (Fragment Fragment, string Target)> replaced = [];
        private readonly HashSet<SpanNode> removed = [];
        private readonly HashSet<SpanNode> dropped = [];
        private readonly Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> before = [];
        private readonly Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> after = [];
        private readonly Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> appended = [];
        private readonly Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> wrapped = [];
        private readonly HashSet<SpanNode> dirty = [];
        private readonly HashSet<SpanNode> outlines = [];
        private readonly HashSet<SpanNode> replacedOrRemoved = [];
        private readonly List<string> removedIds = [];
        private readonly List<string> hashTargets = [];
        private readonly List<string> anchors = [];
        private readonly List<int> insertingEdits = [];
        private readonly XmlPositions positions = new(tree.Text);

        public ElementEditProblem? Add(ElementEdit edit, Fragment? fragment, int index)
        {
            var target = edit.Target!;
            ElementEditProblem Problem(ElementEditProblemKind kind) => new(kind, index, target);
            var node = target.StartsWith('/') ? null : tree.Find(target);
            if (node is null || node.Parent is null)
            {
                return Problem(ElementEditProblemKind.UnknownTarget);
            }

            if (Ancestors(node).Any(a => a.OneLocalName == "Title"))
            {
                return Problem(ElementEditProblemKind.InTitle);
            }

            var outline = AncestorsAndSelf(node).FirstOrDefault(a => a.OneLocalName == "Outline" && a.Parent == tree.Root);
            if (outline is null)
            {
                return Problem(ElementEditProblemKind.WrongKind);
            }

            if (AncestorsAndSelf(node).Any(removed.Contains))
            {
                return Problem(ElementEditProblemKind.UnderRemoved);
            }

            var op = edit.Op!.Value;
            var problem = op switch
            {
                ElementEditOp.Replace => Replace(node, fragment!, target, Problem),
                ElementEditOp.InsertBefore or ElementEditOp.InsertAfter => Insert(node, fragment!, index, op == ElementEditOp.InsertBefore, Problem),
                ElementEditOp.Append => Append(node, fragment!, index, Problem),
                _ => Remove(node, target, Problem),
            };
            if (problem is null)
            {
                outlines.Add(outline);
            }

            return problem;
        }

        private ElementEditProblem? Replace(SpanNode node, Fragment fragment, string target, Func<ElementEditProblemKind, ElementEditProblem> problem)
        {
            if (node.OneLocalName != "OE")
            {
                return problem(ElementEditProblemKind.WrongKind);
            }

            if (node.Children.Any(c => c.OneLocalName == "Table"))
            {
                return problem(ElementEditProblemKind.ReplaceTableOe);
            }

            if (!replacedOrRemoved.Add(node))
            {
                return problem(ElementEditProblemKind.TwoEdits);
            }

            // The page's own prefixes must keep their meaning inside the replaced OE, where its nested OEs stay as read.
            foreach (var (name, uri) in fragment.Declarations)
            {
                if (tree.Namespaces.TryGetValue(name, out var pageUri) && !string.Equals(pageUri, uri, StringComparison.Ordinal))
                {
                    replacedOrRemoved.Remove(node);
                    return problem(ElementEditProblemKind.FragmentNamespace);
                }
            }

            replaced[node] = (fragment, target);
            hashTargets.Add(target);
            anchors.Add(target);
            MarkDirty(node);
            return null;
        }

        private ElementEditProblem? Insert(SpanNode node, Fragment fragment, int index, bool isBefore, Func<ElementEditProblemKind, ElementEditProblem> problem)
        {
            if (!((node.OneLocalName == "OE" && fragment.LocalName == "OE") || (node.OneLocalName == "Row" && fragment.LocalName == "Row")))
            {
                return problem(ElementEditProblemKind.WrongKind);
            }

            if (fragment.LocalName == "Row" && CellCount(node.Parent!, fragment) is { } cellProblem)
            {
                return cellProblem with { Edit = index, ObjectId = node.Ref };
            }

            Add(isBefore ? before : after, node, fragment, index);
            insertingEdits.Add(index);
            MarkDirty(node.Parent!);
            return null;
        }

        private ElementEditProblem? Append(SpanNode node, Fragment fragment, int index, Func<ElementEditProblemKind, ElementEditProblem> problem)
        {
            if (node.OneLocalName == "Table" && fragment.LocalName == "Row")
            {
                if (CellCount(node, fragment) is { } cellProblem)
                {
                    return cellProblem with { Edit = index, ObjectId = node.Ref };
                }

                Add(appended, node, fragment, index);
                insertingEdits.Add(index);
                MarkDirty(node);
                return null;
            }

            if (node.OneLocalName is not ("Outline" or "OE" or "Cell") || fragment.LocalName != "OE")
            {
                return problem(ElementEditProblemKind.WrongKind);
            }

            if (node.Children.LastOrDefault(c => c.OneLocalName == "OEChildren" && !dropped.Contains(c)) is { } list)
            {
                Add(appended, list, fragment, index);
                MarkDirty(list);
            }
            else
            {
                // An OE with no nested lines yet (or, defensively, any container without a list): a new list around it.
                Add(wrapped, node, fragment, index);
                MarkDirty(node);
            }

            insertingEdits.Add(index);

            return null;
        }

        private ElementEditProblem? Remove(SpanNode node, string target, Func<ElementEditProblemKind, ElementEditProblem> problem)
        {
            if (node.OneLocalName == "Row")
            {
                var table = node.Parent!;
                if (Lines(table, "Row") - 1 <= 0)
                {
                    return problem(ElementEditProblemKind.LastRow);
                }

                if (!replacedOrRemoved.Add(node))
                {
                    return problem(ElementEditProblemKind.TwoEdits);
                }

                removed.Add(node);
                foreach (var oe in CellTopOes(node))
                {
                    removedIds.Add(oe.Ref);
                    hashTargets.Add(oe.Ref);
                }

                AnchorAbove(node);
                MarkDirty(table);
                return null;
            }

            if (node.OneLocalName != "OE" || node.Parent is not { OneLocalName: "OEChildren" } list)
            {
                return problem(ElementEditProblemKind.WrongKind);
            }

            if (replacedOrRemoved.Contains(node))
            {
                return problem(ElementEditProblemKind.TwoEdits);
            }

            var owner = list.Parent!;
            if (Lines(list, "OE", "HTMLBlock") - 1 <= 0 && owner.OneLocalName != "OE")
            {
                var others = owner.Children.Any(c => c != list && c.OneLocalName == "OEChildren" && !dropped.Contains(c) && Lines(c, "OE", "HTMLBlock") > 0);
                if (!others)
                {
                    return problem(owner.OneLocalName == "Cell" ? ElementEditProblemKind.EmptyCell : ElementEditProblemKind.EmptyOutline);
                }
            }

            replacedOrRemoved.Add(node);
            removed.Add(node);
            removedIds.Add(target);
            hashTargets.Add(target);
            if (Lines(list, "OE", "HTMLBlock") == 0)
            {
                // XSD: a one:OEChildren holds at least one line. Under an OE it simply goes; under an Outline or a cell
                // another list still holds lines (checked above).
                dropped.Add(list);
            }

            AnchorAbove(node);
            MarkDirty(list);
            return null;
        }

        /// <summary>A new row has one cell per column: the table's one:Column count, else its first row's cells.</summary>
        private static ElementEditProblem? CellCount(SpanNode table, Fragment fragment)
        {
            var columns = table.Children.FirstOrDefault(c => c.OneLocalName == "Columns") is { } cols
                ? cols.Children.Count(c => c.OneLocalName == "Column")
                : table.Children.FirstOrDefault(c => c.OneLocalName == "Row")?.Children.Count(c => c.OneLocalName == "Cell") ?? 0;
            return fragment.Cells == columns ? null : new ElementEditProblem(ElementEditProblemKind.CellCount, 0, null, columns, fragment.Cells);
        }

        /// <summary>The lines a container holds now: its read children of those names not removed, plus what was inserted beside them or appended.</summary>
        private int Lines(SpanNode container, params string[] names)
        {
            var count = appended.TryGetValue(container, out var added) ? added.Count : 0;
            foreach (var child in container.Children)
            {
                if (child.OneLocalName is { } name && names.Contains(name))
                {
                    count += (removed.Contains(child) ? 0 : 1)
                        + (before.TryGetValue(child, out var b) ? b.Count : 0)
                        + (after.TryGetValue(child, out var a) ? a.Count : 0);
                }
            }

            return count;
        }

        private static IEnumerable<SpanNode> CellTopOes(SpanNode row) =>
            row.Children.Where(c => c.OneLocalName == "Cell")
                .SelectMany(c => c.Children.Where(l => l.OneLocalName == "OEChildren"))
                .SelectMany(l => l.Children.Where(o => o.OneLocalName == "OE" && !o.Ref.StartsWith('/')));

        /// <summary>The nearest hashed element above a removed one (an OE or the Outline), for the result's basis.</summary>
        private void AnchorAbove(SpanNode node)
        {
            if (Ancestors(node).FirstOrDefault(a => a.HashId is not null) is { HashId: { } id })
            {
                anchors.Add(id);
            }
        }

        private static void Add(Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> map, SpanNode node, Fragment fragment, int index)
        {
            if (!map.TryGetValue(node, out var list))
            {
                map[node] = list = [];
            }

            list.Add((fragment, index));
        }

        private void MarkDirty(SpanNode node)
        {
            for (SpanNode? n = node; n is not null && dirty.Add(n); n = n.Parent)
            {
            }
        }

        private static IEnumerable<SpanNode> Ancestors(SpanNode node)
        {
            for (var n = node.Parent; n is not null; n = n.Parent)
            {
                yield return n;
            }
        }

        private static IEnumerable<SpanNode> AncestorsAndSelf(SpanNode node) => [node, .. Ancestors(node)];

        public ElementEditsResult Build(string pageId)
        {
            var text = tree.Text;
            var rootName = tree.Root.Element ?? "one:Page";
            var prefix = rootName.Contains(':', StringComparison.Ordinal) ? rootName[..rootName.IndexOf(':', StringComparison.Ordinal)] + ":" : string.Empty;
            var builder = new StringBuilder();
            builder.Append('<').Append(rootName);
            foreach (var (name, uri) in tree.Namespaces)
            {
                builder.Append(' ').Append(name).Append("=\"").Append(Escape(uri)).Append('"');
            }

            builder.Append(" ID=\"").Append(Escape(pageId)).Append("\">");
            var starts = new Dictionary<int, int>();
            foreach (var outline in tree.Root.Children.Where(outlines.Contains))
            {
                Emit(outline, builder, starts, prefix);
            }

            builder.Append("</").Append(rootName).Append('>');
            var xml = builder.ToString();

            // Each inserted root's position, from the rebuilt text's own spans.
            var spans = ElementSpans.Page(xml);
            var byStart = spans.Nodes.Where(n => n.Parent is not null).ToDictionary(n => n.Start);
            var inserted = new List<ElementPosition?>();
            foreach (var edit in insertingEdits)
            {
                if (!starts.TryGetValue(edit, out var start))
                {
                    inserted.Add(null);
                    continue;
                }

                var node = byStart[start];
                var steps = new List<ElementStep>();
                SpanNode n = node;
                while (n.Parent is { } parent && parent.Parent is not null)
                {
                    steps.Add(new ElementStep(SpanStepName(n), parent.Children.Take(n.IndexInParent).Count(s => SpanStepName(s) == SpanStepName(n))));
                    n = parent;
                }

                steps.Reverse();
                inserted.Add(new ElementPosition(n.Ref, steps));
            }

            return new ElementEditsResult(
                xml,
                [.. removedIds.Distinct(StringComparer.Ordinal)],
                [.. hashTargets.Distinct(StringComparer.Ordinal)],
                inserted,
                [.. anchors.Distinct(StringComparer.Ordinal)]);
        }

        private static string SpanStepName(SpanNode node) => node.OneLocalName ?? "#" + LocalPart(node.Element ?? string.Empty);

        private static string LocalPart(string qname) => qname.Contains(':', StringComparison.Ordinal) ? qname[(qname.IndexOf(':', StringComparison.Ordinal) + 1)..] : qname;

        private void Emit(SpanNode node, StringBuilder builder, Dictionary<int, int> starts, string prefix)
        {
            var text = tree.Text;
            if (replaced.TryGetValue(node, out var replacement))
            {
                EmitReplaced(node, replacement.Fragment, replacement.Target, builder, starts, prefix);
                return;
            }

            if (!dirty.Contains(node))
            {
                builder.Append(text, node.Start, node.Length);
                return;
            }

            var startTagEnd = positions.StartTagEnd(node.Start);
            var selfClosing = text[startTagEnd - 2] == '/';
            if (selfClosing)
            {
                // Only an append or a wrap can make an empty element dirty: open it, add, and close it by name.
                var slash = startTagEnd - 2;
                builder.Append(text, node.Start, slash - node.Start).Append('>');
                EmitAdded(node, builder, starts, prefix);
                builder.Append("</").Append(node.Element).Append('>');
                return;
            }

            builder.Append(text, node.Start, startTagEnd - node.Start);
            var cursor = startTagEnd;
            foreach (var child in node.Children)
            {
                builder.Append(text, cursor, child.Start - cursor);
                if (child.OneLocalName == "LinkedNote" && wrapped.ContainsKey(node))
                {
                    EmitWrap(node, builder, starts, prefix);
                }

                EmitList(before, child, builder, starts);
                if (!removed.Contains(child) && !dropped.Contains(child))
                {
                    Emit(child, builder, starts, prefix);
                }

                EmitList(after, child, builder, starts);
                cursor = child.End;
            }

            var endTagStart = text.LastIndexOf('<', node.End - 1);
            builder.Append(text, cursor, endTagStart - cursor);
            if (!node.Children.Any(c => c.OneLocalName == "LinkedNote"))
            {
                EmitAdded(node, builder, starts, prefix);
            }
            else
            {
                EmitList(appended, node, builder, starts);
            }

            builder.Append(text, endTagStart, node.End - endTagStart);
        }

        /// <summary>What goes before a container's end tag: appended elements, then a new list around wrapped ones.</summary>
        private void EmitAdded(SpanNode node, StringBuilder builder, Dictionary<int, int> starts, string prefix)
        {
            EmitList(appended, node, builder, starts);
            EmitWrap(node, builder, starts, prefix);
        }

        private void EmitWrap(SpanNode node, StringBuilder builder, Dictionary<int, int> starts, string prefix)
        {
            if (wrapped.TryGetValue(node, out var list))
            {
                builder.Append('<').Append(prefix).Append("OEChildren>");
                foreach (var (fragment, edit) in list)
                {
                    starts[edit] = builder.Length;
                    builder.Append(fragment.Text);
                }

                builder.Append("</").Append(prefix).Append("OEChildren>");
            }
        }

        private void EmitList(Dictionary<SpanNode, List<(Fragment Fragment, int Edit)>> map, SpanNode node, StringBuilder builder, Dictionary<int, int> starts)
        {
            if (map.TryGetValue(node, out var list))
            {
                foreach (var (fragment, edit) in list)
                {
                    starts[edit] = builder.Length;
                    builder.Append(fragment.Text);
                }
            }
        }

        /// <summary>
        /// A replaced OE: the sent start tag (with the target's objectID added when it has none), the sent content up to its
        /// one:LinkedNote, the read OE's nested lists as read (with any edits inside them), a new list for appends to it, the
        /// sent one:LinkedNote and the sent end tag.
        /// </summary>
        private void EmitReplaced(SpanNode node, Fragment fragment, string target, StringBuilder builder, Dictionary<int, int> starts, string prefix)
        {
            var sent = fragment.Text;
            var nameEnd = 1 + fragment.QName.Length;
            if (fragment.SelfClosing)
            {
                var slash = sent.LastIndexOf('/', fragment.StartTagEnd - 1);
                AppendStartTag(builder, sent[..slash], nameEnd, fragment.HasRootObjectId, target);
                builder.Append('>');
            }
            else
            {
                AppendStartTag(builder, sent[..(fragment.StartTagEnd - 1)], nameEnd, fragment.HasRootObjectId, target);
                builder.Append('>');
            }

            var contentEnd = fragment.SelfClosing ? fragment.StartTagEnd : fragment.LinkedNoteStart ?? fragment.EndTagStart;
            builder.Append(sent, fragment.StartTagEnd, contentEnd - fragment.StartTagEnd);
            foreach (var list in node.Children.Where(c => c.OneLocalName == "OEChildren" && !dropped.Contains(c)))
            {
                Emit(list, builder, starts, prefix);
            }

            EmitWrap(node, builder, starts, prefix);
            if (fragment.SelfClosing)
            {
                builder.Append("</").Append(fragment.QName).Append('>');
            }
            else
            {
                builder.Append(sent, contentEnd, sent.Length - contentEnd);
            }
        }

        private static void AppendStartTag(StringBuilder builder, string startTagWithoutClose, int nameEnd, bool hasObjectId, string target)
        {
            if (hasObjectId)
            {
                builder.Append(startTagWithoutClose);
                return;
            }

            builder.Append(startTagWithoutClose, 0, nameEnd)
                .Append(" objectID=\"").Append(Escape(target)).Append('"')
                .Append(startTagWithoutClose, nameEnd, startTagWithoutClose.Length - nameEnd);
        }

        private static string Escape(string value) =>
            value.Replace("&", "&amp;", StringComparison.Ordinal)
                .Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace("\"", "&quot;", StringComparison.Ordinal);
    }
}
