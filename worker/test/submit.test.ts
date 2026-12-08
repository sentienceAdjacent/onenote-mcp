import { generateKeyPairSync } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import worker from '../src/index';
import type { Env } from '../src/env';
import { resetTokenCache } from '../src/github-app';
import { CAPS, fenced, issueBody, issueTitle, neutraliseMentions, submit } from '../src/submit';
import { unfence } from '../src/issues';

// Everything here is made up for the tests: the key, the names, the address and the secrets.
const { privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
const pkcs1Pem = privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();

const ORIGIN = 'https://site.example';
const REPO = 'example-owner/example-repo';
const TOKEN = 'fake-installation-token';
const SECRET = 'fake-turnstile-secret';
const SITE_KEY = 'fake-site-key';
const ADDRESS = '203.0.113.7';
const ZWJ = String.fromCharCode(0x200d);

const TITLE = 'Search misses a page called Trip plan';
const TEXT = 'I asked Claude to find Trip plan and it found nothing. Ask @robin-example.';

function makeEnv(overrides: Partial<Env> = {}): Env {
  return {
    ASSETS: { fetch: vi.fn(async () => new Response('asset')) } as unknown as Fetcher,
    GITHUB_REPO: REPO,
    GITHUB_APP_ID: '12345',
    GITHUB_APP_INSTALLATION_ID: '67890',
    GITHUB_APP_PRIVATE_KEY: pkcs1Pem,
    TURNSTILE_SECRET: SECRET,
    TURNSTILE_SITE_KEY: SITE_KEY,
    ...overrides,
  };
}

function dryEnv(overrides: Partial<Env> = {}): Env {
  return makeEnv({
    GITHUB_APP_ID: undefined,
    GITHUB_APP_INSTALLATION_ID: undefined,
    GITHUB_APP_PRIVATE_KEY: undefined,
    SUBMIT_DRY_RUN: 'true',
    ...overrides,
  });
}

function memoryKv(): KVNamespace & { store: Map<string, string> } {
  const store = new Map<string, string>();
  return {
    store,
    get: async (key: string, type?: string) => {
      const value = store.get(key);
      if (value === undefined) return null;
      return type === 'json' ? JSON.parse(value) : value;
    },
    put: async (key: string, value: string) => void store.set(key, value),
    delete: async (key: string) => void store.delete(key),
  } as unknown as KVNamespace & { store: Map<string, string> };
}

/** A Cache API stand-in that keeps entries in memory. */
function memoryCache(): Cache & { keys: string[] } {
  const entries = new Map<string, string>();
  return {
    get keys() {
      return [...entries.keys()];
    },
    match: async (request: Request) => (entries.has(request.url) ? new Response(entries.get(request.url)) : undefined),
    put: async (request: Request, response: Response) => void entries.set(request.url, await response.text()),
    delete: async () => true,
  } as unknown as Cache & { keys: string[] };
}

function failingCache(): Cache {
  return {
    match: async () => {
      throw new Error('cache down');
    },
    put: async () => {
      throw new Error('cache down');
    },
  } as unknown as Cache;
}

type Handler = (url: string, init: RequestInit) => Response | Promise<Response>;

interface Mock {
  calls: { url: string; init: RequestInit }[];
}

const PASS: Handler = () => Response.json({ success: true, action: 'report', hostname: 'site.example' });

function mockFetch(opts: { siteverify?: Handler; create?: Handler; labels?: Handler; token?: Handler } = {}): Mock {
  const calls: Mock['calls'] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
      const url = String(input);
      calls.push({ url, init });
      if (url.startsWith('https://challenges.cloudflare.com/')) return (opts.siteverify ?? PASS)(url, init);
      if (url.includes('/access_tokens')) {
        return (opts.token ?? (() => Response.json({ token: TOKEN, expires_at: new Date(Date.now() + 3600_000).toISOString() }, { status: 201 })))(url, init);
      }
      if (url.endsWith('/labels')) return (opts.labels ?? (() => Response.json([], { status: 200 })))(url, init);
      if (url.endsWith('/issues')) {
        return (
          opts.create ??
          (() =>
            Response.json(
              { number: 42, html_url: 'https://github.com/' + REPO + '/issues/42', labels: [{ name: 'from-site' }, { name: 'bug' }] },
              { status: 201 },
            ))
        )(url, init);
      }
      return new Response('unexpected', { status: 500 });
    }),
  );
  return { calls };
}

function report(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return { kind: 'bug', title: TITLE, body: TEXT, steps: '1. Open OneNote.\n2. Ask Claude.', version: '0.12.0', name: 'Robin Example', token: 'XXXX.DUMMY.TOKEN.XXXX', ...overrides };
}

function post(body: unknown, headers: Record<string, string> = {}, method = 'POST'): Request {
  return new Request(ORIGIN + '/api/submit', {
    method,
    headers: { 'Content-Type': 'application/json', Origin: ORIGIN, 'CF-Connecting-IP': ADDRESS, ...headers },
    body: method === 'GET' || method === 'HEAD' ? undefined : typeof body === 'string' ? body : JSON.stringify(body),
  });
}

async function send(request: Request, env: Env, cache?: Cache): Promise<Response> {
  return submit(request, env, {
    token: async () => {
      const { getInstallationToken } = await import('../src/github-app');
      return getInstallationToken({ appId: env.GITHUB_APP_ID!, installationId: env.GITHUB_APP_INSTALLATION_ID!, privateKey: env.GITHUB_APP_PRIVATE_KEY! });
    },
    cache,
  });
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

/** Nothing the sender typed, their address, a token or a secret may appear in a log. */
function expectCleanLogs(): void {
  const text = logs.join('\n');
  for (const secret of [TITLE, TEXT, 'Robin Example', ADDRESS, SECRET, TOKEN, 'DUMMY', '-----BEGIN']) {
    expect(text).not.toContain(secret);
  }
}

describe('GET /api/form', () => {
  async function form(env: Env, method = 'GET') {
    return worker.fetch(new Request(ORIGIN + '/api/form', { method }), env, {} as ExecutionContext);
  }

  it('is open with the site key when everything is set', async () => {
    const response = await form(makeEnv());
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ open: true, siteKey: SITE_KEY, dryRun: false });
  });

  it('is open in dry run without App credentials', async () => {
    expect(await (await form(dryEnv())).json()).toEqual({ open: true, siteKey: SITE_KEY, dryRun: true });
  });

  it.each([
    ['the off switch is set', { REPORTS_PAUSED: 'yes' }],
    ['the Turnstile secret is missing', { TURNSTILE_SECRET: undefined }],
    ['the site key is missing', { TURNSTILE_SITE_KEY: '' }],
    ['the App key is missing outside dry run', { GITHUB_APP_PRIVATE_KEY: undefined }],
  ])('is closed, without a site key, when %s', async (_name, overrides) => {
    const response = await form(makeEnv(overrides as Partial<Env>));
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ open: false, dryRun: false });
  });

  it('is closed in dry run when paused', async () => {
    expect(await (await form(dryEnv({ REPORTS_PAUSED: '1' }))).json()).toEqual({ open: false, dryRun: true });
  });

  it('answers 405 to POST', async () => {
    const response = await form(makeEnv(), 'POST');
    expect(response.status).toBe(405);
    expect(response.headers.get('Allow')).toBe('GET');
  });
});

describe('POST /api/submit: filed', () => {
  it('files the issue through the App, labels it, writes the record and returns the links', async () => {
    const { calls } = mockFetch();
    const kv = memoryKv();
    const response = await worker.fetch(post(report()), makeEnv({ SITE_KV: kv }), {} as ExecutionContext);
    expect(response.status).toBe(201);
    expect(await response.json()).toEqual({ number: 42, issueUrl: 'https://github.com/' + REPO + '/issues/42', reportUrl: ORIGIN + '/report/42' });

    const verify = calls.find((c) => c.url.startsWith('https://challenges.cloudflare.com/'))!;
    expect(verify.url).toBe('https://challenges.cloudflare.com/turnstile/v0/siteverify');
    const form = new URLSearchParams(String(verify.init.body));
    expect(form.get('secret')).toBe(SECRET);
    expect(form.get('response')).toBe('XXXX.DUMMY.TOKEN.XXXX');
    expect(form.has('remoteip')).toBe(false);
    expect(String(verify.init.body)).not.toContain(ADDRESS);

    const create = calls.find((c) => c.url.endsWith('/issues'))!;
    expect(create.url).toBe('https://api.github.com/repos/' + REPO + '/issues');
    expect((create.init.headers as Record<string, string>).Authorization).toBe('Bearer ' + TOKEN);
    const sent = JSON.parse(String(create.init.body)) as { title: string; body: string; labels: string[] };
    expect(sent.labels).toEqual(['from-site', 'bug']);
    expect(sent.title).toBe(TITLE);
    expect(sent.body.startsWith("_Sent from the site's report form. Sender not verified by GitHub._")).toBe(true);
    expect(sent.body).toContain('### What happened?\n\n```\nI asked Claude');
    // Inside a code block GitHub makes no mentions, so the text goes in unchanged.
    expect(sent.body).toContain('Ask @robin-example.\n```');
    expect(sent.body).toContain('### Steps to make it happen again\n\n```\n1. Open OneNote.\n2. Ask Claude.');
    expect(sent.body).toContain('### Credit\n\n```\nRobin Example\n```');
    expect(calls.some((c) => c.url.endsWith('/labels'))).toBe(false);

    expect(JSON.parse(kv.store.get('report:42')!)).toMatchObject({ v: 1, number: 42 });
    expectCleanLogs();
  });

  it('files a request with the request label and no steps heading', async () => {
    const { calls } = mockFetch({
      create: () => Response.json({ number: 43, html_url: 'https://github.com/' + REPO + '/issues/43', labels: ['from-site', 'request'] }, { status: 201 }),
    });
    const response = await send(post(report({ kind: 'request', steps: '' })), makeEnv());
    expect(response.status).toBe(201);
    const sent = JSON.parse(String(calls.find((c) => c.url.endsWith('/issues'))!.init.body)) as { body: string; labels: string[] };
    expect(sent.labels).toEqual(['from-site', 'request']);
    expect(sent.body).toContain('### What would you like?');
    expect(sent.body).not.toContain('Steps');
  });

  it('still returns the report when the record write fails', async () => {
    mockFetch();
    const kv = { put: async () => { throw new Error('kv down'); }, get: async () => null } as unknown as KVNamespace;
    const response = await send(post(report()), makeEnv({ SITE_KV: kv }));
    expect(response.status).toBe(201);
  });

  it('adds labels GitHub dropped', async () => {
    const { calls } = mockFetch({
      create: () => Response.json({ number: 44, html_url: 'https://github.com/' + REPO + '/issues/44', labels: [{ name: 'bug' }] }, { status: 201 }),
    });
    const response = await send(post(report()), makeEnv());
    expect(response.status).toBe(201);
    const labels = calls.find((c) => c.url.endsWith('/labels'))!;
    expect(labels.url).toBe('https://api.github.com/repos/' + REPO + '/issues/44/labels');
    expect(JSON.parse(String(labels.init.body))).toEqual({ labels: ['from-site'] });
  });

  it('logs a failed label add by status and still returns the report', async () => {
    mockFetch({
      create: () => Response.json({ number: 45, html_url: 'https://github.com/' + REPO + '/issues/45', labels: [] }, { status: 201 }),
      labels: () => new Response('nope', { status: 403 }),
    });
    const response = await send(post(report()), makeEnv());
    expect(response.status).toBe(201);
    expect(logs.join('\n')).toContain('labels not added, status 403');
    expectCleanLogs();
  });
});

describe('POST /api/submit: dry run', () => {
  it('checks the token, then returns the issue it would file and never calls GitHub', async () => {
    // The test keys answer success with no action or hostname.
    const { calls } = mockFetch({ siteverify: () => Response.json({ success: true }) });
    const kv = memoryKv();
    const response = await worker.fetch(post(report()), dryEnv({ SITE_KV: kv }), {} as ExecutionContext);
    expect(response.status).toBe(200);
    const body = (await response.json()) as { dryRun: boolean; title: string; labels: string[]; body: string };
    expect(body.dryRun).toBe(true);
    expect(body.title).toBe(TITLE);
    expect(body.labels).toEqual(['from-site', 'bug']);
    expect(body.body).toContain('```\nI asked Claude');
    expect(calls.some((c) => c.url.includes('api.github.com'))).toBe(false);
    expect(calls).toHaveLength(1);
    expect(kv.store.size).toBe(0);
    expectCleanLogs();
  });

  it('even with App credentials present, never calls GitHub', async () => {
    const { calls } = mockFetch({ siteverify: () => Response.json({ success: true }) });
    const response = await send(post(report()), makeEnv({ SUBMIT_DRY_RUN: 'true' }));
    expect(response.status).toBe(200);
    expect(calls.some((c) => c.url.includes('api.github.com'))).toBe(false);
  });
});

describe('POST /api/submit: bad input', () => {
  it.each([
    ['unknown kind', report({ kind: 'question' }), 'kind'],
    ['missing kind', report({ kind: undefined }), 'kind'],
    ['empty title', report({ title: '   ' }), 'title'],
    ['empty text', report({ body: '' }), 'body'],
    ['missing token', report({ token: undefined }), 'token'],
    ['title over cap', report({ title: 'x'.repeat(CAPS.title + 1) }), 'title'],
    ['text over cap', report({ body: 'x'.repeat(CAPS.body + 1) }), 'body'],
    ['steps over cap', report({ steps: 'x'.repeat(CAPS.steps + 1) }), 'steps'],
    ['version over cap', report({ version: 'x'.repeat(CAPS.version + 1) }), 'version'],
    ['name over cap', report({ name: 'x'.repeat(CAPS.name + 1) }), 'name'],
    ['token over cap', report({ token: 'x'.repeat(CAPS.token + 1) }), 'token'],
    ['steps on a request', report({ kind: 'request' }), 'steps'],
    ['a number for a field', report({ version: 12 }), 'version'],
  ])('%s gives 400 invalid naming the field', async (_name, body, field) => {
    const { calls } = mockFetch();
    const response = await send(post(body), makeEnv());
    expect(response.status).toBe(400);
    expect(await response.json()).toEqual({ error: 'invalid', field });
    expect(calls).toHaveLength(0);
  });

  it('accepts fields exactly at their caps', async () => {
    mockFetch();
    const response = await send(
      post(report({ title: 'x'.repeat(CAPS.title), body: 'x'.repeat(CAPS.body), steps: 'x'.repeat(CAPS.steps), version: 'x'.repeat(CAPS.version), name: 'x'.repeat(CAPS.name) })),
      makeEnv(),
    );
    expect(response.status).toBe(201);
  });

  it.each([
    ['not JSON', 'not json at all'],
    ['a JSON array', '[1,2]'],
    ['JSON null', 'null'],
  ])('%s gives 400 invalid', async (_name, raw) => {
    const { calls } = mockFetch();
    const response = await send(post(raw), makeEnv());
    expect(response.status).toBe(400);
    expect(await response.json()).toEqual({ error: 'invalid' });
    expect(calls).toHaveLength(0);
  });

  it('a body over 32 KB gives 413', async () => {
    const { calls } = mockFetch();
    const response = await send(post(JSON.stringify(report({ body: 'x'.repeat(40_000) }))), makeEnv());
    expect(response.status).toBe(413);
    expect(calls).toHaveLength(0);
  });

  it('a chunked body with no length over 32 KB gives 413, and the stream is cancelled', async () => {
    const { calls } = mockFetch();
    let pulled = 0;
    let cancelled = false;
    const chunk = new TextEncoder().encode('x'.repeat(8 * 1024));
    const stream = new ReadableStream<Uint8Array>({
      pull(controller) {
        pulled++;
        if (pulled > 100) controller.close();
        else controller.enqueue(chunk);
      },
      cancel() {
        cancelled = true;
      },
    });
    const request = new Request(ORIGIN + '/api/submit', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Origin: ORIGIN, 'CF-Connecting-IP': ADDRESS },
      body: stream,
      duplex: 'half',
    } as RequestInit);
    expect(request.headers.get('Content-Length')).toBeNull();
    const response = await send(request, makeEnv());
    expect(response.status).toBe(413);
    expect(cancelled).toBe(true);
    expect(pulled).toBeLessThan(10);
    expect(calls).toHaveLength(0);
  });

  it('a body that understates its length is still counted', async () => {
    mockFetch();
    const response = await send(post(JSON.stringify(report({ body: 'x'.repeat(40_000) })), { 'Content-Length': '10' }), makeEnv());
    expect(response.status).toBe(413);
  });

  it('a declared length over 32 KB gives 413 before reading', async () => {
    mockFetch();
    const response = await send(post(report(), { 'Content-Length': String(64 * 1024) }), makeEnv());
    expect(response.status).toBe(413);
  });
});

describe('POST /api/submit: refusals', () => {
  it.each([
    ['missing', { Origin: '' }],
    ['another site', { Origin: 'https://elsewhere.example' }],
  ])('Origin %s gives 403 forbidden', async (_name, headers) => {
    const { calls } = mockFetch();
    const request = post(report(), headers);
    if (headers.Origin === '') request.headers.delete('Origin');
    const response = await send(request, makeEnv());
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: 'forbidden' });
    expect(calls).toHaveLength(0);
  });

  it.each([
    ['the off switch', { REPORTS_PAUSED: 'paused' }],
    ['no Turnstile secret', { TURNSTILE_SECRET: undefined }],
    ['no site key', { TURNSTILE_SITE_KEY: undefined }],
    ['no App credentials outside dry run', { GITHUB_APP_ID: undefined }],
  ])('%s gives 503 paused', async (_name, overrides) => {
    const { calls } = mockFetch();
    const response = await send(post(report()), makeEnv(overrides as Partial<Env>));
    expect(response.status).toBe(503);
    expect(await response.json()).toEqual({ error: 'paused' });
    expect(calls).toHaveLength(0);
  });

  it.each(['GET', 'PUT', 'DELETE'])('%s gives 405 with Allow: POST', async (method) => {
    const response = await worker.fetch(post(report(), {}, method), makeEnv(), {} as ExecutionContext);
    expect(response.status).toBe(405);
    expect(response.headers.get('Allow')).toBe('POST');
  });
});

describe('POST /api/submit: rate limit', () => {
  it('gives 429 when the binding says no, keyed by a hash and never the address', async () => {
    const { calls } = mockFetch();
    const limit = vi.fn(async () => ({ success: false }));
    const response = await send(post(report()), makeEnv({ SUBMIT_LIMITER: { limit } as unknown as RateLimit }));
    expect(response.status).toBe(429);
    expect(await response.json()).toEqual({ error: 'too-many' });
    const key = (limit.mock.calls[0] as unknown as [{ key: string }])[0].key;
    expect(key).toMatch(/^[0-9a-f]{64}$/);
    expect(key).not.toContain(ADDRESS);
    expect(calls).toHaveLength(0);
  });

  it('skips the check when the binding fails', async () => {
    mockFetch();
    const limit = vi.fn(async () => {
      throw new Error('limiter down');
    });
    const response = await send(post(report()), makeEnv({ SUBMIT_LIMITER: { limit } as unknown as RateLimit }));
    expect(response.status).toBe(201);
  });

  it('skips the check when the binding is absent', async () => {
    mockFetch();
    expect((await send(post(report()), makeEnv())).status).toBe(201);
  });
});

describe('POST /api/submit: duplicates', () => {
  it('refuses the same report from the same address within the minute, with no text in the cache key', async () => {
    mockFetch();
    const cache = memoryCache();
    expect((await send(post(report()), makeEnv(), cache)).status).toBe(201);
    const again = await send(post(report()), makeEnv(), cache);
    expect(again.status).toBe(409);
    expect(await again.json()).toEqual({ error: 'duplicate' });
    expect(cache.keys).toHaveLength(1);
    expect(cache.keys[0]).toMatch(/^https:\/\/site\.example\/__submit\/[0-9a-f]{64}$/);
  });

  it('lets a different report or another address through', async () => {
    mockFetch();
    const cache = memoryCache();
    expect((await send(post(report()), makeEnv(), cache)).status).toBe(201);
    expect((await send(post(report({ title: 'Another title' })), makeEnv(), cache)).status).toBe(201);
    expect((await send(post(report(), { 'CF-Connecting-IP': '198.51.100.9' }), makeEnv(), cache)).status).toBe(201);
  });

  it('does not mark a report that was not sent', async () => {
    mockFetch({ create: () => new Response('down', { status: 502 }) });
    const cache = memoryCache();
    expect((await send(post(report()), makeEnv(), cache)).status).toBe(502);
    expect(cache.keys).toHaveLength(0);
  });

  it('skips the rule when the cache fails', async () => {
    mockFetch();
    const cache = failingCache();
    expect((await send(post(report()), makeEnv(), cache)).status).toBe(201);
    expect((await send(post(report()), makeEnv(), cache)).status).toBe(201);
  });
});

describe('POST /api/submit: Turnstile', () => {
  it.each([
    ['success false', () => Response.json({ success: false, 'error-codes': ['invalid-input-response'] })],
    ['the wrong action', () => Response.json({ success: true, action: 'login', hostname: 'site.example' })],
    ['the wrong hostname', () => Response.json({ success: true, action: 'report', hostname: 'elsewhere.example' })],
    ['no action or hostname (outside dry run)', () => Response.json({ success: true })],
  ])('%s gives 403 check-failed and files nothing', async (_name, siteverify) => {
    const { calls } = mockFetch({ siteverify: siteverify as Handler });
    const response = await send(post(report()), makeEnv());
    expect(response.status).toBe(403);
    expect(await response.json()).toEqual({ error: 'check-failed' });
    expect(calls.some((c) => c.url.includes('api.github.com'))).toBe(false);
    expectCleanLogs();
  });

  it.each([
    ['a 5xx', () => new Response('down', { status: 503 }), '503'],
    ['a network failure', () => Promise.reject(new TypeError('network')), '0'],
    ['a timeout', () => Promise.reject(new DOMException('timed out', 'TimeoutError')), '0'],
    ['an answer that is not JSON', () => new Response('<html>', { status: 200 }), '200'],
  ])('%s gives 502 check-unavailable and logs the status', async (_name, siteverify, status) => {
    const { calls } = mockFetch({ siteverify: siteverify as Handler });
    const response = await send(post(report()), makeEnv());
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'check-unavailable' });
    expect(logs.join('\n')).toContain('check unavailable, status ' + status);
    expect(calls.some((c) => c.url.includes('api.github.com'))).toBe(false);
    expectCleanLogs();
  });

  it('gives siteverify a 10 s timeout', async () => {
    const { calls } = mockFetch();
    await send(post(report()), makeEnv());
    const verify = calls.find((c) => c.url.startsWith('https://challenges.cloudflare.com/'))!;
    expect(verify.init.signal).toBeInstanceOf(AbortSignal);
  });
});

describe('POST /api/submit: not sent', () => {
  it.each([
    ['GitHub refuses the issue', { create: () => new Response('nope', { status: 422 }) }, '422'],
    ['GitHub is down', { create: () => new Response('down', { status: 503 }) }, '503'],
    ['the network fails', { create: () => Promise.reject(new TypeError('network')) }, '0'],
    ['the token is refused', { token: () => new Response('bad', { status: 401 }) }, '401'],
  ])('%s gives 502 not-sent, once, with no retry', async (_name, handlers, status) => {
    const { calls } = mockFetch(handlers as Parameters<typeof mockFetch>[0]);
    const response = await send(post(report()), makeEnv());
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'not-sent' });
    expect(calls.filter((c) => c.url.endsWith('/issues')).length).toBeLessThanOrEqual(1);
    expect(logs.join('\n')).toContain('not sent, status ' + status);
    expectCleanLogs();
  });
});

describe('responses and logs carry no secrets', () => {
  it('no response contains the address, the secret or the App token', async () => {
    mockFetch();
    const bodies: string[] = [];
    for (const env of [makeEnv(), dryEnv(), makeEnv({ REPORTS_PAUSED: '1' })]) {
      resetTokenCache();
      bodies.push(await (await send(post(report()), env)).text());
    }
    const text = bodies.join('\n');
    expect(text).not.toContain(ADDRESS);
    expect(text).not.toContain(SECRET);
    expect(text).not.toContain(TOKEN);
    expectCleanLogs();
  });
});

describe('text helpers', () => {
  it('puts a zero-width joiner after every @', () => {
    expect(neutraliseMentions('@a and @b@c')).toBe('@' + ZWJ + 'a and @' + ZWJ + 'b@' + ZWJ + 'c');
  });

  it('stops HTML entities from forming an @ (&#64;, &#x40;, &commat;)', () => {
    for (const entity of ['&#64;', '&#x40;', '&#X40;', '&commat;', '&#064;']) {
      const out = neutraliseMentions(entity + 'robin-example');
      expect(out).not.toMatch(/&(#[0-9]+|#x[0-9a-f]+|[a-z]+);/i);
      expect(out.startsWith('&' + ZWJ)).toBe(true);
    }
  });

  it('title: no mention, entity or reference can form', () => {
    const title = issueTitle({ title: '@robin &#64;sam &#x40;kim &commat;max #123 example-owner/other#4' });
    expect(title).not.toMatch(/&(#[0-9]+|#x[0-9a-f]+|[a-z]+);/i);
    for (const c of ['@', '&', '#']) {
      expect(title.split(c).slice(1).every((rest) => rest.startsWith(ZWJ))).toBe(true);
    }
    expect(title).toContain('#' + ZWJ + '123');
    expect(title).toContain('other#' + ZWJ + '4');
  });

  it('body: every field is a code block, so mentions, entities and references stay inert', () => {
    const fields = {
      kind: 'bug' as const,
      title: 't',
      body: 'ask &#x40;kim or @lee about #123 and example-owner/other#4',
      steps: '1. ping &commat;max',
      version: '&#64;0.1',
      name: '@pat',
    };
    const body = issueBody(fields);
    expect(body).toContain('### What happened?\n\n```\nask &#x40;kim or @lee about #123 and example-owner/other#4\n```');
    expect(body).toContain('### Steps to make it happen again\n\n```\n1. ping &commat;max\n```');
    expect(body).toContain('### Version\n\n```\n&#64;0.1\n```');
    expect(body).toContain('### Credit\n\n```\n@pat\n```');
    // Outside the code blocks, only our own text.
    const outside = body.split(/```[\s\S]*?```/).join('');
    expect(outside).not.toMatch(/[@&]|#[0-9]/);
  });

  it('the fence is longer than any backtick run in the text, so the text cannot close it', () => {
    expect(fenced('plain')).toBe('```\nplain\n```');
    expect(fenced('a ``` b')).toBe('````\na ``` b\n````');
    expect(fenced('`````\n@x\n`````')).toBe('``````\n`````\n@x\n`````\n``````');
    expect(fenced('one\r\ntwo')).toBe('```\none\ntwo\n```');
  });

  it('a heading in user text stays inside the code block', () => {
    const body = issueBody({ kind: 'bug', title: 't', body: '## Heading\n\n- list', steps: '', version: '', name: '' });
    expect(body).toContain('```\n## Heading\n\n- list\n```');
    expect(body).not.toContain('Version');
    expect(body).not.toContain('Credit');
  });

  it('keeps a title on one line and neutralises mentions in it', () => {
    expect(issueTitle({ title: 'two\nlines @robin' })).toBe('two lines @' + ZWJ + 'robin');
  });
});

describe('unfence (report page)', () => {
  it('gives back the text as typed for a body the form filed', () => {
    const typed = {
      kind: 'bug' as const,
      title: 't',
      body: 'line one\n\nuses ``` and `code`\n@robin #12',
      steps: '1. a\n2. b',
      version: '0.1',
      name: 'Robin Example',
    };
    expect(unfence(issueBody(typed))).toBe(
      "_Sent from the site's report form. Sender not verified by GitHub._\n\n" +
        '### What happened?\n\nline one\n\nuses ``` and `code`\n@robin #12\n\n' +
        '### Steps to make it happen again\n\n1. a\n2. b\n\n' +
        '### Version\n\n0.1\n\n' +
        '### Credit\n\nRobin Example\n',
    );
  });

  it('keeps a fenced text whose own lines are backtick fences shorter than the outer one', () => {
    const text = '```\ninner\n```';
    expect(unfence(fenced(text))).toBe(text);
  });

  it('leaves an unclosed fence, a fence with a language, and indented fences alone', () => {
    expect(unfence('a\n```\nb')).toBe('a\n```\nb');
    expect(unfence('```js\nx\n```js')).toBe('```js\nx\n```js');
    expect(unfence(' ```\nx\n ```')).toBe(' ```\nx\n ```');
    expect(unfence('````\nx\n```')).toBe('````\nx\n```');
  });

  it('leaves a body with no fences unchanged', () => {
    expect(unfence('> quoted\nplain')).toBe('> quoted\nplain');
  });
});
