# Docs site: one-time setup

The docs site (`site/`) and its Worker (`worker/`) deploy to Cloudflare through the `site` GitHub Action. The maintainer does this setup once. After that, every deploy runs from the Action, and no one else holds the Cloudflare token.

1. **GitHub, org sentienceAdjacent → Settings → Developer settings → GitHub Apps → New GitHub App.**
   - Name it **OneNote COM MCP Site**. It shows publicly as `<name>[bot]` on reports filed from the site.
   - Homepage: the site's address. Turn Webhook "Active" off.
   - Repository permissions: Issues, read and write (Metadata read comes with it).
   - Choose "Only on this account". Create it and note the **App ID**.
   - **Generate a private key** (a `.pem` downloads). Keep it out of the repo.
2. **On the same App page, choose Install App → sentienceAdjacent → Only select repositories → onenote-mcp.** The **installation ID** is the number at the end of the resulting URL.
3. **Cloudflare dashboard → Workers & Pages.**
   - Check that the account has a workers.dev subdomain; PR previews use it.
   - Copy the **Account ID**.
   - In **DNS for sentienceadjacent.com**, check that no record named `onenote-com-mcp` exists. The custom domain creates it.
4. **Cloudflare → My Profile → API Tokens → Create Token → "Edit Cloudflare Workers" template.** Account: this account. Zone: sentienceadjacent.com only. Copy the token.
5. **Store the token and account ID as GitHub Actions secrets**, `CLOUDFLARE_API_TOKEN` and `CLOUDFLARE_ACCOUNT_ID`, in either of two ways:
   - in the repo's **Settings → Secrets and variables → Actions**;
   - in a terminal, with `gh secret set CLOUDFLARE_API_TOKEN -R sentienceAdjacent/onenote-mcp`, which prompts for the value so it never lands in shell history.
6. **First deploy, by hand from the PR branch:** **Actions → `site` → Run workflow →** pick the branch **→ Run**. Its `deploy` job creates the Worker and binds the domain.
7. **The KV namespace** (it keeps the last good copy of each list, so the site still shows them when GitHub is down, and a short record of each report the site files). Nothing to create by hand: `worker/wrangler.jsonc` names the binding `SITE_KV` with no ID, so the next deploy creates the namespace and later deploys reuse it. No namespace ID goes in the repo.
   - The API token from step 4 needs **Account → Workers KV Storage → Edit**. Check it on the token's page; if it isn't there, edit the token and add it. Without it the deploy can't create the namespace.
   - After the deploy, check **Workers & Pages → onenote-com-mcp → Settings → Bindings**: `SITE_KV` is listed as a KV namespace.
   - Without the binding the site still works; the lists just have no stored copy to fall back on.
   - If you ever run `npx wrangler deploy` yourself in a terminal, Wrangler may write the namespace ID into `worker/wrangler.jsonc`. Discard that change; don't commit it.
8. **Cloudflare → Workers & Pages → onenote-com-mcp → Settings → Variables and Secrets:** add `GITHUB_APP_ID`, `GITHUB_APP_INSTALLATION_ID` and `GITHUB_APP_PRIVATE_KEY`, each with **Type: Secret**, not Text. Paste the `.pem` as it is, then **Deploy**. Every deploy from the repo replaces plain Text variables with the ones in `worker/wrangler.jsonc`, but secrets survive.
9. **PR previews get no GitHub App key and no KV namespace** (Phill, 2026-12-07). A preview serves the docs pages, and its lists and report pages answer "unavailable". That keeps a preview from ever filing a real issue once the report form exists. Nothing to do here.
10. **Check it:** open the PR comment's preview URL, and after the merge https://onenote-com-mcp.sentienceadjacent.com.
   - Home, the sidebar and Open bugs all show.
   - Open bugs matches GitHub's open `bug` issues, and Backlog matches its open `story` or `request` issues that aren't bugs, epics or spikes.
   - A label change on GitHub shows on the site within about 5 minutes.
   - `/report/<number>` of a `from-site` issue shows it, with only the maintainer's and the App's replies.
   - The Actions run is green.

## The report form

The "Report a bug or request a feature" page files reports through the Worker's `/api/submit`, behind a Cloudflare Turnstile check. Until both Turnstile secrets are set, the form says reports are paused and links to GitHub's issue forms.

11. **Cloudflare → Turnstile → Add widget.**
    - Name it after the site. Widget mode: **Managed**.
    - Hostname: `onenote-com-mcp.sentienceadjacent.com`. Don't add the workers.dev or preview hostnames: previews use Turnstile's published test keys instead.
    - Create it, and copy the **Site Key** and the **Secret Key**.
12. **Workers & Pages → onenote-com-mcp → Settings → Variables and Secrets:** add `TURNSTILE_SITE_KEY` and `TURNSTILE_SECRET`, each with **Type: Secret**, then **Deploy**. The site key is public once it's on the page; keeping it a secret just keeps account-specific values out of the repo.
13. **The off switch.** To pause the form, add a secret named `REPORTS_PAUSED` with any value (for example `yes`) and **Deploy**. The form then says reports are paused and links to GitHub's issue forms. To reopen it, delete the secret and **Deploy**. It's a secret, not a Text variable, so deploys from the repo don't clear it.
14. **The rate limiter.** `worker/wrangler.jsonc` declares a rate-limiting binding, `SUBMIT_LIMITER` (3 sends a minute per address). After the first deploy with it:
    - Check the Actions run: a green deploy means Cloudflare accepted it, and **Settings → Bindings** lists `SUBMIT_LIMITER`.
    - If the deploy fails on the `ratelimits` entry (the free plan may not offer it), remove that entry from `worker/wrangler.jsonc` in a PR. The form keeps working with Turnstile and the one-minute duplicate rule.
15. **Previews run the form in test mode.** `previews.vars` in `worker/wrangler.jsonc` sets `SUBMIT_DRY_RUN` and Turnstile's published always-pass test keys, so a preview's form shows the report it would file and never calls GitHub. Never add `SUBMIT_DRY_RUN` to the production variables or secrets.
16. **Check it.**
    - On a PR preview: the form shows the test check, and a send shows the dry-run result with labels `from-site` and `bug` (or `request`). Nothing appears on GitHub.
    - After the merge, on https://onenote-com-mcp.sentienceadjacent.com/send-a-report/: send one test report with made-up text. It arrives on GitHub labelled `from-site` plus its kind, posted by the App's bot, and opens on its `/report/<number>` page. Sending the same report again within a minute is refused. Delete the test issue afterwards.
