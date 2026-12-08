import { generateKeyPairSync, verify } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import worker from '../src/index';
import type { Env } from '../src/env';
import { createAppJwt, getInstallationToken, pemToPkcs8, resetTokenCache, wrapPkcs1 } from '../src/github-app';

// One generated key for the run; made up for the tests, never a real one.
const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
const pkcs1Pem = privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();
const pkcs8Pem = privateKey.export({ type: 'pkcs8', format: 'pem' }).toString();
const pkcs1Der = new Uint8Array(privateKey.export({ type: 'pkcs1', format: 'der' }));
const pkcs8Der = new Uint8Array(privateKey.export({ type: 'pkcs8', format: 'der' }));

const REPO = 'example-owner/example-repo';
const TOKEN = 'fake-installation-token';

function decodePart(part: string): Record<string, unknown> {
  return JSON.parse(Buffer.from(part, 'base64url').toString('utf8')) as Record<string, unknown>;
}

function verifies(jwt: string): boolean {
  const [h, p, s] = jwt.split('.');
  return verify('RSA-SHA256', Buffer.from(h + '.' + p), publicKey, Buffer.from(s!, 'base64url'));
}

function makeEnv(overrides: Partial<Env> = {}): Env {
  return {
    ASSETS: { fetch: vi.fn(async () => new Response('asset', { status: 200 })) } as unknown as Fetcher,
    GITHUB_REPO: REPO,
    GITHUB_APP_ID: '12345',
    GITHUB_APP_INSTALLATION_ID: '67890',
    GITHUB_APP_PRIVATE_KEY: pkcs1Pem,
    ...overrides,
  };
}

const ISSUES = [
  { number: 9, title: 'Newest <b>bug</b>', created_at: '2026-12-03T10:00:00Z', html_url: 'https://github.com/x/9', labels: [{ name: 'bug' }, { name: 'in-progress' }, { name: 'P2' }] },
  { number: 8, title: 'A pull request', created_at: '2026-12-02T10:00:00Z', html_url: 'https://github.com/x/8', labels: [{ name: 'bug' }], pull_request: {} },
  { number: 7, title: 'Older bug', created_at: '2026-12-01T10:00:00Z', html_url: 'https://github.com/x/7', labels: [{ name: 'bug' }] },
];

const DL = 'https://github.com/' + REPO + '/releases/download/';

function asset(tag: string, name: string) {
  return { name, browser_download_url: DL + tag + '/' + name };
}

// Newest first, as GitHub lists them: a draft, a release without the bundle, then the one to pick.
const RELEASES = [
  { tag_name: 'v0.14.0-rc.1', draft: true, prerelease: true, published_at: null, html_url: 'https://github.com/' + REPO + '/releases/tag/v0.14.0-rc.1', assets: [asset('v0.14.0-rc.1', 'onenote-com-mcp.mcpb')] },
  { tag_name: 'v0.13.1-rc.1', draft: false, prerelease: true, published_at: '2026-12-06T10:00:00Z', html_url: 'https://github.com/' + REPO + '/releases/tag/v0.13.1-rc.1', assets: [asset('v0.13.1-rc.1', 'OneNoteMcp.exe')] },
  {
    tag_name: 'v0.13.0-rc.2',
    draft: false,
    prerelease: true,
    published_at: '2026-12-05T10:00:00Z',
    html_url: 'https://github.com/' + REPO + '/releases/tag/v0.13.0-rc.2',
    assets: [asset('v0.13.0-rc.2', 'onenote-com-mcp.mcpb'), asset('v0.13.0-rc.2', 'onenote-com-mcp.mcpb.sha256')],
  },
];

/** A KV namespace in memory: get (json), put, delete. */
function memoryKv(): KVNamespace {
  const store = new Map<string, string>();
  return {
    get: async (key: string, type?: string) => {
      const value = store.get(key);
      if (value === undefined) return null;
      return type === 'json' ? JSON.parse(value) : value;
    },
    put: async (key: string, value: string) => void store.set(key, value),
    delete: async (key: string) => void store.delete(key),
  } as unknown as KVNamespace;
}

type Handler = (url: string, init: RequestInit) => Response | Promise<Response>;

function mockGitHub(opts: { token?: Handler; issues?: Handler; releases?: Handler } = {}) {
  const calls: { url: string; init: RequestInit }[] = [];
  const tokenHandler: Handler =
    opts.token ?? (() => Response.json({ token: TOKEN, expires_at: new Date(Date.now() + 3600_000).toISOString() }, { status: 201 }));
  const issuesHandler: Handler = opts.issues ?? (() => Response.json(ISSUES));
  const releasesHandler: Handler = opts.releases ?? (() => Response.json(RELEASES));
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = String(input);
    calls.push({ url, init });
    if (url.includes('/access_tokens')) return tokenHandler(url, init);
    if (url.includes('/releases')) return releasesHandler(url, init);
    if (url.includes('/issues')) return issuesHandler(url, init);
    return new Response('unexpected', { status: 500 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return { calls, fetchMock };
}

async function call(path: string, env = makeEnv(), method = 'GET'): Promise<Response> {
  return worker.fetch(new Request('https://site.example' + path, { method }), env, {} as ExecutionContext);
}

let logs: string[];

beforeEach(() => {
  resetTokenCache();
  logs = [];
  vi.spyOn(console, 'log').mockImplementation((...args: unknown[]) => void logs.push(args.join(' ')));
  vi.spyOn(console, 'error').mockImplementation((...args: unknown[]) => void logs.push(args.join(' ')));
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('key format', () => {
  it('wraps a PKCS#1 key into exactly the PKCS#8 bytes Node exports', () => {
    expect(Buffer.from(wrapPkcs1(pkcs1Der)).equals(Buffer.from(pkcs8Der))).toBe(true);
    expect(Buffer.from(pemToPkcs8(pkcs1Pem)).equals(Buffer.from(pkcs8Der))).toBe(true);
  });

  it('passes a PKCS#8 key through', () => {
    expect(Buffer.from(pemToPkcs8(pkcs8Pem)).equals(Buffer.from(pkcs8Der))).toBe(true);
  });

  it('accepts a key pasted with literal \\n sequences', () => {
    const oneLine = pkcs1Pem.trim().replace(/\n/g, '\\n');
    expect(Buffer.from(pemToPkcs8(oneLine)).equals(Buffer.from(pkcs8Der))).toBe(true);
  });

  it('rejects a malformed key', () => {
    expect(() => pemToPkcs8('not a key')).toThrow();
  });

  it.each([
    ['PKCS#1', pkcs1Pem],
    ['PKCS#8', pkcs8Pem],
  ])('signs an app JWT from a %s key that verifies with the public key', async (_name, pem) => {
    const now = 1_800_000_000;
    const jwt = await createAppJwt('12345', pem, now);
    const [header, payload] = jwt.split('.');
    expect(decodePart(header!)).toEqual({ alg: 'RS256', typ: 'JWT' });
    expect(decodePart(payload!)).toEqual({ iat: now - 60, exp: now + 540, iss: '12345' });
    expect(verifies(jwt)).toBe(true);
  });
});

describe('installation token', () => {
  const creds = { appId: '12345', installationId: '67890', privateKey: pkcs1Pem };

  it('mints with the app JWT and GitHub headers, then reuses until 5 minutes before expiry', async () => {
    const now = Date.parse('2026-12-04T12:00:00Z');
    const { calls } = mockGitHub({
      token: () => Response.json({ token: TOKEN, expires_at: new Date(now + 60 * 60_000).toISOString() }, { status: 201 }),
    });
    expect(await getInstallationToken(creds, now)).toBe(TOKEN);
    const mint = calls[0]!;
    expect(mint.url).toBe('https://api.github.com/app/installations/67890/access_tokens');
    expect(mint.init.method).toBe('POST');
    const headers = mint.init.headers as Record<string, string>;
    expect(headers['User-Agent']).toBeTruthy();
    expect(headers['X-GitHub-Api-Version']).toBe('2022-11-28');
    expect(verifies(headers.Authorization!.replace(/^Bearer /, ''))).toBe(true);

    await getInstallationToken(creds, now + 54 * 60_000);
    expect(calls).toHaveLength(1);
    await getInstallationToken(creds, now + 56 * 60_000);
    expect(calls).toHaveLength(2);
  });
});

describe('GET /api/issues?list=bugs', () => {
  it('returns open bugs, newest first, without pull requests', async () => {
    const { calls } = mockGitHub();
    const response = await call('/api/issues?list=bugs');
    expect(response.status).toBe(200);
    expect(response.headers.get('Content-Type')).toContain('application/json');
    const body = (await response.json()) as { items: unknown[]; updated: string; stale?: boolean };
    expect(body.items).toEqual([
      { number: 9, title: 'Newest <b>bug</b>', status: 'being worked on', created: '2026-12-03T10:00:00Z', url: 'https://github.com/x/9' },
      { number: 7, title: 'Older bug', status: null, created: '2026-12-01T10:00:00Z', url: 'https://github.com/x/7' },
    ]);
    expect(Number.isNaN(Date.parse(body.updated))).toBe(false);
    expect(body.stale).toBeUndefined();
    const list = calls.find((c) => c.url.includes('/repos/'))!;
    const url = new URL(list.url);
    expect(url.pathname).toBe('/repos/' + REPO + '/issues');
    expect(url.searchParams.get('state')).toBe('open');
    expect(url.searchParams.get('labels')).toBe('bug');
    expect(url.searchParams.get('per_page')).toBe('100');
    const headers = list.init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer ' + TOKEN);
    expect(headers['User-Agent']).toBeTruthy();
    expect(headers['X-GitHub-Api-Version']).toBe('2022-11-28');
  });

  it('works with a PKCS#8 key too', async () => {
    mockGitHub();
    const response = await call('/api/issues?list=bugs', makeEnv({ GITHUB_APP_PRIVATE_KEY: pkcs8Pem }));
    expect(response.status).toBe(200);
  });

  it.each([
    ['GitHub 5xx on the list', { issues: () => new Response('down', { status: 503 }) }, '503'],
    ['GitHub 403 on the list', { issues: () => new Response('rate limited', { status: 403 }) }, '403'],
    ['bad App ID (token refused)', { token: () => new Response('bad credentials', { status: 401 }) }, '401'],
  ])('%s gives 502 unavailable and logs the status code only', async (_name, handlers, status) => {
    mockGitHub(handlers);
    const response = await call('/api/issues?list=bugs');
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'unavailable' });
    expect(logs.join('\n')).toContain(status);
  });

  it('a malformed key gives 502 and logs no key material', async () => {
    const { fetchMock } = mockGitHub();
    const response = await call('/api/issues?list=bugs', makeEnv({ GITHUB_APP_PRIVATE_KEY: 'garbage-secret-value' }));
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'unavailable' });
    expect(fetchMock).not.toHaveBeenCalled();
    expect(logs.join('\n')).not.toContain('garbage-secret-value');
  });

  it('missing secrets give 502', async () => {
    mockGitHub();
    const response = await call('/api/issues?list=bugs', makeEnv({ GITHUB_APP_PRIVATE_KEY: undefined }));
    expect(response.status).toBe(502);
  });

  it('never puts the token or key in a response or a log', async () => {
    mockGitHub({ issues: () => new Response('down', { status: 500 }) });
    const response = await call('/api/issues?list=bugs');
    const text = await response.text() + logs.join('\n');
    expect(text).not.toContain(TOKEN);
    expect(text).not.toContain('-----BEGIN');
  });
});

describe('routing', () => {
  it.each(['/api/issues', '/api/issues?list=nope', '/api/issues?list=BUGS'])('%s gives 400 unknown list', async (path) => {
    const { fetchMock } = mockGitHub();
    const response = await call(path);
    expect(response.status).toBe(400);
    expect(await response.json()).toEqual({ error: 'unknown list' });
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it.each(['/api/anything-else', '/api/', '/api/report', '/api/report/', '/api/report/abc', '/api/report/0', '/api/report/1/x', '/api/report/1234567890'])('%s gives 404 JSON', async (path) => {
    const response = await call(path);
    expect(response.status).toBe(404);
    expect(response.headers.get('Content-Type')).toContain('application/json');
  });

  it.each(['POST', 'PUT', 'DELETE'])('%s on /api/issues gives 405 JSON', async (method) => {
    const response = await call('/api/issues?list=bugs', makeEnv(), method);
    expect(response.status).toBe(405);
    expect(response.headers.get('Allow')).toBe('GET');
    expect(response.headers.get('Content-Type')).toContain('application/json');
  });

  it.each(['POST', 'DELETE'])('%s on /api/report/1 gives 405 JSON', async (method) => {
    const response = await call('/api/report/1', makeEnv(), method);
    expect(response.status).toBe(405);
    expect(response.headers.get('Allow')).toBe('GET');
  });

  it.each(['/report/12', '/report/', '/report/anything/at/all'])('%s serves the static /report/ page', async (path) => {
    const env = makeEnv();
    const response = await call(path, env);
    expect(await response.text()).toBe('asset');
    const asked = (env.ASSETS.fetch as unknown as { mock: { calls: [Request][] } }).mock.calls[0]![0];
    expect(new URL(asked.url).pathname).toBe('/report/');
  });

  it('sends every other path to the static assets', async () => {
    const env = makeEnv();
    const response = await call('/bugs/', env);
    expect(await response.text()).toBe('asset');
    expect(env.ASSETS.fetch).toHaveBeenCalledTimes(1);
  });
});


describe('GET /api/release', () => {
  it('returns the newest non-draft release with the bundle, prereleases included', async () => {
    const { calls } = mockGitHub();
    const response = await call('/api/release');
    expect(response.status).toBe(200);
    const body = (await response.json()) as Record<string, unknown>;
    expect(body).toMatchObject({
      tag: 'v0.13.0-rc.2',
      prerelease: true,
      published: '2026-12-05T10:00:00Z',
      mcpb: DL + 'v0.13.0-rc.2/onenote-com-mcp.mcpb',
      sha256: DL + 'v0.13.0-rc.2/onenote-com-mcp.mcpb.sha256',
      page: 'https://github.com/' + REPO + '/releases/tag/v0.13.0-rc.2',
    });
    expect(Number.isNaN(Date.parse(String(body.updated)))).toBe(false);
    expect(body.stale).toBeUndefined();
    const list = calls.find((c) => c.url.includes('/releases'))!;
    const url = new URL(list.url);
    expect(url.pathname).toBe('/repos/' + REPO + '/releases');
    expect(url.searchParams.get('per_page')).toBe('30');
    expect((list.init.headers as Record<string, string>).Authorization).toBe('Bearer ' + TOKEN);
  });

  it('gives sha256 null when the release has no hash file', async () => {
    mockGitHub({ releases: () => Response.json([{ ...RELEASES[2], assets: [asset('v0.13.0-rc.2', 'onenote-com-mcp.mcpb')] }]) });
    const body = (await (await call('/api/release')).json()) as Record<string, unknown>;
    expect(body.sha256).toBeNull();
  });

  it('gives 404 when none of the newest releases has the bundle', async () => {
    mockGitHub({ releases: () => Response.json([RELEASES[0], RELEASES[1]]) });
    const response = await call('/api/release');
    expect(response.status).toBe(404);
    expect(await response.json()).toEqual({ error: 'not found' });
  });

  it('ignores a download address that is not on GitHub', async () => {
    mockGitHub({ releases: () => Response.json([{ ...RELEASES[2], assets: [{ name: 'onenote-com-mcp.mcpb', browser_download_url: 'https://evil.example/x.mcpb' }] }]) });
    expect((await call('/api/release')).status).toBe(404);
  });

  it('serves the stored copy, marked stale, when GitHub fails', async () => {
    const env = makeEnv({ SITE_KV: memoryKv() });
    mockGitHub();
    expect((await call('/api/release', env)).status).toBe(200);
    vi.unstubAllGlobals();
    mockGitHub({ releases: () => new Response('down', { status: 503 }) });
    const response = await call('/api/release', env);
    expect(response.status).toBe(200);
    const body = (await response.json()) as Record<string, unknown>;
    expect(body.tag).toBe('v0.13.0-rc.2');
    expect(body.stale).toBe(true);
    expect(logs.join('\n')).toContain('503');
  });

  it('gives 502 when GitHub fails and nothing is stored', async () => {
    mockGitHub({ releases: () => new Response('down', { status: 503 }) });
    const response = await call('/api/release');
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'unavailable' });
  });

  it('gives 502 without the App credentials (previews), and never calls GitHub anonymously', async () => {
    const { fetchMock } = mockGitHub();
    const response = await call('/api/release', makeEnv({ GITHUB_APP_ID: undefined, GITHUB_APP_INSTALLATION_ID: undefined, GITHUB_APP_PRIVATE_KEY: undefined }));
    expect(response.status).toBe(502);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it.each(['POST', 'PUT', 'DELETE'])('%s gives 405 with Allow: GET', async (method) => {
    const { fetchMock } = mockGitHub();
    const response = await call('/api/release', makeEnv(), method);
    expect(response.status).toBe(405);
    expect(response.headers.get('Allow')).toBe('GET');
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
