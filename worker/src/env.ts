export interface Env {
  ASSETS: Fetcher;
  /** owner/repo the lists read from. */
  GITHUB_REPO: string;
  /** Secrets, set in Cloudflare only. */
  GITHUB_APP_ID?: string;
  GITHUB_APP_INSTALLATION_ID?: string;
  GITHUB_APP_PRIVATE_KEY?: string;
  /** Last good answers (cache:<key>) and report records (report:<n>). Absent in previews; everything degrades. */
  SITE_KV?: KVNamespace;
  /** Report form (story 5). Secrets, set in Cloudflare; previews get Turnstile's published test pair as vars. */
  TURNSTILE_SECRET?: string;
  TURNSTILE_SITE_KEY?: string;
  /** Off switch: any non-empty value pauses the form. A secret, so deploys don't clear it. */
  REPORTS_PAUSED?: string;
  /** "true" only in previews: submit checks everything, then returns the issue it would file instead of filing it. */
  SUBMIT_DRY_RUN?: string;
  /** Best-effort per-address rate limit. Absent or failing: no check. */
  SUBMIT_LIMITER?: RateLimit;
}
