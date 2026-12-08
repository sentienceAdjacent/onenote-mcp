import { GITHUB_API, GitHubError, githubFetch, githubHeaders } from './github-app';
import { repoPath } from './issues';

/** The desktop app's bundle: a fixed, version-less name on every release that has one. */
export const BUNDLE_NAME = 'onenote-com-mcp.mcpb';
export const BUNDLE_HASH_NAME = BUNDLE_NAME + '.sha256';

/** How many of the newest releases are looked through for one that has the bundle. */
export const RELEASES_PER_PAGE = 30;

const DOWNLOAD_PREFIX = 'https://github.com/';

/** The newest release that has the bundle, as GET /api/release returns it (plus updated). */
export interface Bundle {
  tag: string;
  prerelease: boolean;
  published: string | null;
  /** The bundle's download address. */
  mcpb: string;
  /** The .sha256 file's download address, or null when the release has none. */
  sha256: string | null;
  /** The release's page on GitHub. */
  page: string;
}

interface GitHubAsset {
  name?: string;
  browser_download_url?: string;
}

interface GitHubRelease {
  tag_name?: string;
  draft?: boolean;
  prerelease?: boolean;
  published_at?: string | null;
  html_url?: string;
  assets?: GitHubAsset[];
}

/** A GitHub download or page address, or null: anything else is never handed to the page. */
function githubUrl(value: unknown): string | null {
  return typeof value === 'string' && value.startsWith(DOWNLOAD_PREFIX) ? value : null;
}

function assetUrl(release: GitHubRelease, name: string): string | null {
  const asset = (release.assets ?? []).find((a) => a && a.name === name);
  return asset ? githubUrl(asset.browser_download_url) : null;
}

/**
 * The newest non-draft release (prereleases included) among the newest RELEASES_PER_PAGE that has
 * the bundle, or null when none of them has it.
 */
export async function newestBundle(repo: string, token: string): Promise<Bundle | null> {
  const url = GITHUB_API + repoPath(repo) + '/releases?per_page=' + RELEASES_PER_PAGE;
  const response = await githubFetch(url, { headers: githubHeaders('Bearer ' + token) });
  if (!response.ok) throw new GitHubError(response.status);
  const releases = (await response.json()) as GitHubRelease[];
  if (!Array.isArray(releases)) throw new GitHubError(response.status);
  for (const release of releases) {
    if (!release || typeof release !== 'object' || release.draft === true) continue;
    const mcpb = assetUrl(release, BUNDLE_NAME);
    const page = githubUrl(release.html_url);
    if (!mcpb || !page || typeof release.tag_name !== 'string') continue;
    return {
      tag: release.tag_name,
      prerelease: release.prerelease === true,
      published: typeof release.published_at === 'string' ? release.published_at : null,
      mcpb,
      sha256: assetUrl(release, BUNDLE_HASH_NAME),
      page,
    };
  }
  return null;
}
