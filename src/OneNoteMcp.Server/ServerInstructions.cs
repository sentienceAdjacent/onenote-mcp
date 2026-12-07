namespace OneNoteMcp.Server;

/// <summary>
/// The server's MCP <c>instructions</c> (AD-15): the guide's few must-know rules, for clients that load neither the
/// plugin's guide nor the server's skill. Sent on every connection. At most <see cref="MaxLength"/> characters (Phill,
/// 2026-12-06, decision 3); tools by their bare names.
/// </summary>
public static class ServerInstructions
{
    /// <summary>The cap on <see cref="Text"/>'s length.</summary>
    public const int MaxLength = 2000;

    public const string Text =
        "OneNote MCP drives the OneNote desktop app on this Windows PC. If a `guide` skill from this server or the onenote-com-mcp plugin is available, load it before using these tools.\n\n- Change notebooks, export, or change what OneNote shows only when the user asks for that change.\n- Permissions are the user's alone: never run `OneNoteMcp grant` and never edit OneNoteMcp's settings.json. When a call fails with a `permissionRequestId`, call `request_permission` with it, wait for the user's answer in the form, then retry the same call once. To remove a permission where `request_permission` is listed, call it with `kind: revoke`; elsewhere the user runs the grant command in their own terminal. Never call `get_permission_request` or `answer_permission`: they are the form's. Otherwise relay the error's `userAction`.\n- Before any permanent delete, ask in the chat and wait for a yes.\n- To change a page, read it with `get_page_content`, pass its `meta.basis` unchanged as `basis`, and send each Outline you change whole.\n- On `outcomeUnknown: true`, re-read before anything else; never retry a write blindly.\n- A large result comes with a `resultId`: read the rest with `read_result`.\n- `find_pages` can miss or lag new pages: say its results may be incomplete.";
}
