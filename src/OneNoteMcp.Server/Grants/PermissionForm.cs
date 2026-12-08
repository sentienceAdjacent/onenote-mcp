using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace OneNoteMcp.Server.Grants;

/// <summary>
/// The in-chat permission form (AD-6 The form): a static HTML resource, embedded in the exe, with a strict content
/// security policy: <c>default-src 'none'</c>, no <c>'unsafe-inline'</c>, and exactly one inline script and one inline
/// style block, each allowed by its sha256 hash, computed here from the embedded bytes at start, never hard-coded. The
/// policy is also sent as <c>_meta.ui.csp</c> on the <c>resources/read</c> content, with no outside domains.
/// </summary>
public static class PermissionForm
{
    /// <summary>
    /// The placeholder URI the form's tools name in their <c>McpAppUi</c> attributes (an attribute needs a constant). The
    /// server replaces it with <see cref="Uri"/> on every copy of those tools (<c>ServerSetup.CloseInputSchema</c>).
    /// </summary>
    public const string AttributeUri = "ui://onenote/permission-form.html";
    public const string ResourceName = "permission_form";
    private const string EmbeddedName = "OneNoteMcp.Server.Grants.permission-form.html";

    /// <summary>The form as embedded, with its hash placeholders and LF line endings (<see cref="Lf"/>).</summary>
    public static string Template { get; } = Lf(ReadTemplate());

    /// <summary>The one inline script's text, as served.</summary>
    public static string Script { get; } = Between(Template, "<script>", "</script>");

    /// <summary>The one inline style block's text, as served.</summary>
    public static string Style { get; } = Between(Template, "<style>", "</style>");

    /// <summary>The base64 sha256 of <see cref="Script"/>'s UTF-8 bytes.</summary>
    public static string ScriptHash { get; } = Hash(Script);

    public static string StyleHash { get; } = Hash(Style);

    /// <summary>The served HTML: the template with both hashes filled in.</summary>
    public static string Html { get; } = Serve(Template);

    /// <summary>
    /// The HTML served for <paramref name="template"/>: its line endings made LF, then both hashes filled in. A browser reads
    /// CRLF as LF before it checks an inline script's or style's CSP hash, so a hash taken over CRLF text never matches and
    /// the block is refused. The release build checks the form out with CRLF, and its form stayed blank in the desktop app
    /// (#285, 2026-12-08).
    /// </summary>
    public static string Serve(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var lf = Lf(template);
        return lf
            .Replace("__SCRIPT_HASH__", Hash(Between(lf, "<script>", "</script>")), StringComparison.Ordinal)
            .Replace("__STYLE_HASH__", Hash(Between(lf, "<style>", "</style>")), StringComparison.Ordinal);
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>
    /// The form's URI, which changes whenever the served HTML does: <c>ui://onenote/permission-form-</c>, the first 12 hex
    /// digits of the sha256 of <see cref="Html"/>'s UTF-8 bytes, and <c>.html</c>. Hosts cache a <c>ui://</c> resource by
    /// its URI: the Claude desktop app kept rendering the previous build's form under the old fixed URI (entry 13 live
    /// check 1, 2026-12-06), so a changed form must have a new URI.
    /// </summary>
    public static string Uri { get; } = UriFor(Html);

    /// <summary>The URI of a form whose served HTML is <paramref name="html"/> (<see cref="Uri"/>'s rule).</summary>
    public static string UriFor(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return "ui://onenote/permission-form-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html)))[..12] + ".html";
    }

    /// <summary>The resource, with its MCP Apps metadata: no outside domains of any kind.</summary>
    public static McpServerResource Resource()
    {
        var resource = McpServerResource.Create(
            () => new ReadResourceResult
            {
                Contents =
                [
                    new TextResourceContents
                    {
                        Uri = Uri,
                        MimeType = McpApps.HtmlMimeType,
                        Text = Html,
                        Meta = new JsonObject { ["ui"] = new JsonObject { ["csp"] = EmptyCsp() } },
                    },
                ],
            },
            new McpServerResourceCreateOptions
            {
                UriTemplate = Uri,
                Name = ResourceName,
                MimeType = McpApps.HtmlMimeType,
                Description = "The OneNote permission form shown in the chat when Claude needs your permission.",
            });
        McpApps.SetResourceUi(resource, new McpUiResourceMeta
        {
            Csp = new McpUiResourceCsp { ConnectDomains = [], ResourceDomains = [], FrameDomains = [], BaseUris = [] },
        });
        return resource;
    }

    private static JsonObject EmptyCsp() => new()
    {
        ["connectDomains"] = new JsonArray(),
        ["resourceDomains"] = new JsonArray(),
        ["frameDomains"] = new JsonArray(),
        ["baseUris"] = new JsonArray(),
    };

    public static string Hash(string text) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Between(string html, string open, string close)
    {
        var start = html.IndexOf(open, StringComparison.Ordinal);
        var end = start < 0 ? -1 : html.IndexOf(close, start + open.Length, StringComparison.Ordinal);
        if (start < 0 || end < 0)
        {
            throw new InvalidOperationException($"The permission form has no {open} block.");
        }

        return html[(start + open.Length)..end];
    }

    private static string ReadTemplate()
    {
        using var stream = typeof(PermissionForm).Assembly.GetManifestResourceStream(EmbeddedName)
            ?? throw new InvalidOperationException("The permission form isn't embedded.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
