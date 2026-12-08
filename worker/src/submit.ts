// The site's report form (story 5): GET /api/form says whether the form is open, and POST /api/submit files a
// report as a GitHub issue through the GitHub App.
// Rules (story plan "Boundaries"):
// - Fail closed: the off switch, a missing Turnstile key, or (outside dry run) missing App credentials pause the form.
// - Logs carry outcome words and status codes only: never user text, the address, a token or a key.
// - The visitor's address is used only as a keyed SHA-256 hash, for the rate limit and the duplicate rule, and is
//   kept nowhere longer than 60 s.
// - Every rate-limiter and Cache API failure means "no check", never a 5xx.
// - Over-long fields are refused, never cut here: the page cuts them and says so.

import type { Env } from './env';
import { GITHUB_API, GitHubError, githubFetch, githubHeaders } from './github-app';
import { repoPath } from './issues';
import { writeReportRecord } from './reports';

export const MAX_BODY_BYTES = 32 * 1024;
export const DUPLICATE_SECONDS = 60;
export const SITEVERIFY_URL = 'https://challenges.cloudflare.com/turnstile/v0/siteverify';
export const SITEVERIFY_TIMEOUT_MS = 10_000;
export const TURNSTILE_ACTION = 'report';
export const SITE_LABEL = 'from-site';

/** Field caps, in UTF-16 code units (what a browser's maxlength counts). The page uses the same numbers. */
export const CAPS = {
  title: 120,
  body: 5000,
  steps: 3000,
  version: 40,
  name: 60,
  token: 2048,
} as const;

export type Kind = 'bug' | 'request';

export interface Fields {
  kind: Kind;
  title: string;
  body: string;
  steps: string;
  version: string;
  name: string;
  token: string;
}

export interface FormState {
  open: boolean;
  siteKey?: string;
  dryRun: boolean;
}

export interface SubmitDeps {
  /** An installation token for the GitHub App (index.ts token()). */
  token: () => Promise<string>;
  /** The Cache API cache for the duplicate rule; undefined skips the rule. */
  cache?: Cache;
}

function json(body: unknown, status: number, extraHeaders: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store', ...extraHeaders },
  });
}

function log(outcome: string, status?: number | string): void {
  console.log('submit: ' + outcome + (status === undefined ? '' : ', status ' + String(status)));
}

function isSet(value: string | undefined): value is string {
  return typeof value === 'string' && value.trim() !== '';
}

export function isDryRun(env: Env): boolean {
  return env.SUBMIT_DRY_RUN === 'true';
}

function hasAppCredentials(env: Env): boolean {
  return isSet(env.GITHUB_APP_ID) && isSet(env.GITHUB_APP_INSTALLATION_ID) && isSet(env.GITHUB_APP_PRIVATE_KEY) && isSet(env.GITHUB_REPO);
}

/** Open only when not switched off, both Turnstile keys are set, and (outside dry run) the App credentials are. */
export function isOpen(env: Env): boolean {
  if (isSet(env.REPORTS_PAUSED)) return false;
  if (!isSet(env.TURNSTILE_SECRET) || !isSet(env.TURNSTILE_SITE_KEY)) return false;
  return isDryRun(env) || hasAppCredentials(env);
}

/** GET /api/form. Never throws. */
export function formState(env: Env): FormState {
  const dryRun = isDryRun(env);
  if (!isOpen(env)) return { open: false, dryRun };
  return { open: true, siteKey: env.TURNSTILE_SITE_KEY!.trim(), dryRun };
}

// --- Text ----------------------------------------------------------------------------------------

/** Zero-width joiner. */
const ZWJ = String.fromCharCode(0x200d);

/**
 * For the issue title: a zero-width joiner after every @, & and #, so GitHub never turns it into a mention or a
 * reference that notifies someone. GitHub decodes HTML entities, so &#64;, &#x40; and &commat; would otherwise
 * become an @; a joiner after the & stops any entity forming. A joiner, not &amp;amp;, because titles and the
 * site's pages show the text as plain text, where &amp;amp; would appear literally.
 */
export function neutraliseMentions(text: string): string {
  return text.replace(/[@&#]/g, (c) => c + ZWJ);
}

/**
 * User text as a fenced code block, for the issue body. GitHub makes no mentions, references, links or entities
 * inside code, so nothing in it can notify a person or another issue. The fence is longer than any run of
 * backticks in the text (at least 3), so the text can't close it.
 */
export function fenced(text: string): string {
  const normalised = text.replace(/\r\n?/g, '\n');
  const longest = Math.max(0, ...(normalised.match(/`+/g) ?? []).map((run) => run.length));
  const fence = '`'.repeat(Math.max(3, longest + 1));
  return fence + '\n' + normalised + '\n' + fence;
}

/** One line: control characters and line breaks become spaces. */
function oneLine(text: string): string {
  return text.replace(/[\x00-\x1f\x7f]+/g, ' ').replace(/\s+/g, ' ').trim();
}

export function issueTitle(fields: Pick<Fields, 'title'>): string {
  return neutraliseMentions(oneLine(fields.title));
}

export function issueLabels(kind: Kind): string[] {
  return [SITE_LABEL, kind];
}

/**
 * The issue body: a line saying where it came from, then each field as a fenced code block under a heading.
 * The headings match the GitHub issue forms.
 */
export function issueBody(fields: Omit<Fields, 'token'>): string {
  const parts: string[] = ["_Sent from the site's report form. Sender not verified by GitHub._"];
  const add = (heading: string, text: string) => {
    if (text.trim() === '') return;
    parts.push('### ' + heading + '\n\n' + fenced(text));
  };
  add(fields.kind === 'bug' ? 'What happened?' : 'What would you like?', fields.body);
  if (fields.kind === 'bug') add('Steps to make it happen again', fields.steps);
  add('Version', oneLine(fields.version));
  add('Credit', oneLine(fields.name));
  return parts.join('\n\n') + '\n';
}

// --- Validation ----------------------------------------------------------------------------------

export type Validation = { ok: true; fields: Fields } | { ok: false; field?: string };

const FIELD_ORDER = ['title', 'body', 'steps', 'version', 'name', 'token'] as const;
const REQUIRED: readonly string[] = ['title', 'body', 'token'];

/** Checks the parsed JSON. Required: kind, title, body, token. Over-cap values are refused, not cut. */
export function validate(input: unknown): Validation {
  if (!input || typeof input !== 'object' || Array.isArray(input)) return { ok: false };
  const raw = input as Record<string, unknown>;
  if (raw.kind !== 'bug' && raw.kind !== 'request') return { ok: false, field: 'kind' };
  const kind: Kind = raw.kind;
  const values: Record<string, string> = {};
  for (const name of FIELD_ORDER) {
    const value = raw[name];
    const required = REQUIRED.includes(name);
    if (value === undefined || value === null) {
      if (required) return { ok: false, field: name };
      values[name] = '';
      continue;
    }
    if (typeof value !== 'string' || value.length > CAPS[name]) return { ok: false, field: name };
    const trimmed = value.trim();
    if (required && trimmed === '') return { ok: false, field: name };
    values[name] = trimmed;
  }
  if (kind === 'request' && values.steps !== '') return { ok: false, field: 'steps' };
  if (oneLine(values.title!) === '') return { ok: false, field: 'title' };
  return {
    ok: true,
    fields: {
      kind,
      title: values.title!,
      body: values.body!,
      steps: values.steps!,
      version: values.version!,
      name: values.name!,
      token: values.token!,
    },
  };
}

// --- Address hash, rate limit, duplicate rule ----------------------------------------------------

function hex(bytes: ArrayBuffer): string {
  return [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, '0')).join('');
}

/**
 * The visitor's address as an HMAC-SHA-256, keyed with the Turnstile secret so the hash can't be reversed by
 * trying every address. Null when the request carries no address or hashing fails.
 */
export async function addressHash(request: Request, secret: string): Promise<string | null> {
  const address = request.headers.get('CF-Connecting-IP');
  if (!address) return null;
  try {
    const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(secret), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
    return hex(await crypto.subtle.sign('HMAC', key, new TextEncoder().encode('address:' + address)));
  } catch {
    return null;
  }
}

/** True only when the binding answers "over the limit". Absent or failing: no check. */
async function rateLimited(limiter: RateLimit | undefined, hash: string | null): Promise<boolean> {
  if (!limiter || !hash) return false;
  try {
    const outcome = await limiter.limit({ key: hash });
    return outcome?.success === false;
  } catch {
    log('rate limit check skipped');
    return false;
  }
}

/** The Cache API request for the duplicate rule: a hash of the address hash and the report, never the text itself. */
export async function duplicateKey(origin: string, hash: string, fields: Fields): Promise<Request> {
  const digest = await crypto.subtle.digest(
    'SHA-256',
    new TextEncoder().encode(JSON.stringify([hash, fields.kind, fields.title, fields.body])),
  );
  return new Request(origin + '/__submit/' + hex(digest), { method: 'GET' });
}

async function isDuplicate(cache: Cache | undefined, key: Request | null): Promise<boolean> {
  if (!cache || !key) return false;
  try {
    return (await cache.match(key)) !== undefined;
  } catch {
    return false;
  }
}

async function markSent(cache: Cache | undefined, key: Request | null): Promise<void> {
  if (!cache || !key) return;
  try {
    await cache.put(key, new Response('1', { headers: { 'Cache-Control': 'max-age=' + DUPLICATE_SECONDS } }));
  } catch {
    // No duplicate rule this time.
  }
}

// --- Turnstile -----------------------------------------------------------------------------------

export type Verdict = 'passed' | 'failed' | 'unavailable';

interface SiteverifyAnswer {
  success?: unknown;
  action?: unknown;
  hostname?: unknown;
}

/**
 * Checks the Turnstile token on the server. In production the action must be "report" and the hostname the
 * request's own; dry run skips both, since the test keys return neither.
 */
export async function verifyTurnstile(
  secret: string,
  token: string,
  expected: { hostname: string; strict: boolean },
): Promise<Verdict> {
  // No remoteip: the visitor's address is used only as a hash (story plan "Always").
  const form = new URLSearchParams({ secret, response: token });
  let response: Response;
  try {
    response = await fetch(SITEVERIFY_URL, {
      method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: form.toString(),
      signal: AbortSignal.timeout(SITEVERIFY_TIMEOUT_MS),
    });
  } catch {
    log('check unavailable', 0);
    return 'unavailable';
  }
  if (!response.ok) {
    log('check unavailable', response.status);
    return 'unavailable';
  }
  let answer: SiteverifyAnswer;
  try {
    answer = (await response.json()) as SiteverifyAnswer;
  } catch {
    log('check unavailable', response.status);
    return 'unavailable';
  }
  if (!answer || answer.success !== true) return 'failed';
  if (expected.strict && (answer.action !== TURNSTILE_ACTION || answer.hostname !== expected.hostname)) return 'failed';
  return 'passed';
}

// --- Filing --------------------------------------------------------------------------------------

interface CreatedIssue {
  number?: unknown;
  html_url?: unknown;
  labels?: unknown;
}

function labelNames(labels: unknown): string[] {
  if (!Array.isArray(labels)) return [];
  return labels
    .map((l: unknown) => {
      if (typeof l === 'string') return l;
      const name = l && typeof l === 'object' ? (l as { name?: unknown }).name : undefined;
      return typeof name === 'string' ? name : '';
    })
    .filter((n) => n !== '');
}

/** Adds any label GitHub dropped. A failure is logged by status; the report still stands. */
async function ensureLabels(repo: string, token: string, number: number, wanted: string[], present: string[]): Promise<void> {
  const missing = wanted.filter((l) => !present.includes(l));
  if (missing.length === 0) return;
  try {
    const response = await githubFetch(GITHUB_API + repoPath(repo) + '/issues/' + number + '/labels', {
      method: 'POST',
      headers: { ...githubHeaders('Bearer ' + token), 'Content-Type': 'application/json' },
      body: JSON.stringify({ labels: missing }),
    });
    if (!response.ok) log('labels not added', response.status);
  } catch (error) {
    log('labels not added', error instanceof GitHubError ? error.status : 'none');
  }
}

/**
 * The request body, read chunk by chunk; past max bytes the stream is cancelled and 'too-large' returned, so an
 * oversized body is never buffered whole.
 */
export async function readLimited(request: Request, max: number): Promise<Uint8Array | 'too-large'> {
  if (!request.body) return new Uint8Array(0);
  const reader = request.body.getReader();
  const chunks: Uint8Array[] = [];
  let total = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    total += value.byteLength;
    if (total > max) {
      await reader.cancel().catch(() => undefined);
      return 'too-large';
    }
    chunks.push(value);
  }
  const out = new Uint8Array(total);
  let at = 0;
  for (const chunk of chunks) {
    out.set(chunk, at);
    at += chunk.byteLength;
  }
  return out;
}

// --- The route -----------------------------------------------------------------------------------

/** POST /api/submit, checked in the story plan's order. */
export async function submit(request: Request, env: Env, deps: SubmitDeps): Promise<Response> {
  if (request.method !== 'POST') return json({ error: 'method not allowed' }, 405, { Allow: 'POST' });
  if (!isOpen(env)) return json({ error: 'paused' }, 503);

  const url = new URL(request.url);
  if (request.headers.get('Origin') !== url.origin) return json({ error: 'forbidden' }, 403);

  const declared = Number(request.headers.get('Content-Length') ?? '0');
  if (Number.isFinite(declared) && declared > MAX_BODY_BYTES) return json({ error: 'too-large' }, 413);
  // Content-Length can be absent or wrong (chunked), so the bytes are counted as they arrive.
  let rawBody: Uint8Array | 'too-large';
  try {
    rawBody = await readLimited(request, MAX_BODY_BYTES);
  } catch {
    return json({ error: 'invalid' }, 400);
  }
  if (rawBody === 'too-large') return json({ error: 'too-large' }, 413);

  let parsed: unknown;
  try {
    parsed = JSON.parse(new TextDecoder('utf-8', { fatal: true, ignoreBOM: false }).decode(rawBody));
  } catch {
    return json({ error: 'invalid' }, 400);
  }

  const checked = validate(parsed);
  if (!checked.ok) return json(checked.field ? { error: 'invalid', field: checked.field } : { error: 'invalid' }, 400);
  const fields = checked.fields;

  const secret = env.TURNSTILE_SECRET!.trim();
  const hash = await addressHash(request, secret);
  if (await rateLimited(env.SUBMIT_LIMITER, hash)) {
    log('too many');
    return json({ error: 'too-many' }, 429);
  }

  let dupKey: Request | null = null;
  if (hash && deps.cache) {
    try {
      dupKey = await duplicateKey(url.origin, hash, fields);
    } catch {
      dupKey = null;
    }
  }
  if (await isDuplicate(deps.cache, dupKey)) {
    log('duplicate');
    return json({ error: 'duplicate' }, 409);
  }

  const dryRun = isDryRun(env);
  const verdict = await verifyTurnstile(secret, fields.token, {
    hostname: url.hostname,
    strict: !dryRun,
  });
  if (verdict === 'failed') {
    log('check failed');
    return json({ error: 'check-failed' }, 403);
  }
  if (verdict === 'unavailable') return json({ error: 'check-unavailable' }, 502);

  const title = issueTitle(fields);
  const labels = issueLabels(fields.kind);
  const body = issueBody(fields);

  if (dryRun) {
    log('dry run');
    return json({ dryRun: true, title, labels, body }, 200);
  }

  let token: string;
  let created: CreatedIssue;
  try {
    token = await deps.token();
    const response = await githubFetch(GITHUB_API + repoPath(env.GITHUB_REPO) + '/issues', {
      method: 'POST',
      headers: { ...githubHeaders('Bearer ' + token), 'Content-Type': 'application/json' },
      body: JSON.stringify({ title, body, labels }),
    });
    if (!response.ok) throw new GitHubError(response.status);
    created = (await response.json()) as CreatedIssue;
    if (!created || typeof created.number !== 'number' || !Number.isInteger(created.number) || created.number < 1) {
      throw new GitHubError(response.status);
    }
  } catch (error) {
    // No retry: a retry could file the report twice.
    log('not sent', error instanceof GitHubError ? error.status : 'none');
    return json({ error: 'not-sent' }, 502);
  }

  const number = created.number as number;
  await ensureLabels(env.GITHUB_REPO, token, number, labels, labelNames(created.labels));
  await writeReportRecord(env.SITE_KV, number);
  await markSent(deps.cache, dupKey);
  log('filed');

  const issueUrl =
    typeof created.html_url === 'string' && created.html_url.startsWith('https://github.com/')
      ? created.html_url
      : 'https://github.com/' + env.GITHUB_REPO + '/issues/' + number;
  return json({ number, issueUrl, reportUrl: url.origin + '/report/' + number }, 201);
}
