# Large results

A result too large to return whole (over the server's `results.inlineMaxChars`, 100,000 characters by default) comes back with `meta.result` and an `index` instead of `xml` (or instead of `meta.binary`). Nothing is lost: every character is readable with `mcp__plugin_onenote-com-mcp_desktop__read_result`.

- `meta.result` is `{resultId, totalChars, expiresAt, namespaces, pages}`. Pass `resultId` to every `mcp__plugin_onenote-com-mcp_desktop__read_result` call. The original call's other `meta` and its `warnings` come with this first index.
- The `index` lists the children of one element (`index.ref`; the whole result is `/`), in document order. Each entry is either one element, `{ref, element, chars, children, contains?, label?}`, or a run of small consecutive siblings, `{run: [firstRef, lastRef], count, chars, firstLabel?, lastLabel?}`. A `label` is a hierarchy node's `name`, or the first 80 characters of a page element's text. `contains` counts tables, images and attachments below it.
- Read with exactly one of:
  - `ref`: that element's XML, unchanged.
  - `run: [firstRef, lastRef]`: those siblings together.
  - `expand: ref` (and `page`, from 0, when `meta.result.pages` is more than 1): that element's own index, to go one level deeper.
  - `ref` with `offset` (and optionally `length`): characters of that one element's span, markup included, from `offset`. Use it for an element with no children but a huge body, such as a long `one:T`, an image's `one:Data`, or a large `get_binary_page_content` result (its index is empty and its whole body is `/`). Read from offset 0, then add the length you got back, until you reach that element's own `chars`, from its index entry or its `expand` response (`meta.result.totalChars` for `/`).
- A `ref` or `run` too big to return comes back as its index instead, so a part is never cut in the middle. Expand it and read its children.
- `offset` takes a single element's `ref` only. When a `run` comes back as an index, that index has `run` set, `ref` set to the run's parent, and `chars` set to the run's length: don't offset-read that `ref` up to those `chars`. Read the run's members by their own refs instead.
- A part is a fragment, not a document: its `one:` prefix is declared in `meta.result.namespaces`. Parts can overlap (a parent's ref and its child's); don't double-count text.
- Read only what the user needs: use the labels to pick the parts, rather than reading everything.
- A page part's `meta.basis` has the page's date and the hashes of the Outlines, OEs and page-level images, ink, files and media files wholly inside it. To write such a page, merge the `elementHashes` of the parts you read from one `resultId` into one basis that covers every Outline and page-level image, ink, file or media file you send (see `references/page-writes.md`).
- A result expires 30 minutes after its last read (by default) and is gone when the server restarts. `ResultExpired` means: repeat the original call to get a new `resultId`.

## Moved lists

A search's lists can be long even when its XML is short. Each one that won't fit comes as a count and a result ID instead, and `mcp__plugin_onenote-com-mcp_desktop__read_result` on that ID, `ref` `/`, from `offset` 0, returns it as JSON:

- `meta.filtered` as `meta.filteredCount` and `meta.filteredResultId`: the same `{pageId, reason}` list.
- `meta.withheld` as `meta.withheldCount` and `meta.withheldResultId`, also from `mcp__plugin_onenote-com-mcp_desktop__get_hierarchy`: an array of the section IDs. The count alone is enough to say how many sections were skipped.
- `meta.snippets` as `meta.snippetsCount` and `meta.snippetsResultId`: the same `{pageId, text}` list.

Read one only if you need it.
