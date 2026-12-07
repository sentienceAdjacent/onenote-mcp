// Authenticates to GitHub as the GitHub App: an RS256 app JWT signed with WebCrypto, exchanged for
// an installation token. No personal token is used anywhere.

export const GITHUB_API = 'https://api.github.com';
export const USER_AGENT = 'onenote-com-mcp-site';
export const API_VERSION = '2022-11-28';

/** A GitHub call failed. Carries the status code only, so nothing secret reaches a log. */
export class GitHubError extends Error {
  constructor(readonly status: number) {
    super('GitHub request failed with status ' + status);
    this.name = 'GitHubError';
  }
}

/**
 * fetch, with a network failure turned into GitHubError(0). Only GitHub and network failures count as
 * "GitHub is down"; any other error (a bug in our own code) is not mistaken for one.
 */
export async function githubFetch(url: string, init: RequestInit): Promise<Response> {
  try {
    return await fetch(url, init);
  } catch {
    throw new GitHubError(0);
  }
}

export interface AppCredentials {
  appId: string;
  installationId: string;
  privateKey: string;
}

export function githubHeaders(authorization: string): Record<string, string> {
  return {
    Accept: 'application/vnd.github+json',
    Authorization: authorization,
    'User-Agent': USER_AGENT,
    'X-GitHub-Api-Version': API_VERSION,
  };
}

// --- PEM to PKCS#8 -------------------------------------------------------------------------------

function base64ToBytes(b64: string): Uint8Array {
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

function bytesToBase64Url(bytes: Uint8Array): string {
  let bin = '';
  for (const b of bytes) bin += String.fromCharCode(b);
  return btoa(bin).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function derLength(length: number): number[] {
  if (length < 0x80) return [length];
  const bytes: number[] = [];
  for (let n = length; n > 0; n >>= 8) bytes.unshift(n & 0xff);
  return [0x80 | bytes.length, ...bytes];
}

function der(tag: number, content: Uint8Array): Uint8Array {
  const len = derLength(content.length);
  const out = new Uint8Array(1 + len.length + content.length);
  out[0] = tag;
  out.set(len, 1);
  out.set(content, 1 + len.length);
  return out;
}

function concat(...parts: Uint8Array[]): Uint8Array {
  const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const p of parts) {
    out.set(p, at);
    at += p.length;
  }
  return out;
}

// INTEGER 0, then AlgorithmIdentifier { rsaEncryption (1.2.840.113549.1.1.1), NULL }.
const PKCS8_VERSION = new Uint8Array([0x02, 0x01, 0x00]);
const RSA_ALGORITHM = new Uint8Array([
  0x30, 0x0d, 0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01, 0x05, 0x00,
]);

/** Wraps a PKCS#1 RSAPrivateKey in a PKCS#8 PrivateKeyInfo. */
export function wrapPkcs1(pkcs1: Uint8Array): Uint8Array {
  return der(0x30, concat(PKCS8_VERSION, RSA_ALGORITHM, der(0x04, pkcs1)));
}

/**
 * PEM (PKCS#1, as GitHub downloads it, or PKCS#8) to PKCS#8 DER,
 * the only RSA private-key format WebCrypto imports. A key pasted with literal "\n"s works too.
 */
export function pemToPkcs8(pem: string): Uint8Array {
  const text = pem.replace(/\\n/g, '\n');
  const match = /-----BEGIN (RSA PRIVATE|PRIVATE) KEY-----([\s\S]*?)-----END \1 KEY-----/.exec(text);
  if (!match) throw new Error('Unrecognised private key format');
  const body = base64ToBytes((match[2] ?? '').replace(/\s+/g, ''));
  return match[1] === 'RSA PRIVATE' ? wrapPkcs1(body) : body;
}

// --- App JWT and installation token --------------------------------------------------------------

export async function createAppJwt(appId: string, privateKeyPem: string, nowSeconds: number): Promise<string> {
  const key = await crypto.subtle.importKey(
    'pkcs8',
    pemToPkcs8(privateKeyPem),
    { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' },
    false,
    ['sign'],
  );
  const encode = (value: object) => bytesToBase64Url(new TextEncoder().encode(JSON.stringify(value)));
  // iat 60 s back for clock drift; GitHub allows at most 10 minutes.
  const signingInput =
    encode({ alg: 'RS256', typ: 'JWT' }) + '.' + encode({ iat: nowSeconds - 60, exp: nowSeconds + 9 * 60, iss: appId });
  const signature = await crypto.subtle.sign('RSASSA-PKCS1-v1_5', key, new TextEncoder().encode(signingInput));
  return signingInput + '.' + bytesToBase64Url(new Uint8Array(signature));
}

interface CachedToken {
  cacheKey: string;
  token: string;
  expiresAtMs: number;
}

let cached: CachedToken | undefined;

/** Clears the in-memory installation token (tests). */
export function resetTokenCache(): void {
  cached = undefined;
}

const REFRESH_MARGIN_MS = 5 * 60 * 1000;

/** An installation token, reused in memory until 5 minutes before it expires. */
export async function getInstallationToken(credentials: AppCredentials, nowMs: number = Date.now()): Promise<string> {
  const cacheKey = credentials.appId + '/' + credentials.installationId;
  if (cached && cached.cacheKey === cacheKey && nowMs < cached.expiresAtMs - REFRESH_MARGIN_MS) {
    return cached.token;
  }
  const jwt = await createAppJwt(credentials.appId, credentials.privateKey, Math.floor(nowMs / 1000));
  const response = await githubFetch(
    GITHUB_API + '/app/installations/' + encodeURIComponent(credentials.installationId) + '/access_tokens',
    { method: 'POST', headers: githubHeaders('Bearer ' + jwt) },
  );
  if (!response.ok) throw new GitHubError(response.status);
  const body = (await response.json()) as { token?: unknown; expires_at?: unknown };
  if (typeof body.token !== 'string' || typeof body.expires_at !== 'string') throw new GitHubError(response.status);
  const expiresAtMs = Date.parse(body.expires_at);
  cached = { cacheKey, token: body.token, expiresAtMs: Number.isNaN(expiresAtMs) ? nowMs : expiresAtMs };
  return body.token;
}
