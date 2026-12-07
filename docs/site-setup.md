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
7. **Cloudflare → Workers & Pages → onenote-com-mcp → Settings → Variables and Secrets:** add `GITHUB_APP_ID`, `GITHUB_APP_INSTALLATION_ID` and `GITHUB_APP_PRIVATE_KEY`, each with **Type: Secret**, not Text. Paste the `.pem` as it is, then **Deploy**. Every deploy from the repo replaces plain Text variables with the ones in `worker/wrangler.jsonc`, but secrets survive.
8. **PR previews get no GitHub App key** (Phill, 2026-12-07). A preview serves the docs pages, and its bugs list answers "unavailable". That keeps a preview from ever filing a real issue once the report form exists. Nothing to do here.
9. **Check it:** open the PR comment's preview URL, and after the merge https://onenote-com-mcp.sentienceadjacent.com.
   - Home, the sidebar and Open bugs all show.
   - Open bugs matches GitHub's open `bug` issues.
   - The Actions run is green.

Later stories add the Turnstile widget and its `TURNSTILE_SECRET`. Their steps are added here when those stories land.
