// Two cache layers for GitHub answers (story plan, Design Notes "Two cache layers"):
// - the Workers Cache API holds a fresh copy for 5 minutes, with no write limit;
// - KV holds the last good answer, written only when it changed or is an hour old, so a day stays well under
//   the free plan's 1,000 KV writes. It is served, marked stale, when GitHub fails.
// Every Cache API and KV failure is caught and means "no cache"; it never fails a request by itself.

import { GitHubError } from './github-app';

export const FRESH_SECONDS = 5 * 60;
export const KV_REWRITE_MS = 60 * 60 * 1000;

/** The app credentials are not set (previews, or before setup). Treated like GitHub being down. */
export class MissingCredentialsError extends Error {
  constructor() {
    super('GitHub App credentials missing');
    this.name = 'MissingCredentialsError';
  }
}

/** GitHub refused or failed, the network failed (GitHubError(0)), or the credentials are missing. Anything else is a bug. */
export function isUpstreamFailure(error: unknown): boolean {
  return error instanceof GitHubError || error instanceof MissingCredentialsError;
}

export interface CacheDeps {
  /** The Cache API cache; undefined runs without one. */
  cache?: Cache;
  /** The KV namespace; undefined runs without one (previews). */
  kv?: KVNamespace;
  /** Origin the Cache API keys are built on, for example https://site.example. */
  origin: string;
  now?: () => number;
}

export type CachedResult<T> =
  | { found: true; data: T; updated: string; stale: boolean }
  | { found: false };

/** What a loader returns: the data, or null for "not found" (cached 5 minutes, never stored in KV). */
export type Loader<T> = () => Promise<T | null>;

interface FreshCopy {
  saved: number;
  found: boolean;
  data?: unknown;
}

/** The KV value under cache:<key>. */
export interface StoredCopy {
  v: 1;
  saved: string;
  data: unknown;
}

export function kvCacheKey(key: string): string {
  return 'cache:' + key;
}

function cacheRequest(key: string, origin: string): Request {
  return new Request(origin + '/__cache/' + encodeURIComponent(key), { method: 'GET' });
}

/** The default Workers cache, or undefined where there is none (Node tests, odd runtimes). */
export function defaultCache(): Cache | undefined {
  try {
    const storage = (globalThis as { caches?: CacheStorage }).caches;
    return storage?.default;
  } catch {
    return undefined;
  }
}

async function readFresh(deps: CacheDeps, key: string, now: number): Promise<FreshCopy | undefined> {
  if (!deps.cache) return undefined;
  try {
    const hit = await deps.cache.match(cacheRequest(key, deps.origin));
    if (!hit) return undefined;
    const copy = (await hit.json()) as FreshCopy;
    if (typeof copy?.saved !== 'number' || typeof copy.found !== 'boolean') return undefined;
    if (now - copy.saved >= FRESH_SECONDS * 1000 || now < copy.saved) return undefined;
    return copy;
  } catch {
    return undefined;
  }
}

async function writeFresh(deps: CacheDeps, key: string, copy: FreshCopy): Promise<void> {
  if (!deps.cache) return;
  try {
    const response = new Response(JSON.stringify(copy), {
      headers: { 'Content-Type': 'application/json', 'Cache-Control': 'max-age=' + FRESH_SECONDS },
    });
    await deps.cache.put(cacheRequest(key, deps.origin), response);
  } catch {
    // No cache this time.
  }
}

export async function readStored(kv: KVNamespace | undefined, key: string): Promise<StoredCopy | undefined> {
  if (!kv) return undefined;
  try {
    const value = (await kv.get(kvCacheKey(key), 'json')) as StoredCopy | null;
    if (!value || value.v !== 1 || typeof value.saved !== 'string' || Number.isNaN(Date.parse(value.saved))) {
      return undefined;
    }
    if (!('data' in value)) return undefined;
    return value;
  } catch {
    return undefined;
  }
}

async function writeStored(kv: KVNamespace | undefined, key: string, data: unknown, now: number): Promise<void> {
  if (!kv) return;
  try {
    const current = await readStored(kv, key);
    if (
      current &&
      JSON.stringify(current.data) === JSON.stringify(data) &&
      now - Date.parse(current.saved) < KV_REWRITE_MS
    ) {
      return;
    }
    const copy: StoredCopy = { v: 1, saved: new Date(now).toISOString(), data };
    await kv.put(kvCacheKey(key), JSON.stringify(copy));
  } catch {
    // No stored copy this time.
  }
}

/**
 * The answer for key: a fresh Cache API copy if there is one; otherwise load() from GitHub, keep it, and return it.
 * When load() fails upstream, the last good answer in KV comes back marked stale; with none, the error is rethrown.
 */
export async function cached<T>(key: string, load: Loader<T>, deps: CacheDeps): Promise<CachedResult<T>> {
  const now = (deps.now ?? Date.now)();
  const fresh = await readFresh(deps, key, now);
  if (fresh) {
    return fresh.found
      ? { found: true, data: fresh.data as T, updated: new Date(fresh.saved).toISOString(), stale: false }
      : { found: false };
  }

  let data: T | null;
  try {
    data = await load();
  } catch (error) {
    if (!isUpstreamFailure(error)) throw error;
    const stored = await readStored(deps.kv, key);
    if (stored) return { found: true, data: stored.data as T, updated: stored.saved, stale: true };
    throw error;
  }

  if (data === null) {
    await writeFresh(deps, key, { saved: now, found: false });
    return { found: false };
  }
  await writeFresh(deps, key, { saved: now, found: true, data });
  await writeStored(deps.kv, key, data, now);
  return { found: true, data, updated: new Date(now).toISOString(), stale: false };
}
