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
}
