import { GITHUB_API, GitHubError, githubFetch, githubHeaders } from './github-app';
import { readReportRecord } from './reports';

export const MAX_PAGES = 10;

/** One row of a live list. status is a plain-words status or null; no other label is returned. */
export interface IssueRow {
  number: number;
  title: string;
  status: string | null;
  created: string;
  url: string;
}

export interface Reply {
  author: string;
  body: string;
  created: string;
}

export interface Report {
  number: number;
  title: string;
  body: string;
  state: string;
  status: string | null;
  created: string;
  url: string;
  replies: Reply[];
}

type Label = string | { name?: string };

export interface GitHubIssue {
  number: number;
  title: string;
  body?: string | null;
  state?: string;
  created_at: string;
  html_url: string;
  repository_url?: string;
  labels?: Label[];
  pull_request?: unknown;
}

interface GitHubComment {
  body?: string | null;
  created_at: string;
  author_association?: string;
  user?: { login?: string; type?: string } | null;
  performed_via_github_app?: { id?: number | string } | null;
}

function labelNames(labels: Label[] | undefined): string[] {
  return (labels ?? []).map((l) => (typeof l === 'string' ? l : (l.name ?? ''))).filter((n) => n !== '');
}

/**
 * A report body with the code-block fences the site's form adds (submit.ts fenced()) taken out, so the report
 * page shows the text as typed. Only that exact shape is removed: a line of 3 or more backticks and nothing else,
 * closed by a later line that is the same fence. An unclosed fence, or one with a language after it, stays.
 */
export function unfence(body: string): string {
  const lines = body.replace(/\r\n?/g, '\n').split('\n');
  const out: string[] = [];
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i]!;
    if (/^`{3,}$/.test(line)) {
      const close = lines.indexOf(line, i + 1);
      if (close !== -1) {
        out.push(...lines.slice(i + 1, close));
        i = close;
        continue;
      }
    }
    out.push(line);
  }
  return out.join('\n');
}

/** The board label in plain words: review over in-progress over backlog; none of them gives null. */
export function plainStatus(labels: Label[] | undefined): string | null {
  const names = labelNames(labels);
  if (names.includes('review')) return 'nearly done';
  if (names.includes('in-progress')) return 'being worked on';
  if (names.includes('backlog')) return 'planned';
  return null;
}

/** The rel="next" URL of a Link header, only when it points back at the GitHub API. */
export function nextLink(header: string | null): string | null {
  if (!header) return null;
  for (const part of header.split(',')) {
    const match = /<([^>]+)>\s*;\s*rel="?next"?/.exec(part);
    if (match && match[1] && match[1].startsWith(GITHUB_API + '/')) return match[1];
  }
  return null;
}

/** Every page of a GitHub list, following Link rel="next", at most MAX_PAGES pages. */
async function getPaged<T>(firstUrl: string, token: string): Promise<T[]> {
  const all: T[] = [];
  let url: string | null = firstUrl;
  for (let page = 0; url && page < MAX_PAGES; page++) {
    const response: Response = await githubFetch(url, { headers: githubHeaders('Bearer ' + token) });
    if (!response.ok) throw new GitHubError(response.status);
    const items = (await response.json()) as T[];
    if (!Array.isArray(items)) throw new GitHubError(response.status);
    all.push(...items);
    url = nextLink(response.headers.get('Link'));
  }
  return all;
}

/** /repos/owner/repo, each part URL-encoded. */
export function repoPath(repo: string): string {
  return '/repos/' + repo.split('/').map(encodeURIComponent).join('/');
}

/** Open issues, newest first, every page. labels (comma-separated) means all of them. Pull requests are dropped. */
export async function listOpenIssues(repo: string, token: string, labels?: string): Promise<GitHubIssue[]> {
  const params = new URLSearchParams({ state: 'open', sort: 'created', direction: 'desc', per_page: '100' });
  if (labels) params.set('labels', labels);
  const items = await getPaged<GitHubIssue>(GITHUB_API + repoPath(repo) + '/issues?' + params.toString(), token);
  return items.filter((item) => item.pull_request === undefined);
}

function row(item: GitHubIssue): IssueRow {
  return {
    number: item.number,
    title: item.title,
    status: plainStatus(item.labels),
    created: item.created_at,
    url: item.html_url,
  };
}

/** Open bugs: labelled bug, no pull requests. */
export function bugsRows(issues: GitHubIssue[]): IssueRow[] {
  return issues.filter((i) => i.pull_request === undefined && labelNames(i.labels).includes('bug')).map(row);
}

const BACKLOG_EXCLUDED = ['bug', 'epic', 'spike'];

/** Backlog: labelled story or request, and not bug, epic or spike; no pull requests. */
export function backlogRows(issues: GitHubIssue[]): IssueRow[] {
  return issues
    .filter((i) => {
      if (i.pull_request !== undefined) return false;
      const names = labelNames(i.labels);
      return (names.includes('story') || names.includes('request')) && !names.some((n) => BACKLOG_EXCLUDED.includes(n));
    })
    .map(row);
}

const MAINTAINER_ASSOCIATIONS = ['OWNER', 'MEMBER'];

/** A reply is shown only from a maintainer (a User who is OWNER or MEMBER) or from this GitHub App. */
export function isShownReply(comment: GitHubComment, appId: string): boolean {
  const viaApp = comment.performed_via_github_app?.id;
  if (viaApp !== undefined && viaApp !== null && String(viaApp) === appId) return true;
  return comment.user?.type === 'User' && MAINTAINER_ASSOCIATIONS.includes(comment.author_association ?? '');
}

/**
 * Report n, or null when it is not a site report: a pull request, gone (404/410), transferred (3xx),
 * in another repo, or neither labelled from-site nor recorded by the Worker.
 */
export async function getReport(
  repo: string,
  token: string,
  number: number,
  appId: string,
  kv: KVNamespace | undefined,
): Promise<Report | null> {
  const base = GITHUB_API + repoPath(repo) + '/issues/' + number;
  const response = await githubFetch(base, { headers: githubHeaders('Bearer ' + token), redirect: 'manual' });
  if (response.status === 404 || response.status === 410) return null;
  if (response.status >= 300 && response.status < 400) return null;
  if (!response.ok) throw new GitHubError(response.status);
  const issue = (await response.json()) as GitHubIssue;
  if (!issue || typeof issue !== 'object' || issue.number !== number) return null;
  if (issue.pull_request !== undefined) return null;
  if ((issue.repository_url ?? '').toLowerCase() !== (GITHUB_API + repoPath(repo)).toLowerCase()) return null;
  if (!labelNames(issue.labels).includes('from-site') && !(await readReportRecord(kv, number))) return null;

  const comments = await getPaged<GitHubComment>(base + '/comments?per_page=100', token);
  const replies = comments
    .filter((c) => isShownReply(c, appId))
    .map((c) => ({ author: c.user?.login ?? '', body: c.body ?? '', created: c.created_at }));

  return {
    number: issue.number,
    title: issue.title,
    body: unfence(issue.body ?? ''),
    state: issue.state ?? 'open',
    status: plainStatus(issue.labels),
    created: issue.created_at,
    url: issue.html_url,
    replies,
  };
}
