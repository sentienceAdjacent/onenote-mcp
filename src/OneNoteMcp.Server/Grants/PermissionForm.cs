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
    public const string Uri = "ui://onenote/permission-form.html";
    public const string ResourceName = "permission_form";
    private const string EmbeddedName = "OneNoteMcp.Server.Grants.permission-form.html";

    /// <summary>The form as embedded, with its hash placeholders.</summary>
    public static string Template { get; } = ReadTemplate();

    /// <summary>The one inline script's text, as served.</summary>
    public static string Script { get; } = Between(Template, "<script>", "</script>");

    /// <summary>The one inline style block's text, as served.</summary>
    public static string Style { get; } = Between(Template, "<style>", "</style>");

    /// <summary>The base64 sha256 of <see cref="Script"/>'s UTF-8 bytes.</summary>
    public static string ScriptHash { get; } = Hash(Script);

    public static string StyleHash { get; } = Hash(Style);

    /// <summary>The served HTML: the template with both hashes filled in.</summary>
    public static string Html { get; } = Template
        .Replace("__SCRIPT_HASH__", ScriptHash, StringComparison.Ordinal)
        .Replace("__STYLE_HASH__", StyleHash, StringComparison.Ordinal);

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
