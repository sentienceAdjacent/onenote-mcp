import type { Env } from './env';
import { GitHubError, getInstallationToken } from './github-app';
import { listBugs } from './issues';

function json(body: unknown, status = 200, extraHeaders: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store', ...extraHeaders },
  });
}

async function issues(url: URL, env: Env): Promise<Response> {
  if (url.searchParams.get('list') !== 'bugs') return json({ error: 'unknown list' }, 400);
  try {
    const { GITHUB_APP_ID, GITHUB_APP_INSTALLATION_ID, GITHUB_APP_PRIVATE_KEY } = env;
    if (!GITHUB_APP_ID || !GITHUB_APP_INSTALLATION_ID || !GITHUB_APP_PRIVATE_KEY || !env.GITHUB_REPO) {
      console.log('issues: app credentials missing');
      return json({ error: 'unavailable' }, 502);
    }
    const token = await getInstallationToken({
      appId: GITHUB_APP_ID,
      installationId: GITHUB_APP_INSTALLATION_ID,
      privateKey: GITHUB_APP_PRIVATE_KEY,
    });
    return json({ items: await listBugs(env.GITHUB_REPO, token) });
  } catch (error) {
    // Status code only: never the key, the token or a message that could carry them.
    console.log('issues: GitHub unavailable, status ' + (error instanceof GitHubError ? error.status : 'none'));
    return json({ error: 'unavailable' }, 502);
  }
}

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);
    if (url.pathname === '/api/issues') {
      if (request.method !== 'GET') return json({ error: 'method not allowed' }, 405, { Allow: 'GET' });
      return issues(url, env);
    }
    if (url.pathname === '/api' || url.pathname.startsWith('/api/')) return json({ error: 'not found' }, 404);
    return env.ASSETS.fetch(request);
  },
} satisfies ExportedHandler<Env>;
