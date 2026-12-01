---
id: 38
type: story
title: "List a protected section's page IDs and dates without a read grant"
parent: none
covers: [R4]
after: [28, 37]
assignee: ""
refined: false
hitl: true
risk: high
estimate: ""
---

# List a protected section's page IDs and dates without a read grant

## Description

Without a read grant nothing lists a protected section's pages. Phill decided (Inbox, 2026-12-01, backlog 28) that, for every page of an unlocked protected section, the page's ID and date may be listed without one: no titles, no text, and no levels beyond what is needed. A locked section lists nothing, because OneNote doesn't list it. This reverses backlog 7's hidden page count for such a list.

Because the list makes a blind delete possible, the same story makes a permanent delete of a page in a protected section need the section's read grant (Phill, same day). Today the notebook's write and permanent-delete grants are enough there.

Phill's step: be present for the live check on throwaway pages.

## Acceptance Criteria

- Without a read grant, the pages of an unlocked protected section are listed by ID and date, with no title or text, and no level beyond what is needed. A locked section lists nothing.
- A permanent delete of a page in a protected section without the section's read grant is refused; the list doesn't ship without this.

Verify: unit tests on the FakeGateway show the list for an unlocked section with no title, text or undecided attribute in it, nothing for a locked one, and the permanent delete refused without the read grant, a stored permanent-delete grant included, and allowed as today with one; the live check shows the same on a throwaway protected section; AD-4, AD-6, AD-7, AD-9, AD-17 and AD-21 in the spine, and the skill and README, say what was built.

## Boundaries

- Never returns a protected page's title or content without a read grant.
- Doesn't change the read grants that page reorder, a move's position, `set_page_level` and `create_page` with `parentPageId` need.
- A date-only basis without a read grant stays accepted (Phill, 2026-12-01).

## References

- parent — none (standalone backlog leaf)
- `_bmad-output/initiative-onenote-mcp-v1/backlog/spike-a-protected-page-s-date-without-a-read-grant-findings.md`: the findings, and Phill's decisions (2026-12-01): decisions 1 to 3, and "What the decisions leave open"
- AD-21 Page dates and Deletes, AD-17, AD-6 and AD-9 in the spine; backlog 7
- `src/OneNoteMcp.Core/UseCases/GetHierarchyUseCase.cs`, `PermanentDeleteUseCase.cs`

## Notes

- Filed 2026-12-01 from backlog 28. The main session argued against the list: it shows which page changed, the page count and every ID. Phill: dates aren't content.
- Open: which date. The hierarchy's is listed without reading a page, but `UpdatePageContent` refuses it when it differs from the page-XML date (AD-17), so passing it as a basis can be a spurious `StaleWrite`. The page-XML date costs a `GetPageContent` per page.
- Open: the form (a new tool, a field in `meta`, or `get_hierarchy` itself, where AD-4's raw XML rule bears), and a large section's result (AD-20). A new tool or field moves the tool contract (AD-14).
- Open: the order. OneNote's order shows where pages sit, which 3.4 and 3.14 treat as protected.
- Open: what "levels beyond what is needed" allows; inferred: none.
- Open: whether the list covers sections protected by path, which AD-21 treats exactly as marked ones.
- Open: the read-grant check's place in the permanent delete's order. Inferred from the other writes: held at the call's start and never prompted for, in step 1 and again under the lock. `PermanentDeleteNotGranted` for such a page and its `userAction` would then be unreachable.
- Open: the soft-delete refusal's `userAction` there ("use a permanent delete, here or in OneNote") then needs the read grant mentioned.
- `get_windows` still leaves out a protected page's ID; not part of the decision.
- Backlog 37 comes first (Phill, 2026-12-01): with every ID listed, the title overwrite would reach every page of the section (inferred).
