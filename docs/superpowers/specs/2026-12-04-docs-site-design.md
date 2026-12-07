# Docs site: design

Date: 2026-12-04. Status: approved by Phill (Inbox, 2026-12-04). Phill is the project owner, and he approves this doc. Decisions come from the Inbox thread "4.14 integration-test clash" (2026-12-04). Before this draft went to Phill, two reviews read it:
- a builder check: a reviewer read it as the person who would build the site;
- a final review by Fable, the second model used for project reviews.

Phill chose which of the review's findings to fix, and chose all of them.

## Intent

Version 1.0 has to be usable by people who aren't technical. Today the only documentation is the README. It is long (426 lines), written for developers, and offers four install routes with no help choosing between them. The docs site is the public face of 1.0. It explains, in simple English, how to install and use the tool, what it can and can't do, and how to report a bug or ask for a feature.

**First reader, as Phill described them:** someone who uses Claude in the Claude desktop app or in a terminal (Claude Code), and wants Claude to manage their OneNote: tidy it up, file notes from other apps into it, find things.

## Goals, each with how we know it's done

1. **Install by one obvious path for the app they use**: the Claude desktop app or Claude Code. Both paths are equally easy to install; the other routes sit in a "For developers" corner. Where the two apps behave differently once installed (permission dialogs, large results, the built-in guide), the Features and limits page says so.
   *Done when:* someone new to the tool follows each path from the Home page and reaches a working `get_hierarchy` call, without leaving the site except to download.
2. **Learn what it can do**, through everyday examples: tidy a messy section, file a page, save a summary from another app into OneNote, find something.
   *Done when:* every example on Use it has been run against the released version in an MCP Test notebook and does what the page says.
3. **Learn its limits before they hit them.** These examples aren't the whole list: Features and limits covers the README's "Safety model" limits (lines 92 to 104) in plain words. They include:
   - Windows only, OneNote desktop only, and not the Windows 10 store app;
   - OneNote must be running;
   - the permission dialogs;
   - search can miss new pages, and cloud images may not load;
   - it can't delete a notebook or images;
   - don't edit a page while Claude is changing it;
   - an "outcome unknown" result.

   *Done when:* each limit in those README lines has a plain-words line on the page.
4. **Tell an agent where to go** (the For agents page).
   *Done when:* an agent given only the page's address installs the tool by either route and checks it with `get_hierarchy`.
5. **See the open bugs and the backlog**, current within minutes.
   *Done when:* a label change on GitHub shows on the site within about 5 minutes, and both lists match GitHub's own filtered views.
6. **Anyone can send a bug report or a feature request.** People and agents with GitHub access file on GitHub. People without an account use the site's form, which has a human check.
   *Done when:* a test report from the preview site arrives on GitHub with the right labels, and shows on its report page.

## Non-goals

- A blog, news or changelog pages. GitHub Releases stays the changelog; the site links to it.
- Material for developers beyond a pointer. The README keeps build, test, release and agent detail.
- Accounts, comments, voting, or email notifications on the site. Email can come later (Phill, 2026-12-04).
- Automatic syncing between the ticket files and GitHub. That stays by hand (Phill, 2026-12-04). The site reads GitHub, so it is in step with the issues anyway.

## Anti-goals (it fails if…)

- It uses jargon a non-technical reader can't follow (COM, stdio, MCP config, XML), outside the "For developers" corner. *Check:* a read-through before launch, and the review of every content PR.
- It says the tool does something the released version doesn't. *Check:* the release rule under Deploy.
- A form submission leaks note content or personal data into a public issue without the sender seeing that it will be public. *Check:* the form's wording, and how pre-filled links work.
- It costs money to run, or needs a secret committed to the repo.
- It names a real notebook, employer or person in an example. Examples use made-up names. *Check:* the same name grep run on every commit.

## Constraints

- **Hosting.** Cloudflare free tier, on Phill's existing account. Address: **onenote-com-mcp.sentienceadjacent.com**. The domain's nameservers are already Cloudflare's (checked with `nslookup` on 2026-12-04).
- **Secrets.** The repo is public, so secrets live only in GitHub Actions secrets and Worker secrets.
- **Logins.** Only Phill logs in to Cloudflare or GitHub settings, and only he creates apps, keys and tokens. Agents write the config and say what to click.
- **License.** The project's licence is noncommercial (README "License"), and the tool is in early preview until 1.0. The site states both on Home.

## Approaches

| | How the bug and backlog lists stay current | Trade-off |
|---|---|---|
| **A (chosen)** | A Cloudflare Worker reads GitHub live and caches the answer for about 5 minutes. | One Worker serves both the lists and the form, and the lists are at most a few minutes old. Only list, report and submit calls count toward Workers' daily request limit. |
| B | A GitHub Action rebuilds the static site on every issue change, and nightly. | No GitHub token is needed at runtime. But every label change redeploys the site, and the lists lag by a build. |
| C | Link out to GitHub's filtered issue pages. | Least to build, but a non-technical reader lands in GitHub's interface. |

**Pages: Astro Starlight**, chosen over hand-written HTML, for search, sidebar navigation, dark mode and accessibility without custom code. Current versions per `npm view` (2026-12-04): `@astrojs/starlight` 0.43.2, `astro` 7.4.14.

**Who posts form reports:** a GitHub App was chosen over a fine-grained personal token. Reports from strangers shouldn't look as if Phill wrote them, and nothing expires quietly.

**How people hear back:** chosen B + C, from three options:
- A: an optional email, kept private, with notification emails. Rejected: it means a privacy duty and an outside email service, and Cloudflare's free plan can only email addresses the account owner has verified.
- B: a link to follow, with a status page.
- C: an optional public name.

## Decided (Phill, Inbox, 2026-12-04)

- **Who it's for:** Claude desktop app and Claude Code users who want Claude to manage OneNote.
- **One-click install for the desktop app, before 1.0.** Each release gets a Desktop Extension (`.mcpb`) holding `OneNoteMcp.exe`, built by the release workflow, as its own ticket with a live check (see "The `.mcpb` ticket").
- **Address:** onenote-com-mcp.sentienceadjacent.com.
- **How agents submit:**
  - An agent with GitHub access files the issue directly, with `gh` or the issue forms.
  - Any other agent drafts the report and gives the person a pre-filled link to the site's form. The person reads it, passes the check and sends it.
- **Form reports go public at once** as GitHub issues labelled `from-site`. They show on the lists straight away: Phill accepts the risk, since a bad one can be deleted in seconds. The form says plainly that the report will be public, and asks people not to paste note content.
- **Lists:** approach A. **Pages:** Starlight. **Poster:** a GitHub App.
- **Hearing back:** the issue's link and a `/report/<number>` page to bookmark, plus an optional public name or handle. No email address is collected.
- **Labels:** `from-site` and `request` were created on GitHub on 2026-12-04, with Phill's yes.
- **All 18 final-review findings are fixed in this draft.**

## The design

### Pages

```
Home                 what it is, three everyday examples, two install buttons, "early preview" until 1.0, licence line
Install
├─ Claude desktop app   download the .mcpb, double-click, restart
├─ Claude Code          the two /plugin commands, restart
└─ For developers       own marketplace, other MCP clients, from source (links to README)
Use it               everyday tasks as "ask Claude to…" examples
Permissions          the write, delete and read-protected dialogs in plain words, with drawn pictures
Undo and recovery    the recovery journal and restore, simply
Features and limits  what it can do; what it can't, and why; how the two apps differ
Troubleshooting      OneNote not running, a dialog is open, "run as administrator" mismatch, locked section
Your notes and privacy  what it stores on your PC; uninstall and purge, for each app
For agents           where an agent installs from; how an agent reports a bug (the two ways)
Open bugs            live list
Backlog              live list
Report a bug / Request a feature   the form, with a "this site and your data" note
Report status (/report/<number>)   one report's status and replies, to bookmark
```

- **For agents** is written fresh for the site, not pulled from the README. It covers both install routes, the `.mcpb` included, and the two ways to report. It tells agents never to put note content in a report.
- **README changes in scope:**
  - add the `.mcpb` route to "For agents installing this";
  - make that section self-contained, with absolute links;
  - drop "recommended" from Claude Code in the intro and in Install.

  A CI check compares the README section with the site page's install commands, so the two can't drift.
- **Pictures, not screenshots.** The Permissions page uses simple drawn pictures made from the dialogs' real text, so no screenshot of anyone's screen goes in the repo.
- **Content and releases.** The site describes the **newest release**. Content for a feature that hasn't shipped merges with or after the release that ships it.

### The Worker

One Worker serves the built pages as static assets and answers **four routes**. It authenticates to GitHub as the GitHub App for everything, reads included; no personal token is used anywhere.

**`GET /api/issues?list=bugs|backlog`**
- **Bugs:** open issues labelled `bug`.
- **Backlog:** open issues that are not labelled `bug` and are labelled `story` or `request`. Epics, spikes and pull requests are left out, since the REST issues endpoint also returns pull requests.
- **Status in plain words**, whatever the board label: `backlog` → "planned", `in-progress` → "being worked on", `review` → "nearly done". No other label is shown, so internal ones like `P2`, `hitl` and `risk:*` stay off the page.
- **Each row returns** the number, the title (escaped), the plain status, the created date and a link.
- **Paging and caching.** It follows GitHub's paging past 100 issues, and caches the answer for about 5 minutes.

**`GET /api/report/<number>`**
- For issues labelled `from-site` only, so it can't be used to browse other issues.
- Returns the state, the plain status, the title and body (escaped), and **only the replies from Phill and the bot**. Comments from anyone else are left out.
- Cached like the lists.
- If a report loses its `from-site` label in triage, the page still finds it through a short record the Worker keeps when it files the report.

**`POST /api/submit`**
- **Fields:** kind (`bug` or `request`), title, what happened or what you'd like, steps (bugs only), version (optional), and name or handle for credit (optional, shown publicly).
- **Checks:**
  - Every field has a length cap.
  - Empty required fields and unknown kinds are refused.
  - Turnstile is verified on the server.
  - A best-effort rate limit per address, using Cloudflare's rate-limiting binding if the free plan has it; otherwise none. Turnstile is the real defence.
- **Text handling:** `@` mentions are neutralised (a zero-width joiner after the `@`), so the bot never notifies real GitHub users. User text goes into the issue as quoted text.
- **On success:** it creates the issue with labels `from-site` plus `bug` or `request`. It returns the issue's link and the site's `/report/<number>` page.

**A switch to turn the form off** (a Worker setting): when it's off, the form says reports are paused and links to GitHub.

**Pre-filled links**
- Every form field can be set from the link: `kind`, `title`, `body`, `steps`, `version`, `name`.
- The values go after the `#` and are read in the browser, so they never reach a server or its logs.
- Values that are too long are cut at the field's cap, with a visible note. An unknown `kind` is ignored.
- Nothing is ever sent automatically: the person sees the filled form and presses Send.

**`GET /api/release`** returns the newest release's `onenote-com-mcp.mcpb` link, prereleases included, cached like the lists. The download button uses it.

### When things fail

| Case | What happens |
|---|---|
| GitHub is down or rate-limited | The lists and report pages serve the last cached answer with "last updated <time>". With no cache, they say the list can't be loaded right now, with a link to GitHub. |
| More than 100 issues | Paged through; all are shown. |
| `/report/<n>` with a bad or unknown number, or a deleted or transferred issue | "We can't find that report", with a link to the lists. |
| Turnstile fails or times out | The form keeps the text, says the check didn't pass, and shows a new check. |
| Issue creation fails after Turnstile passes | The form keeps the text, says it wasn't sent, and asks for a new check (each Turnstile answer works only once). |
| Double submit | The Send button is disabled while sending. The Worker refuses a second identical report from the same address within a minute. |
| Form switched off | The form explains, and links to GitHub's issue forms. |

### Deploy

- **Build and deploy.** A GitHub Action builds Starlight and deploys the Worker with Wrangler. It runs on merges to main that touch the site, the Worker or `README.md`, and can also be run by hand.
- **Previews.** Each PR gets a preview deploy, using Cloudflare's preview URLs if the free plan offers them, or else a second Worker. Previews use Turnstile's published test keys, and a GitHub App installation pointed at a test repo or a dry-run mode, so a preview never files real issues.
- **CI.** The Node build runs in its own job, beside the existing .NET jobs, and skips when nothing under the site or the Worker changed.
- **Secrets:**
  - GitHub Actions: `CLOUDFLARE_API_TOKEN`.
  - Worker: the GitHub App's ID, private key and installation ID, and `TURNSTILE_SECRET`.
  - The Worker signs a short-lived app token, and mints an installation token each hour. The private key may need converting to PKCS#8 for WebCrypto; the builder checks this.
  - The Turnstile site key is public and goes in the page.
- **One-time setup by Phill (hitl).** The builder writes the steps.
  1. Create the GitHub App, with Issues read and write on this repo only, and install it.
  2. Create the Turnstile widget for the site's address.
  3. Create a Cloudflare API token scoped to Workers for this account.
  4. Add the secrets.

  Wrangler creates the Worker, and binds the custom domain on the first deploy.

### The `.mcpb` ticket

**Live check first, in the Claude desktop app on this PC, before anything else is built on it:**
- Does it install, and does the server start? This includes the reported MSIX risk: the desktop app may give a bundled server a virtualized AppData path. That is reported for Python servers; for an exe it is unknown.
- Do the write, permanent-delete, read-protected and file-attach dialogs appear in the desktop app? The README describes them only "In Claude Code". A client that can't show them grants nothing, and the terminal `grant` command needs the exe's path.
- Do large results arrive whole, or should the `.mcpb` set a lower `results.inlineMaxChars`?
- Where does the installed exe live (needed for the terminal `grant` command and for purge)?
- What warning does the desktop app show for an unsigned bundle? Release builds are unsigned.

**If dialogs don't work in the desktop app:**
- The Permissions and Features and limits pages say so plainly, with the terminal `grant` route, written step by step with the real exe path.
- Phill decides whether the one-click path still leads.

The site isn't blocked: it documents what 1.0 actually ships.

**Release workflow:**
- The `.mcpb` wraps the **same exe bytes** that are hashed in the release. Nothing is rebuilt, per the release workflow's own rule.
- It is built with a pinned version of the MCPB packer.
- It ships with its own `.sha256` and joins both of the workflow's verify steps.
- It has a **fixed, version-less name**, `onenote-com-mcp.mcpb` (`onenote.mcpb` until #275 renamed it, 2026-12-06).

**Download links:**
- Until 1.0, every release is a prerelease, so `/releases/latest` returns 404 (checked 2026-12-04).
- The site's download button asks the Worker for the newest release's `onenote-com-mcp.mcpb`, prereleases included.

**Desktop-app uninstall:**
- The ticket writes purge steps for a desktop-app install, using the exe path found in the live check.
- The guidance is to purge before removing the extension, since removing it deletes the exe and leaves the journal's copies of note content behind.

**The built-in guide.** The Claude Code plugin ships a `guide` skill that a bare exe doesn't. The live check notes what desktop users lose without it, and Features and limits says so.

### Also in scope

- GitHub issue forms (`.github/ISSUE_TEMPLATE`) for bug and request, matching the site form's fields, for people and agents with GitHub access.

## Left to the builder

- The Starlight theme details, colours and exact page wording, in simple English with made-up example names.
- The cache mechanism, and how the Worker keeps its short record of filed reports.
- The repo layout for the site and the Worker. A sensible default is `site/` and `worker/`.

## Open (settled during the build, not by Phill)

These are free-tier facts, from Cloudflare's docs via web search on 2026-12-04 and not yet tried. The first deploy confirms them.
- Static asset requests are free and unlimited.
- Worker code gets 100,000 requests a day.
- Turnstile allows 20 widgets, and may have no cap on verifications.
- Whether the free plan has the rate-limiting binding and preview URLs.

If one of them doesn't hold, the builder brings it to Phill before working around it.
