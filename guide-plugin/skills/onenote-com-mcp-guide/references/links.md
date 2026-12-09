# Get a link

Read this when the user asks for a link to a notebook, section, page or paragraph. Never open a link yourself to read something: following one is `navigate_to_url`'s job, only when the user asks (`references/app-state.md`).

- `get_hyperlink_to_object` with the notebook, section or page ID as `hierarchyId`. To link to one paragraph, also pass that OE's `objectID` as `pageContentObjectId`. `meta.link` is a `onenote:` link that opens in the desktop app. When the user asks for "a link" to a page or section, this is the one to give, except in the Claude desktop app's chat (below).
- Outside the desktop app's chat, only when the user asks for a web link, a link that works in a browser or a link to share, use `get_web_hyperlink_to_object` the same way. If it returns an empty `meta.link` with a `webLinkUnavailable` warning, the notebook is stored only on this PC: offer the `onenote:` link instead.
- **In the Claude desktop app's chat**, a `onenote:` link shows as plain text that can't be clicked. When the user asks for a link there, offer to open the page in OneNote with `navigate_to` (call it only if they say yes), and give the web link from `get_web_hyperlink_to_object`. If that returns `webLinkUnavailable` (a notebook stored only on this PC), give the `onenote:` link for them to copy, with the offer to open it. In Claude Code the `onenote:` link stays the default.
- Give the link to the user. Don't open it yourself; that would move the user's OneNote view.
