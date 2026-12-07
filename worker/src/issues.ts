import { GITHUB_API, GitHubError, githubHeaders } from './github-app';

export interface IssueRow {
  number: number;
  title: string;
  created: string;
  url: string;
}

interface GitHubIssue {
  number: number;
  title: string;
  created_at: string;
  html_url: string;
  pull_request?: unknown;
}

/** Open issues labelled bug, newest first, first 100. The endpoint returns pull requests too; they are dropped. */
export async function listBugs(repo: string, token: string): Promise<IssueRow[]> {
  const url =
    GITHUB_API + '/repos/' + repo + '/issues?state=open&labels=bug&sort=created&direction=desc&per_page=100';
  const response = await fetch(url, { headers: githubHeaders('Bearer ' + token) });
  if (!response.ok) throw new GitHubError(response.status);
  const items = (await response.json()) as GitHubIssue[];
  if (!Array.isArray(items)) throw new GitHubError(response.status);
  return items
    .filter((item) => item.pull_request === undefined)
    .map((item) => ({ number: item.number, title: item.title, created: item.created_at, url: item.html_url }));
}
