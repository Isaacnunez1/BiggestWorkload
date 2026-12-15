import type { CounterStore } from "./ask.ts";

/**
 * Two opt-in features that need a server, both off in the app until the person turns them on:
 *
 * - Similar PCs: after a game, the app sends the game, the graphics card, the resolution and the frame rates, and
 *   gets back what other PCs with the same card get in the same game (the middle value, so one odd PC can't skew it).
 *   Each install counts once per game and card: its newest session replaces its last one.
 * - Usage counts: once a week, how many days Noctera was opened and how often each page was. One total per day,
 *   no install ids kept, read back only by the owner with ADMIN_TOKEN.
 */

export interface StatsEnv {
  /** Where samples and totals go. Falls back to LIMITS, so one KV namespace is enough. */
  STATS?: CounterStore;
  LIMITS: CounterStore;
  /** Worker secret: the owner's key for GET /v1/stats. Without it, that page is closed. */
  ADMIN_TOKEN?: string;
}

export class StatsError extends Error {
  status: number;
  code: string;
  constructor(status: number, code: string, message: string) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

const store = (env: StatsEnv) => env.STATS ?? env.LIMITS;
const INSTALL = /^[A-Za-z0-9-]{8,64}$/;
const RESOLUTION = /^\d{3,5}x\d{3,5}$/;
const PAGE = /^[a-z0-9-]{1,32}$/;

/** The fewest other PCs before a comparison is shown: fewer would say more about one PC than about the card. */
export const MIN_PCS = 3;
/** Samples kept per game, card and resolution: the newest. */
export const MAX_SAMPLES = 200;
const SAMPLE_TTL = 60 * 60 * 24 * 180;
const USAGE_TTL = 60 * 60 * 24 * 400;

async function sha256(text: string) {
  const bytes = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(bytes)].map((x) => x.toString(16).padStart(2, "0")).join("");
}

/** "NVIDIA GeForce RTX 4070 SUPER" and "nvidia geforce rtx 4070 super " are the same card. */
export const norm = (s: string) => s.toLowerCase().replace(/\s+/g, " ").trim();

export interface FpsSample { install: string; game: string; gpu: string; resolution: string; avg: number; low: number }
interface Stored { i: string; a: number; l: number; d: string }

export function parseFps(body: unknown): FpsSample {
  const b = (body ?? {}) as Record<string, unknown>;
  const text = (k: string, max: number) => {
    const v = b[k];
    if (typeof v !== "string" || norm(v).length === 0 || v.length > max) throw new StatsError(400, "bad_request", `Missing or too long: ${k}.`);
    return v;
  };
  const install = text("install", 64);
  if (!INSTALL.test(install)) throw new StatsError(400, "bad_request", "Bad install id.");
  const resolution = text("resolution", 11);
  if (!RESOLUTION.test(resolution)) throw new StatsError(400, "bad_request", "Bad resolution.");
  const avg = Number(b.avg), low = Number(b.low);
  if (!Number.isFinite(avg) || avg < 1 || avg > 1000) throw new StatsError(400, "bad_request", "Bad average.");
  if (!Number.isFinite(low) || low < 0 || low > avg) throw new StatsError(400, "bad_request", "Bad low.");
  return { install, game: text("game", 80), gpu: text("gpu", 80), resolution, avg: Math.round(avg), low: Math.round(low) };
}

export const median = (xs: number[]) => {
  const s = [...xs].sort((a, b) => a - b);
  const m = s.length >> 1;
  return s.length === 0 ? 0 : s.length % 2 ? s[m] : Math.round((s[m - 1] + s[m]) / 2);
};

export interface Comparison { pcs: number; avg: number | null; low: number | null }

/** Keeps this session (replacing this install's last one) and says what the other PCs get. */
export async function submitFps(env: StatsEnv, sample: FpsSample, now: Date): Promise<Comparison> {
  const key = `fps:${(await sha256(`${norm(sample.game)}|${norm(sample.gpu)}|${sample.resolution}`)).slice(0, 40)}`;
  const id = (await sha256(sample.install)).slice(0, 24);
  const raw = await store(env).get(key);
  let list: Stored[] = [];
  try { list = raw ? (JSON.parse(raw) as Stored[]) : []; } catch { list = []; }
  const others = list.filter((s) => s.i !== id);
  const kept = [...others, { i: id, a: sample.avg, l: sample.low, d: now.toISOString().slice(0, 10) }].slice(-MAX_SAMPLES);
  await store(env).put(key, JSON.stringify(kept), { expirationTtl: SAMPLE_TTL });
  if (others.length < MIN_PCS) return { pcs: others.length, avg: null, low: null };
  return { pcs: others.length, avg: median(others.map((s) => s.a)), low: median(others.map((s) => s.l)) };
}

export interface Usage { install: string; days: number; pages: Record<string, number>; version: string }
interface DayTotals { installs: number; days: number; pages: Record<string, number>; versions: Record<string, number> }

export function parseUsage(body: unknown): Usage {
  const b = (body ?? {}) as Record<string, unknown>;
  if (typeof b.install !== "string" || !INSTALL.test(b.install)) throw new StatsError(400, "bad_request", "Bad install id.");
  const days = Number(b.days);
  if (!Number.isInteger(days) || days < 0 || days > 7) throw new StatsError(400, "bad_request", "Bad days.");
  const pages: Record<string, number> = {};
  const p = b.pages;
  if (p === null || typeof p !== "object" || Array.isArray(p)) throw new StatsError(400, "bad_request", "Bad pages.");
  const entries = Object.entries(p as Record<string, unknown>);
  if (entries.length > 60) throw new StatsError(400, "bad_request", "Too many pages.");
  for (const [k, v] of entries) {
    const n = Number(v);
    if (!PAGE.test(k) || !Number.isInteger(n) || n < 0 || n > 10000) throw new StatsError(400, "bad_request", `Bad page: ${k.slice(0, 32)}.`);
    if (n > 0) pages[k] = n;
  }
  const version = typeof b.version === "string" && /^[0-9.]{1,20}$/.test(b.version) ? b.version : "unknown";
  return { install: b.install, days, pages, version };
}

/** Adds one week's counts to today's totals. An install counts once a week; a second send that week is ignored. */
export async function addUsage(env: StatsEnv, u: Usage, now: Date): Promise<boolean> {
  const week = Math.floor(now.getTime() / (7 * 86400000));
  const sent = `usage:sent:${week}:${(await sha256(u.install)).slice(0, 24)}`;
  if (await store(env).get(sent)) return false;
  await store(env).put(sent, "1", { expirationTtl: 60 * 60 * 24 * 8 });
  const key = `usage:${now.toISOString().slice(0, 10)}`;
  const raw = await store(env).get(key);
  let t: DayTotals = { installs: 0, days: 0, pages: {}, versions: {} };
  try { if (raw) t = JSON.parse(raw) as DayTotals; } catch { /* start again */ }
  t.installs += 1;
  t.days += u.days;
  for (const [k, n] of Object.entries(u.pages)) t.pages[k] = (t.pages[k] ?? 0) + n;
  t.versions[u.version] = (t.versions[u.version] ?? 0) + 1;
  await store(env).put(key, JSON.stringify(t), { expirationTtl: USAGE_TTL });
  return true;
}

/** The owner's view: the last `days` days added up. Each install sends once a week, so 7 days ≈ weekly active installs. */
export async function readUsage(env: StatsEnv, days: number, now: Date) {
  const total: DayTotals = { installs: 0, days: 0, pages: {}, versions: {} };
  for (let i = 0; i < days; i++) {
    const day = new Date(now.getTime() - i * 86400000).toISOString().slice(0, 10);
    const raw = await store(env).get(`usage:${day}`);
    if (!raw) continue;
    try {
      const t = JSON.parse(raw) as DayTotals;
      total.installs += t.installs;
      total.days += t.days;
      for (const [k, n] of Object.entries(t.pages)) total.pages[k] = (total.pages[k] ?? 0) + n;
      for (const [k, n] of Object.entries(t.versions ?? {})) total.versions[k] = (total.versions[k] ?? 0) + n;
    } catch { /* skip a broken day */ }
  }
  const pages = Object.fromEntries(Object.entries(total.pages).sort((a, b) => b[1] - a[1]));
  return { days, installs: total.installs, averageDaysOpen: total.installs ? +(total.days / total.installs).toFixed(1) : 0, pages, versions: total.versions };
}

/** Constant-time compare, so the token can't be guessed a character at a time. */
function same(a: string, b: string) {
  if (a.length !== b.length) return false;
  let d = 0;
  for (let i = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return d === 0;
}

/** POST /v1/fps, POST /v1/usage, GET /v1/stats. Null for any other path. */
export async function handleStats(request: Request, env: StatsEnv, now = new Date()): Promise<Response | null> {
  const url = new URL(request.url);
  const json = (status: number, body: object) =>
    new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json; charset=utf-8" } });
  if (!["/v1/fps", "/v1/usage", "/v1/stats"].includes(url.pathname)) return null;
  try {
    if (url.pathname === "/v1/stats") {
      if (request.method !== "GET") return json(405, { error: "method", message: "Use GET." });
      const auth = request.headers.get("authorization") ?? "";
      if (!env.ADMIN_TOKEN || !same(auth, `Bearer ${env.ADMIN_TOKEN}`)) return json(401, { error: "unauthorized", message: "Not allowed." });
      const days = Math.min(Math.max(Number(url.searchParams.get("days") ?? 7) || 7, 1), 90);
      return json(200, await readUsage(env, days, now));
    }
    if (request.method !== "POST") return json(405, { error: "method", message: "Use POST." });
    let body: unknown;
    try { body = await request.json(); } catch { throw new StatsError(400, "bad_request", "Expected JSON."); }
    if (url.pathname === "/v1/fps") return json(200, await submitFps(env, parseFps(body), now));
    return json(200, { counted: await addUsage(env, parseUsage(body), now) });
  } catch (e) {
    if (e instanceof StatsError) return json(e.status, { error: e.code, message: e.message });
    return json(500, { error: "failed", message: "Something went wrong." });
  }
}
