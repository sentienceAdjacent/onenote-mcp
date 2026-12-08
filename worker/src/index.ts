import type { Env } from './env';
import { cached, defaultCache, isOutage, MissingCredentialsError, type CacheDeps } from './cache';
import { GitHubError, getInstallationToken } from './github-app';
import { backlogRows, bugsRows, getReport, listOpenIssues } from './issues';
import { newestBundle } from './releases';
import { formState, submit } from './submit';

function json(body: unknown, status = 200, extraHeaders: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store', ...extraHeaders },
  });
}

/** Status code only: never the key, the token or a message that could carry them. */
function logFailure(what: string, error: unknown, servedStale: boolean): void {
  const status =
    error instanceof GitHubError
      ? String(error.status)
      : error instanceof MissingCredentialsError
        ? 'none (app credentials missing)'
        : 'none';
  console.log(what + ': GitHub unavailable, status ' + status + (servedStale ? ', served the stored copy' : ''));
}

async function token(env: Env): Promise<string> {
  const { GITHUB_APP_ID, GITHUB_APP_INSTALLATION_ID, GITHUB_APP_PRIVATE_KEY } = env;
  if (!GITHUB_APP_ID || !GITHUB_APP_INSTALLATION_ID || !GITHUB_APP_PRIVATE_KEY || !env.GITHUB_REPO) {
    throw new MissingCredentialsError();
  }
  return getInstallationToken({
    appId: GITHUB_APP_ID,
    installationId: GITHUB_APP_INSTALLATION_ID,
    privateKey: GITHUB_APP_PRIVATE_KEY,
  });
}

function deps(url: URL, env: Env): CacheDeps {
  return { cache: defaultCache(), kv: env.SITE_KV, origin: url.origin };
}

/** Wraps a cached load: logs failures (status only), notes a stale answer, and maps errors to 502. */
async function respond<T>(
  what: string,
  key: string,
  load: () => Promise<T | null>,
  shape: (data: T) => Record<string, unknown>,
  cacheDeps: CacheDeps,
): Promise<Response> {
  let lastError: unknown;
  const tracked = async () => {
    try {
      return await load();
    } catch (error) {
      lastError = error;
      throw error;
    }
  };
  try {
    const result = await cached(key, tracked, cacheDeps);
    if (!result.found) return json({ error: 'not found' }, 404);
    if (result.stale) logFailure(what, lastError, true);
    return json({ ...shape(result.data), updated: result.updated, ...(result.stale ? { stale: true } : {}) });
  } catch (error) {
    logFailure(what, error, false);
    return json({ error: 'unavailable' }, 502);
  }
}

async function issues(url: URL, env: Env): Promise<Response> {
  const list = url.searchParams.get('list');
  if (list !== 'bugs' && list !== 'backlog') return json({ error: 'unknown list' }, 400);
  return respond(
    'issues',
    'issues:' + list,
    async () => {
      const t = await token(env);
      return list === 'bugs'
        ? bugsRows(await listOpenIssues(env.GITHUB_REPO, t, 'bug'))
        : backlogRows(await listOpenIssues(env.GITHUB_REPO, t));
    },
    (items) => ({ items }),
    deps(url, env),
  );
}

const REPORT_PATH = /^\/api\/report\/([1-9][0-9]{0,8})$/;

async function report(url: URL, env: Env): Promise<Response> {
  const match = REPORT_PATH.exec(url.pathname);
  if (!match) return json({ error: 'not found' }, 404);
  const number = Number(match[1]);
  return respond(
    'report',
    'report:' + number,
    async () => getReport(env.GITHUB_REPO, await token(env), number, env.GITHUB_APP_ID ?? '', env.SITE_KV),
    (data) => ({ ...data }),
    // A 4xx can mean the report's access or visibility changed: never show its old content then.
    { ...deps(url, env), staleOn: isOutage },
  );
}

/** The newest release's desktop bundle, prereleases included. The download button falls back to the releases page. */
async function release(url: URL, env: Env): Promise<Response> {
  return respond(
    'release',
    'release',
    async () => newestBundle(env.GITHUB_REPO, await token(env)),
    (data) => ({ ...data }),
    deps(url, env),
  );
}

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);
    if (url.pathname === '/api/issues') {
      if (request.method !== 'GET') return json({ error: 'method not allowed' }, 405, { Allow: 'GET' });
      return issues(url, env);
    }
    if (url.pathname === '/api/release') {
      if (request.method !== 'GET') return json({ error: 'method not allowed' }, 405, { Allow: 'GET' });
      return release(url, env);
    }
    if (url.pathname.startsWith('/api/report/')) {
      if (request.method !== 'GET') return json({ error: 'method not allowed' }, 405, { Allow: 'GET' });
      return report(url, env);
    }
    if (url.pathname === '/api/form') {
      if (request.method !== 'GET') return json({ error: 'method not allowed' }, 405, { Allow: 'GET' });
      return json(formState(env));
    }
    if (url.pathname === '/api/submit') {
      // submit() answers 405 for anything but POST.
      return submit(request, env, { token: () => token(env), cache: defaultCache() });
    }
    if (url.pathname === '/api' || url.pathname.startsWith('/api/')) return json({ error: 'not found' }, 404);
    // /report/<anything> is one static page; its script reads the number from the address.
    if (url.pathname.startsWith('/report/') && (request.method === 'GET' || request.method === 'HEAD')) {
      return env.ASSETS.fetch(new Request(new URL('/report/', url).toString(), { method: request.method, headers: request.headers }));
    }
    return env.ASSETS.fetch(request);
  },
} satisfies ExportedHandler<Env>;
