using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OneNoteMcp.Core.Access;
using OneNoteMcp.Server.Grants;
using Xunit;

namespace OneNoteMcp.Tests;

/// <summary>
/// AD-6 The form (entry 12): the in-chat permission form is a static page with a strict content security policy, one inline
/// script and one style block allowed by their sha256 hashes, computed from the embedded bytes, no inline handlers, and every
/// server value set as text.
/// </summary>
public sealed class PermissionFormTests
{
    [Fact]
    public void TheCspHashes_AreTheSha256OfTheEmbeddedScriptAndStyle()
    {
        var script = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(PermissionForm.Script)));
        var style = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(PermissionForm.Style)));

        Assert.Contains($"script-src 'sha256-{script}'", PermissionForm.Html, StringComparison.Ordinal);
        Assert.Contains($"style-src 'sha256-{style}'", PermissionForm.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("__SCRIPT_HASH__", PermissionForm.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("__STYLE_HASH__", PermissionForm.Html, StringComparison.Ordinal);
        // The served script is the embedded one, byte for byte, so the browser computes the same hash.
        Assert.Contains("<script>" + PermissionForm.Script + "</script>", PermissionForm.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void AWindowsLineEndingCheckout_ServesTheSameForm_AsAUnixOne()
    {
        // #285 (2026-12-08): the release build checks the form out with CRLF line endings. The browser reads CRLF as LF before
        // it checks a script's CSP hash, so a hash taken over CRLF text never matches and the form's script is blocked: the
        // desktop app read the form and nothing called back. The served form is built from LF text whatever the checkout did.
        var lf = PermissionForm.Template.Replace("\r\n", "\n", StringComparison.Ordinal);
        var crlf = lf.Replace("\n", "\r\n", StringComparison.Ordinal);

        Assert.Equal(PermissionForm.Serve(lf), PermissionForm.Serve(crlf));
        Assert.DoesNotContain('\r', PermissionForm.Serve(crlf));
        Assert.DoesNotContain('\r', PermissionForm.Html);
        Assert.Equal(PermissionForm.Serve(lf), PermissionForm.Html);
    }

    [Fact]
    public void TheUri_FollowsTheServedHtml_SoAChangedFormIsNeverServedFromAHostsCache()
    {
        // Hosts cache ui:// resources by URI: the Claude desktop app rendered entry 12's form for entry 13's build under the
        // old fixed URI (live check 1, 2026-12-06).
        var expected = "ui://onenote/permission-form-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PermissionForm.Html)))[..12] + ".html";

        Assert.Equal(expected, PermissionForm.Uri);
        Assert.Equal(PermissionForm.Uri, PermissionForm.UriFor(PermissionForm.Html));
        Assert.NotEqual(PermissionForm.Uri, PermissionForm.UriFor(PermissionForm.Html + " "));
        Assert.NotEqual(PermissionForm.AttributeUri, PermissionForm.Uri);
        Assert.Equal(PermissionForm.Uri, PermissionForm.Resource().ProtocolResourceTemplate.UriTemplate);
    }

    [Fact]
    public void AMissingFolder_IsAskedAbout_InTheFormAndInTheDialog_OneClick_WithTheFullPath()
    {
        // Phill, 2026-12-06 (story #255): the form keeps the place and answers again with createFolder; no row shows meanwhile.
        Assert.Contains("args.createFolder = true;", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("view.missingFolder", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("showRows(\"confirm\");", PermissionForm.Script, StringComparison.Ordinal);

        var request = ElicitationNotebookLocationPrompt.CreateFolderRequest(new MissingFolderQuestion("Recipes", @"C:\New\Deeper", @"C:\New\Deeper\Recipes"));
        Assert.StartsWith(@"The folder C:\New\Deeper doesn't exist yet. Accept creates it, with any missing folders above it, and then the new notebook in C:\New\Deeper\Recipes. Decline to create nothing.", request.Message, StringComparison.Ordinal);
        Assert.Empty(request.RequestedSchema!.Properties);
    }

    [Fact]
    public void EachKind_ShowsOnlyItsOwnRows()
    {
        // Live check 2 (2026-12-06): the delete form showed the folder row, because "label { display: block }" beat the
        // hidden attribute. The style must make hidden win.
        Assert.Matches(@"\[hidden\]\s*\{\s*display:\s*none\s*!important;\s*\}", PermissionForm.Style);

        // Every optional row starts hidden and belongs to exactly one kind in the script's ROWS table, which showRows applies
        // to all of them for each request; nothing else in the script shows or hides them.
        var startHidden = Regex.Matches(PermissionForm.Html, @"<[a-z]+ id=""(?<id>[a-zA-Z]+)""[^>]*\shidden[\s>]").Select(m => m.Groups["id"].Value).Order().ToList();
        var table = Regex.Match(PermissionForm.Script, @"var ROWS = \{(?<t>[^}]+)\};").Groups["t"].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split(':', StringSplitOptions.TrimEntries))
            .ToDictionary(p => p[0], p => p[1].Trim('"'));
        Assert.Equal(startHidden, table.Keys.Order().ToList());

        var expected = new Dictionary<string, string[]>
        {
            ["write"] = [],
            ["read"] = ["lifetimes"],
            ["delete"] = [],
            ["files"] = [],
            ["folder"] = ["folderRow", "locations"],
            ["revoke"] = [],
        };
        foreach (var (kind, rows) in expected)
        {
            Assert.Equal(rows, table.Where(r => r.Value == kind).Select(r => r.Key).Order().ToArray());
        }

        Assert.Contains("document.getElementById(id).hidden = ROWS[id] !== kind;", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("showRows(view.kind);", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(PermissionForm.Script, @"\.hidden\s*="));
    }

    [Fact]
    public void ThePolicy_DeniesByDefault_WithNoUnsafeInlineAndNoOutsideSource()
    {
        var policy = Regex.Match(PermissionForm.Html, "http-equiv=\"Content-Security-Policy\" content=\"(?<p>[^\"]+)\"").Groups["p"].Value;

        Assert.StartsWith("default-src 'none';", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("http", policy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connect-src 'none'", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePage_HasExactlyOneScript_AndOneStyleBlock_AndNoInlineHandlers()
    {
        Assert.Single(Regex.Matches(PermissionForm.Html, "<script", RegexOptions.IgnoreCase));
        Assert.Single(Regex.Matches(PermissionForm.Html, "<style", RegexOptions.IgnoreCase));
        Assert.DoesNotMatch(@"<[^>]+\son[a-z]+\s*=", PermissionForm.Html);
        Assert.DoesNotMatch(@"<[^>]+\sstyle\s*=", PermissionForm.Html);
        Assert.DoesNotContain("src=", PermissionForm.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheScript_SetsValuesAsText_NeverAsMarkup()
    {
        foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(", "new Function", "setTimeout(\"" })
        {
            Assert.DoesNotContain(sink, PermissionForm.Script, StringComparison.Ordinal);
        }

        Assert.Contains(".textContent = view.message", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("createTextNode", PermissionForm.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void TheChatLine_SaysItCameFromTheForm_AndNamesNothing()
    {
        Assert.Contains("\"Permission form: you \"", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("\"ui/message\"", PermissionForm.Script, StringComparison.Ordinal);
        // Built only from the kind and the answer: no field of the request goes into it.
        var line = Regex.Match(PermissionForm.Script, @"var chatLine = (?<t>[^;]+);").Groups["t"].Value;
        Assert.StartsWith("\"Permission form: you \"", line, StringComparison.Ordinal);
        Assert.DoesNotContain("view.", line, StringComparison.Ordinal);
        Assert.DoesNotContain("Name", line, StringComparison.Ordinal);
        // ... and what it names is from the kind alone: a fixed word per kind (entry 13), never a value from the request.
        Assert.Equal("WHAT[kind] || \"the change\"", Regex.Match(PermissionForm.Script, @"var what = (?<w>[^;]+);").Groups["w"].Value);
        var map = Regex.Match(PermissionForm.Script, @"var WHAT = \{(?<m>[^}]+)\};").Groups["m"].Value;
        var entries = map.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(7, entries.Length);
        Assert.All(entries, e => Assert.Matches("^\"?[a-zA-Z]+\"?: \"[a-z' ]+\"$", e));
        Assert.Contains("+ what +", line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheForm_SendsEachKindsAnswer_AndTakesARevokesIdFromTheToolResult()
    {
        Assert.DoesNotContain("typedName", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("args.location = checked(\"location\")", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("\"ui/notifications/tool-result\"", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("view.allowLabel", PermissionForm.Script, StringComparison.Ordinal);
        // The buttons' labels and the OneDrive folders' labels are set as text too.
        Assert.Contains(".textContent = view.allowLabel", PermissionForm.Script, StringComparison.Ordinal);
        Assert.Contains("createTextNode(\" \" + String(choices[i].title))", PermissionForm.Script, StringComparison.Ordinal);
    }

    [Fact]
    public void AHostilePathOrName_ReachesTheOtherKindsWordsAsPlainText()
    {
        var shown = DialogText.Shown("<b onmouseover=x>Page</b>", out _);
        var delete = PermissionWords.PermanentDelete(new PermanentDeleteQuestion("{P}", "page", shown, shown, @"C:\notebooks\A"), "Delete for good", "Cancel");
        var files = PermissionWords.Files(new FilePathQuestion("{P}", [@"C:\data\<script>.png"]), "Allow", "Deny");
        var folder = PermissionWords.Folder(shown, offerOneDrive: false, "Cancel", form: true);

        Assert.Contains("<b onmouseover=x>Page</b>", delete, StringComparison.Ordinal);
        Assert.Contains(@"C:\data\<script>.png", files, StringComparison.Ordinal);
        Assert.Contains("Cancel to create nothing.", folder, StringComparison.Ordinal);
        Assert.Contains("\"" + shown + "\"", folder, StringComparison.Ordinal);
        Assert.DoesNotContain("OneNoteMcp grant", folder, StringComparison.Ordinal);
    }

    [Fact]
    public void AHostileName_ReachesTheFormAsPlainText()
    {
        // DialogText.Shown cleans it; the form sets it with textContent, so markup stays text.
        var shown = DialogText.Shown("<img src=x onerror=\"window.__inj=1\"></script><b>Notebook A</b>", out _);
        var words = PermissionWords.Write(new WriteGrantQuestion("{N}", shown, @"C:\notebooks\A"), "Deny");

        Assert.Contains("<img src=x onerror='window.__inj=1'>", words, StringComparison.Ordinal);
        Assert.Contains("Deny to keep Claude from writing to it.", words, StringComparison.Ordinal);
    }
}
