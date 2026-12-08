// Live lists, report pages, the two cache layers and the report record (story: live lists and report pages).
import { generateKeyPairSync } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import worker from '../src/index';
import type { Env } from '../src/env';
import { cached, FRESH_SECONDS, isOutage, KV_REWRITE_MS, kvCacheKey, STALE_MAX_MS } from '../src/cache';
import { GitHubError, resetTokenCache } from '../src/github-app';
import { backlogRows, bugsRows, isShownReply, MAX_PAGES, nextLink, plainStatus, type GitHubIssue } from '../src/issues';
import { readReportRecord, reportRecordKey, writeReportRecord } from '../src/reports';

const { privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
const pem = privateKey.export({ type: 'pkcs1', format: 'pem' }).toString();
const REPO = 'example-owner/example-repo';
const API = 'https://api.github.com';
const REPO_URL = API + '/repos/' + REPO;
const TOKEN = 'fake-installation-token';
const APP_ID = '12345';

// --- fakes -------------------------------------------------------------------------------------------

class FakeKV {
  store = new Map<string, string>();
  puts: string[] = [];
  gets = 0;
  failGet = false;
  failPut = false;
  async get(key: string, type?: string): Promise<unknown> {
    this.gets++;
    if (this.failGet) throw new Error('kv get down');
    const value = this.store.get(key);
    if (value === undefined) return null;
    return type === 'json' ? JSON.parse(value) : value;
  }
  async put(key: string, value: string): Promise<void> {
    if (this.failPut) throw new Error('kv put down');
    this.puts.push(key);
    this.store.set(key, value);
  }
  deletes: string[] = [];
  async delete(key: string): Promise<void> {
    this.deletes.push(key);
    this.store.delete(key);
  }
}

class FakeCache {
  store = new Map<string, string>();
  puts = 0;
  failMatch = false;
  failPut = false;
  async match(request: Request): Promise<Response | undefined> {
    if (this.failMatch) throw new Error('cache down');
    const value = this.store.get(request.url);
    return value === undefined ? undefined : new Response(value);
  }
  async put(request: Request, response: Response): Promise<void> {
    if (this.failPut) throw new Error('cache down');
    this.puts++;
    this.store.set(request.url, await response.text());
  }
}

function makeEnv(kv?: FakeKV, overrides: Partial<Env> = {}): Env {
  return {
    ASSETS: { fetch: vi.fn(async () => new Response('asset')) } as unknown as Fetcher,
    GITHUB_REPO: REPO,
    GITHUB_APP_ID: APP_ID,
    GITHUB_APP_INSTALLATION_ID: '67890',
    GITHUB_APP_PRIVATE_KEY: pem,
    ...(kv ? { SITE_KV: kv as unknown as KVNamespace } : {}),
    ...overrides,
  };
}

type Handler = (url: URL, init: RequestInit) => Response | Promise<Response>;

/** Mocks fetch. Routes by path; anything else is a 500 so a stray call shows up. */
function mockGitHub(routes: Record<string, Handler>) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init: RequestInit = {}) => {
    const url = new URL(String(input));
    calls.push({ url: url.toString(), init });
    if (url.pathname.endsWith('/access_tokens')) {
      return Response.json({ token: TOKEN, expires_at: new Date(Date.now() + 3600_000).toISOString() }, { status: 201 });
    }
    const handler = routes[url.pathname];
    return handler ? handler(url, init) : new Response('unexpected', { status: 500 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return { calls, fetchMock, githubCalls: () => calls.filter((c) => !c.url.endsWith('/access_tokens')) };
}

async function call(path: string, env: Env): Promise<Response> {
  return worker.fetch(new Request('https://site.example' + path), env, {} as ExecutionContext);
}

function issue(number: number, labels: string[], extra: Partial<GitHubIssue> = {}): GitHubIssue {
  return {
    number,
    title: 'Issue ' + number,
    created_at: '2026-12-0' + ((number % 9) + 1) + 'T10:00:00Z',
    html_url: 'https://github.com/' + REPO + '/issues/' + number,
    repository_url: REPO_URL,
    state: 'open',
    body: 'Body ' + number,
    labels: labels.map((name) => ({ name })),
    ...extra,
  };
}

let logs: string[];
let cache: FakeCache;

beforeEach(() => {
  resetTokenCache();
  logs = [];
  cache = new FakeCache();
  vi.stubGlobal('caches', { default: cache });
  vi.spyOn(console, 'log').mockImplementation((...args: unknown[]) => void logs.push(args.join(' ')));
  vi.spyOn(console, 'error').mockImplementation((...args: unknown[]) => void logs.push(args.join(' ')));
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

// --- pure mapping ------------------------------------------------------------------------------------

describe('plain status', () => {
  it.each([
    [['review', 'in-progress', 'backlog'], 'nearly done'],
    [['in-progress', 'backlog'], 'being worked on'],
    [['backlog', 'P2', 'hitl'], 'planned'],
    [['P2', 'hitl', 'risk:high'], null],
    [[], null],
  ])('%j gives %j', (labels, expected) => {
    expect(plainStatus(labels.map((name) => ({ name })))).toBe(expected);
  });

  it('accepts plain string labels', () => {
    expect(plainStatus(['review'])).toBe('nearly done');
  });
});

describe('rows', () => {
  const all = [
    issue(1, ['bug', 'backlog']),
    issue(2, ['story', 'in-progress', 'P2']),
    issue(3, ['request']),
    issue(4, ['story', 'bug']),
    issue(5, ['story', 'epic']),
    issue(6, ['request', 'spike']),
    issue(7, ['hitl']),
    issue(8, ['story'], { pull_request: {} }),
  ];

  it('bugs: labelled bug, no pull requests', () => {
    expect(bugsRows(all).map((r) => r.number)).toEqual([1, 4]);
  });

  it('backlog: story or request, not bug, epic or spike, no pull requests', () => {
    expect(backlogRows(all).map((r) => r.number)).toEqual([2, 3]);
  });

  it('a row carries only number, title, status, created and url', () => {
    expect(backlogRows(all)[0]).toEqual({
      number: 2,
      title: 'Issue 2',
      status: 'being worked on',
      created: all[1]!.created_at,
      url: all[1]!.html_url,
    });
  });
});

describe('Link header', () => {
  it('finds rel="next" among others', () => {
    const header = '<' + API + '/x?page=1>; rel="prev", <' + API + '/x?page=3>; rel="next", <' + API + '/x?page=9>; rel="last"';
    expect(nextLink(header)).toBe(API + '/x?page=3');
  });

  it('ignores a next link off the GitHub API, so the token never goes elsewhere', () => {
    expect(nextLink('<https://evil.example/x?page=2>; rel="next"')).toBeNull();
    expect(nextLink(null)).toBeNull();
  });
});

describe('who a reply is shown from', () => {
  it.each([
    [{ user: { type: 'User' }, author_association: 'OWNER' }, true],
    [{ user: { type: 'User' }, author_association: 'MEMBER' }, true],
    [{ user: { type: 'User' }, author_association: 'CONTRIBUTOR' }, false],
    [{ user: { type: 'User' }, author_association: 'NONE' }, false],
    [{ user: { type: 'Bot' }, author_association: 'NONE' }, false],
    [{ user: { type: 'Bot' }, author_association: 'MEMBER' }, false],
    [{ user: { type: 'Bot' }, author_association: 'NONE', performed_via_github_app: { id: 12345 } }, true],
    [{ user: { type: 'Bot' }, author_association: 'NONE', performed_via_github_app: { id: 99 } }, false],
  ])('%j gives %s', (comment, expected) => {
    expect(isShownReply({ created_at: '2026-12-01T00:00:00Z', ...comment }, APP_ID)).toBe(expected);
  });
});

// --- lists through the Worker --------------------------------------------------------------------------

describe('GET /api/issues', () => {
  it('backlog asks GitHub for all open issues and filters them', async () => {
    const { githubCalls } = mockGitHub({
      ['/repos/' + REPO + '/issues']: () =>
        Response.json([issue(3, ['story', 'review']), issue(2, ['bug']), issue(1, ['request', 'backlog'])]),
    });
    const response = await call('/api/issues?list=backlog', makeEnv());
    expect(response.status).toBe(200);
    const body = (await response.json()) as { items: { number: number; status: string | null }[]; updated: string };
    expect(body.items.map((i) => [i.number, i.status])).toEqual([
      [3, 'nearly done'],
      [1, 'planned'],
    ]);
    const url = new URL(githubCalls()[0]!.url);
    expect(url.searchParams.get('labels')).toBeNull();
    expect(url.searchParams.get('state')).toBe('open');
    expect(url.searchParams.get('sort')).toBe('created');
    expect(url.searchParams.get('direction')).toBe('desc');
  });

  it('follows Link rel="next" across pages', async () => {
    const path = '/repos/' + REPO + '/issues';
    mockGitHub({
      [path]: (url) => {
        const page = Number(url.searchParams.get('page') ?? '1');
        const headers: Record<string, string> = {};
        if (page < 3) headers.Link = '<' + API + path + '?state=open&labels=bug&per_page=100&page=' + (page + 1) + '>; rel="next"';
        const items = Array.from({ length: page < 3 ? 100 : 5 }, (_, i) => issue(1000 - (page - 1) * 100 - i, ['bug']));
        return Response.json(items, { headers });
      },
    });
    const response = await call('/api/issues?list=bugs', makeEnv());
    const body = (await response.json()) as { items: unknown[] };
    expect(body.items).toHaveLength(205);
  });

  it('stops after ' + MAX_PAGES + ' pages', async () => {
    const path = '/repos/' + REPO + '/issues';
    const { githubCalls } = mockGitHub({
      [path]: (url) => {
        const page = Number(url.searchParams.get('page') ?? '1');
        return Response.json([issue(page, ['bug'])], {
          headers: { Link: '<' + API + path + '?page=' + (page + 1) + '>; rel="next"' },
        });
      },
    });
    const body = (await (await call('/api/issues?list=bugs', makeEnv())).json()) as { items: unknown[] };
    expect(body.items).toHaveLength(MAX_PAGES);
    expect(githubCalls()).toHaveLength(MAX_PAGES);
  });

  it('a second call within 5 minutes is served from the cache with no GitHub call', async () => {
    const { fetchMock } = mockGitHub({ ['/repos/' + REPO + '/issues']: () => Response.json([issue(1, ['bug'])]) });
    const first = (await (await call('/api/issues?list=bugs', makeEnv())).json()) as { updated: string };
    const calls = fetchMock.mock.calls.length;
    const second = (await (await call('/api/issues?list=bugs', makeEnv())).json()) as { updated: string };
    expect(fetchMock.mock.calls.length).toBe(calls);
    expect(second).toEqual(first);
  });

  it('bugs and backlog are cached apart', async () => {
    const { githubCalls } = mockGitHub({ ['/repos/' + REPO + '/issues']: () => Response.json([issue(1, ['bug']), issue(2, ['story'])]) });
    await call('/api/issues?list=bugs', makeEnv());
    const backlog = (await (await call('/api/issues?list=backlog', makeEnv())).json()) as { items: { number: number }[] };
    expect(backlog.items.map((i) => i.number)).toEqual([2]);
    expect(githubCalls()).toHaveLength(2);
  });

  it('a throwing Cache API means no cache, not an error', async () => {
    cache.failMatch = true;
    cache.failPut = true;
    mockGitHub({ ['/repos/' + REPO + '/issues']: () => Response.json([issue(1, ['bug'])]) });
    const response = await call('/api/issues?list=bugs', makeEnv());
    expect(response.status).toBe(200);
  });

  it('runs with no Cache API at all', async () => {
    vi.stubGlobal('caches', undefined);
    mockGitHub({ ['/repos/' + REPO + '/issues']: () => Response.json([issue(1, ['bug'])]) });
    expect((await call('/api/issues?list=bugs', makeEnv())).status).toBe(200);
  });

  it.each([
    ['5xx', () => new Response('down', { status: 503 }), '503'],
    ['403', () => new Response('rate limited', { status: 403 }), '403'],
    ['429', () => new Response('slow down', { status: 429 }), '429'],
    [
      'network failure',
      () => {
        throw new TypeError('fetch failed');
      },
      '0',
    ],
  ] as [string, Handler, string][])('GitHub %s with a stored answer gives 200 stale with its time', async (_n, failing, status) => {
    const kv = new FakeKV();
    const path = '/repos/' + REPO + '/issues';
    let down = false;
    mockGitHub({ [path]: (url, init) => (down ? failing(url, init) : Response.json([issue(1, ['bug'])])) });
    const good = (await (await call('/api/issues?list=bugs', makeEnv(kv))).json()) as { items: unknown[]; updated: string };
    cache.store.clear();
    down = true;
    const response = await call('/api/issues?list=bugs', makeEnv(kv));
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ items: good.items, updated: good.updated, stale: true });
    expect(logs.join('\n')).toContain('status ' + status);
    expect(logs.join('\n')).not.toContain(TOKEN);
  });

  it('GitHub down with nothing stored gives 502 unavailable', async () => {
    mockGitHub({ ['/repos/' + REPO + '/issues']: () => new Response('down', { status: 500 }) });
    const response = await call('/api/issues?list=backlog', makeEnv(new FakeKV()));
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'unavailable' });
    expect(logs.join('\n')).toContain('500');
  });

  it('missing credentials with a stored answer still serves it, stale', async () => {
    const kv = new FakeKV();
    // A day old, so it stays inside the 7-day limit on any run date.
    const saved = new Date(Date.now() - 24 * 60 * 60 * 1000).toISOString();
    kv.store.set(kvCacheKey('issues:bugs'), JSON.stringify({ v: 1, saved, data: [] }));
    mockGitHub({});
    const response = await call('/api/issues?list=bugs', makeEnv(kv, { GITHUB_APP_PRIVATE_KEY: undefined }));
    expect(await response.json()).toEqual({ items: [], updated: saved, stale: true });
  });

  it('a throwing KV degrades to no stored copy: fresh answers still work, failures give 502', async () => {
    const kv = new FakeKV();
    kv.failGet = true;
    kv.failPut = true;
    let down = false;
    mockGitHub({ ['/repos/' + REPO + '/issues']: () => (down ? new Response('x', { status: 503 }) : Response.json([issue(1, ['bug'])])) });
    expect((await call('/api/issues?list=bugs', makeEnv(kv))).status).toBe(200);
    cache.store.clear();
    down = true;
    expect((await call('/api/issues?list=bugs', makeEnv(kv))).status).toBe(502);
  });
});

// --- the cache layer on its own --------------------------------------------------------------------------

describe('cached()', () => {
  const origin = 'https://site.example';

  it('writes KV only when the data changed or the stored copy is an hour old', async () => {
    const kv = new FakeKV();
    const kvNs = kv as unknown as KVNamespace;
    let now = Date.parse('2026-12-07T00:00:00Z');
    let data = ['a'];
    const run = () => cached('k', async () => data, { kv: kvNs, origin, now: () => now });

    await run();
    expect(kv.puts).toEqual(['cache:k']);
    for (let i = 1; i < 12; i++) {
      now += FRESH_SECONDS * 1000; // every 5 minutes, no Cache API here
      await run();
    }
    expect(kv.puts).toHaveLength(1);
    now = Date.parse('2026-12-07T00:00:00Z') + KV_REWRITE_MS;
    await run();
    expect(kv.puts).toHaveLength(2);
    now += 60_000;
    data = ['b'];
    await run();
    expect(kv.puts).toHaveLength(3);
    expect(JSON.parse(kv.store.get('cache:k')!)).toEqual({ v: 1, saved: new Date(now).toISOString(), data: ['b'] });
  });

  it('a fresh copy expires after 5 minutes', async () => {
    let now = Date.parse('2026-12-07T00:00:00Z');
    const load = vi.fn(async () => 1);
    const deps = { cache: cache as unknown as Cache, origin, now: () => now };
    await cached('k', load, deps);
    now += FRESH_SECONDS * 1000 - 1;
    await cached('k', load, deps);
    expect(load).toHaveBeenCalledTimes(1);
    now += 1;
    await cached('k', load, deps);
    expect(load).toHaveBeenCalledTimes(2);
  });

  it('rethrows a TypeError from our own code instead of serving the stored copy', async () => {
    const kv = new FakeKV();
    kv.store.set('cache:k', JSON.stringify({ v: 1, saved: '2026-12-01T00:00:00Z', data: 1 }));
    await expect(
      cached('k', async () => { throw new TypeError('bug'); }, { kv: kv as unknown as KVNamespace, origin }),
    ).rejects.toBeInstanceOf(TypeError);
  });

  it('rethrows a failure that is not GitHub or the network', async () => {
    const kv = new FakeKV();
    kv.store.set('cache:k', JSON.stringify({ v: 1, saved: '2026-12-01T00:00:00Z', data: 1 }));
    await expect(
      cached('k', async () => { throw new Error('bug'); }, { kv: kv as unknown as KVNamespace, origin }),
    ).rejects.toThrow('bug');
  });

  it('ignores a stored copy in an unknown format', async () => {
    const kv = new FakeKV();
    kv.store.set('cache:k', JSON.stringify({ v: 2, saved: '2026-12-01T00:00:00Z', data: 1 }));
    await expect(
      cached('k', async () => { throw new GitHubError(503); }, { kv: kv as unknown as KVNamespace, origin }),
    ).rejects.toBeInstanceOf(GitHubError);
  });

  it('a not-found result deletes the stored copy, so a later failure is not answered with it', async () => {
    const kv = new FakeKV();
    kv.store.set('cache:k', JSON.stringify({ v: 1, saved: '2026-12-06T00:00:00Z', data: 'old' }));
    const now = Date.parse('2026-12-07T00:00:00Z');
    expect(await cached('k', async () => null, { kv: kv as unknown as KVNamespace, origin, now: () => now })).toEqual({ found: false });
    expect(kv.store.has('cache:k')).toBe(false);
    await expect(
      cached('k', async () => { throw new GitHubError(503); }, { kv: kv as unknown as KVNamespace, origin, now: () => now }),
    ).rejects.toBeInstanceOf(GitHubError);
  });

  it('serves a stored copy up to 7 days old, and drops an older one', async () => {
    const kv = new FakeKV();
    const saved = Date.parse('2026-12-01T00:00:00Z');
    kv.store.set('cache:k', JSON.stringify({ v: 1, saved: new Date(saved).toISOString(), data: 'old' }));
    const fail = async () => { throw new GitHubError(503); };
    const at = (now: number) => cached('k', fail, { kv: kv as unknown as KVNamespace, origin, now: () => now });
    expect(await at(saved + STALE_MAX_MS)).toMatchObject({ found: true, data: 'old', stale: true });
    expect(kv.deletes).toEqual([]);
    await expect(at(saved + STALE_MAX_MS + 1)).rejects.toBeInstanceOf(GitHubError);
    expect(kv.deletes).toEqual(['cache:k']);
    expect(kv.store.has('cache:k')).toBe(false);
  });

  it('staleOn narrows which failures may use the stored copy', async () => {
    const kv = new FakeKV();
    kv.store.set('cache:k', JSON.stringify({ v: 1, saved: '2026-12-06T00:00:00Z', data: 'old' }));
    const deps = { kv: kv as unknown as KVNamespace, origin, now: () => Date.parse('2026-12-07T00:00:00Z'), staleOn: isOutage };
    const seed = () => kv.store.set('cache:k', JSON.stringify({ v: 1, saved: '2026-12-06T00:00:00Z', data: 'old' }));
    for (const status of [401, 403, 404, 429]) {
      seed();
      await expect(cached('k', async () => { throw new GitHubError(status); }, deps)).rejects.toBeInstanceOf(GitHubError);
      // A refused answer also drops the copy, so a later outage can't serve it.
      expect(kv.store.has('cache:k')).toBe(false);
    }
    seed();
    for (const status of [0, 500, 503]) {
      expect(await cached('k', async () => { throw new GitHubError(status); }, deps)).toMatchObject({ stale: true });
    }
  });

  it('a not-found result is cached in the Cache API only', async () => {
    const kv = new FakeKV();
    const load = vi.fn(async () => null);
    const deps = { cache: cache as unknown as Cache, kv: kv as unknown as KVNamespace, origin };
    expect(await cached('k', load, deps)).toEqual({ found: false });
    expect(await cached('k', load, deps)).toEqual({ found: false });
    expect(load).toHaveBeenCalledTimes(1);
    expect(kv.puts).toEqual([]);
  });
});

// --- reports -------------------------------------------------------------------------------------------

describe('report record', () => {
  it('round-trips', async () => {
    const kv = new FakeKV();
    const ns = kv as unknown as KVNamespace;
    expect(reportRecordKey(42)).toBe('report:42');
    expect(await writeReportRecord(ns, 42, '2026-12-07T00:00:00.000Z')).toBe(true);
    expect(JSON.parse(kv.store.get('report:42')!)).toEqual({ v: 1, number: 42, filed: '2026-12-07T00:00:00.000Z' });
    expect(await readReportRecord(ns, 42)).toEqual({ v: 1, number: 42, filed: '2026-12-07T00:00:00.000Z' });
    expect(await readReportRecord(ns, 43)).toBeNull();
  });

  it('degrades without KV or with a failing KV', async () => {
    const kv = new FakeKV();
    kv.failGet = true;
    kv.failPut = true;
    expect(await writeReportRecord(undefined, 1)).toBe(false);
    expect(await readReportRecord(undefined, 1)).toBeNull();
    expect(await writeReportRecord(kv as unknown as KVNamespace, 1)).toBe(false);
    expect(await readReportRecord(kv as unknown as KVNamespace, 1)).toBeNull();
  });

  it('ignores a record for another number', async () => {
    const kv = new FakeKV();
    kv.store.set('report:5', JSON.stringify({ v: 1, number: 6, filed: 'x' }));
    expect(await readReportRecord(kv as unknown as KVNamespace, 5)).toBeNull();
  });
});

describe('GET /api/report/<n>', () => {
  const issuePath = '/repos/' + REPO + '/issues/12';
  const COMMENTS = [
    { body: 'Thanks, looking.', created_at: '2026-12-02T00:00:00Z', author_association: 'OWNER', user: { login: 'maintainer', type: 'User' } },
    { body: 'Me too!', created_at: '2026-12-03T00:00:00Z', author_association: 'NONE', user: { login: 'stranger', type: 'User' } },
    { body: 'CI ran.', created_at: '2026-12-03T01:00:00Z', author_association: 'NONE', user: { login: 'github-actions[bot]', type: 'Bot' }, performed_via_github_app: { id: 15368 } },
    { body: 'Filed from the site.', created_at: '2026-12-01T00:00:00Z', author_association: 'NONE', user: { login: 'site[bot]', type: 'Bot' }, performed_via_github_app: { id: 12345 } },
  ];

  function routes(issueResponse: Handler, comments: Handler = () => Response.json(COMMENTS)) {
    return { [issuePath]: issueResponse, [issuePath + '/comments']: comments };
  }

  it('returns a from-site report with only maintainer and App replies', async () => {
    const { calls } = mockGitHub(routes(() => Response.json(issue(12, ['from-site', 'bug', 'in-progress']))));
    const response = await call('/api/report/12', makeEnv());
    expect(response.status).toBe(200);
    const body = (await response.json()) as Record<string, unknown>;
    expect(body).toMatchObject({
      number: 12,
      title: 'Issue 12',
      body: 'Body 12',
      state: 'open',
      status: 'being worked on',
      url: 'https://github.com/' + REPO + '/issues/12',
      replies: [
        { author: 'maintainer', body: 'Thanks, looking.', created: '2026-12-02T00:00:00Z' },
        { author: 'site[bot]', body: 'Filed from the site.', created: '2026-12-01T00:00:00Z' },
      ],
    });
    expect(typeof body.updated).toBe('string');
    const issueCall = calls.find((c) => new URL(c.url).pathname === issuePath)!;
    expect(issueCall.init.redirect).toBe('manual');
  });

  it('a closed report says so in state', async () => {
    mockGitHub(routes(() => Response.json(issue(12, ['from-site'], { state: 'closed' }))));
    const body = (await (await call('/api/report/12', makeEnv())).json()) as { state: string; status: string | null };
    expect(body.state).toBe('closed');
    expect(body.status).toBeNull();
  });

  it('finds a report that lost from-site through its KV record', async () => {
    const kv = new FakeKV();
    await writeReportRecord(kv as unknown as KVNamespace, 12, '2026-12-01T00:00:00Z');
    mockGitHub(routes(() => Response.json(issue(12, ['bug']))));
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(200);
  });

  it.each([
    ['not from-site and no record', () => Response.json(issue(12, ['bug']))],
    ['a pull request', () => Response.json(issue(12, ['from-site'], { pull_request: {} }))],
    ['deleted (404)', () => new Response('gone', { status: 404 })],
    ['deleted (410)', () => new Response('gone', { status: 410 })],
    ['transferred (301)', () => new Response(null, { status: 301, headers: { Location: API + '/repositories/1/issues/3' } })],
    ['in another repo', () => Response.json(issue(12, ['from-site'], { repository_url: API + '/repos/other/repo' }))],
  ] as [string, Handler][])('%s gives 404 not found, cached 5 min, not stored', async (_n, handler) => {
    const kv = new FakeKV();
    const { githubCalls } = mockGitHub(routes(handler));
    const response = await call('/api/report/12', makeEnv(kv));
    expect(response.status).toBe(404);
    expect(await response.json()).toEqual({ error: 'not found' });
    const n = githubCalls().length;
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(404);
    expect(githubCalls().length).toBe(n);
    expect(kv.puts.filter((k) => k.startsWith('cache:'))).toEqual([]);
  });

  it('a bad number never reaches GitHub', async () => {
    const { fetchMock } = mockGitHub({});
    expect((await call('/api/report/-1', makeEnv())).status).toBe(404);
    expect((await call('/api/report/01', makeEnv())).status).toBe(404);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('pages through comments', async () => {
    mockGitHub(
      routes(
        () => Response.json(issue(12, ['from-site'])),
        (url) =>
          url.searchParams.get('page') === '2'
            ? Response.json([COMMENTS[0]])
            : Response.json([COMMENTS[0]], { headers: { Link: '<' + API + issuePath + '/comments?per_page=100&page=2>; rel="next"' } }),
      ),
    );
    const body = (await (await call('/api/report/12', makeEnv())).json()) as { replies: unknown[] };
    expect(body.replies).toHaveLength(2);
  });

  it('GitHub down: stale with a stored answer, 502 without', async () => {
    const kv = new FakeKV();
    let down = false;
    mockGitHub(routes(() => (down ? new Response('x', { status: 502 }) : Response.json(issue(12, ['from-site'])))));
    const good = (await (await call('/api/report/12', makeEnv(kv))).json()) as Record<string, unknown>;
    cache.store.clear();
    down = true;
    const stale = (await (await call('/api/report/12', makeEnv(kv))).json()) as Record<string, unknown>;
    expect(stale).toEqual({ ...good, stale: true });
    expect((await call('/api/report/12', makeEnv())).status).toBe(502);
  });

  it.each([401, 403, 429])('GitHub %s on a report gives 502, never the stored copy', async (status) => {
    const kv = new FakeKV();
    let refused = false;
    mockGitHub(routes(() => (refused ? new Response('no', { status }) : Response.json(issue(12, ['from-site'])))));
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(200);
    cache.store.clear();
    refused = true;
    const response = await call('/api/report/12', makeEnv(kv));
    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'unavailable' });
  });

  it('a 403 on a report deletes its stored copy, so a later 503 gives 502', async () => {
    const kv = new FakeKV();
    let phase: 'ok' | 'refused' | 'down' = 'ok';
    mockGitHub(
      routes(() =>
        phase === 'ok'
          ? Response.json(issue(12, ['from-site']))
          : new Response('x', { status: phase === 'refused' ? 403 : 503 }),
      ),
    );
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(200);
    expect(kv.store.has('cache:report:12')).toBe(true);
    cache.store.clear();
    phase = 'refused';
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(502);
    expect(kv.store.has('cache:report:12')).toBe(false);
    phase = 'down';
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(502);
  });

  it('a list keeps its stored copy on a 403', async () => {
    const kv = new FakeKV();
    let refused = false;
    mockGitHub({ ['/repos/' + REPO + '/issues']: () => (refused ? new Response('x', { status: 403 }) : Response.json([issue(1, ['bug'])])) });
    expect((await call('/api/issues?list=bugs', makeEnv(kv))).status).toBe(200);
    cache.store.clear();
    refused = true;
    const response = await call('/api/issues?list=bugs', makeEnv(kv));
    expect(response.status).toBe(200);
    expect(await response.json()).toMatchObject({ stale: true });
    expect(kv.deletes).toEqual([]);
  });

  it('a report that became not found is not served stale on a later outage', async () => {
    const kv = new FakeKV();
    let phase: 'ok' | 'gone' | 'down' = 'ok';
    mockGitHub(
      routes(() =>
        phase === 'ok'
          ? Response.json(issue(12, ['from-site']))
          : phase === 'gone'
            ? new Response('gone', { status: 404 })
            : new Response('down', { status: 503 }),
      ),
    );
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(200);
    expect(kv.store.has('cache:report:12')).toBe(true);
    cache.store.clear();
    phase = 'gone';
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(404);
    expect(kv.store.has('cache:report:12')).toBe(false);
    cache.store.clear();
    phase = 'down';
    expect((await call('/api/report/12', makeEnv(kv))).status).toBe(502);
  });
});
