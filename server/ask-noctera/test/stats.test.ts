import { test } from "node:test";
import assert from "node:assert/strict";
import { handle, type Env, type CounterStore } from "../src/ask.ts";
import { median, MIN_PCS } from "../src/stats.ts";

class MemoryStore implements CounterStore {
  data = new Map<string, string>();
  async get(k: string) { return this.data.get(k) ?? null; }
  async put(k: string, v: string) { this.data.set(k, v); }
}

const env = (over: Partial<Env> = {}): Env => ({ LIMITS: new MemoryStore(), ...over });
const post = (path: string, body: object) => new Request(`https://ask.example${path}`, { method: "POST", body: JSON.stringify(body) });
const fps = (install: string, avg: number, low = Math.round(avg * 0.7), gpu = "NVIDIA GeForce RTX 4070") =>
  post("/v1/fps", { install, game: "Fortnite", gpu, resolution: "2560x1440", avg, low });

test("median is the middle value", () => {
  assert.equal(median([1, 9, 5]), 5);
  assert.equal(median([1, 3, 5, 100]), 4);
  assert.equal(median([]), 0);
});

test("no comparison until enough other PCs, then the middle of the others", async () => {
  const e = env();
  for (let i = 0; i < MIN_PCS; i++) {
    const j = await (await handle(fps(`install-${i}0000`, 100 + i * 10), e)).json() as any;
    assert.equal(j.avg, null);
    assert.equal(j.pcs, i);
  }
  const j = await (await handle(fps("install-mine", 90), e)).json() as any;
  assert.deepEqual(j, { pcs: 3, avg: 110, low: 77 });
});

test("an install counts once: its newest session replaces its last", async () => {
  const e = env();
  for (let i = 0; i < 3; i++) await handle(fps(`install-${i}0000`, 100), e);
  await handle(fps("install-mine", 50), e);
  await handle(fps("install-mine", 60), e);
  const j = await (await handle(fps("install-0x0000", 100), e)).json() as any;
  assert.equal(j.pcs, 4);
});

test("the same card written differently is the same card; another card is not", async () => {
  const e = env();
  for (let i = 0; i < 3; i++) await handle(fps(`install-${i}0000`, 100), e);
  const same = await (await handle(fps("install-mine", 90, 60, "  nvidia geforce RTX 4070 "), e)).json() as any;
  assert.equal(same.pcs, 3);
  const other = await (await handle(fps("install-mine", 90, 60, "AMD Radeon RX 7800 XT"), e)).json() as any;
  assert.equal(other.pcs, 0);
});

test("bad frame rates are refused", async () => {
  const r = await handle(post("/v1/fps", { install: "install-1234", game: "Fortnite", gpu: "x", resolution: "1080p", avg: 60, low: 40 }), env());
  assert.equal(r.status, 400);
  const r2 = await handle(post("/v1/fps", { install: "install-1234", game: "Fortnite", gpu: "x", resolution: "1920x1080", avg: 60, low: 90 }), env());
  assert.equal(r2.status, 400);
});

test("usage adds up by day, once a week per install, and only the owner can read it", async () => {
  const e = env({ ADMIN_TOKEN: "owner-secret" });
  const u = (install: string) => post("/v1/usage", { install, days: 4, pages: { home: 6, games: 2 }, version: "0.1.140" });
  assert.equal(((await (await handle(u("install-aaaa"), e)).json()) as any).counted, true);
  assert.equal(((await (await handle(u("install-aaaa"), e)).json()) as any).counted, false);
  await handle(u("install-bbbb"), e);

  const closed = await handle(new Request("https://ask.example/v1/stats"), e);
  assert.equal(closed.status, 401);
  const wrong = await handle(new Request("https://ask.example/v1/stats", { headers: { authorization: "Bearer nope" } }), e);
  assert.equal(wrong.status, 401);
  const r = await handle(new Request("https://ask.example/v1/stats?days=7", { headers: { authorization: "Bearer owner-secret" } }), e);
  const j = await r.json() as any;
  assert.equal(j.installs, 2);
  assert.equal(j.averageDaysOpen, 4);
  assert.deepEqual(j.pages, { home: 12, games: 4 });
  assert.deepEqual(j.versions, { "0.1.140": 2 });
});

test("stats are closed when no owner token is set", async () => {
  const r = await handle(new Request("https://ask.example/v1/stats", { headers: { authorization: "Bearer " } }), env());
  assert.equal(r.status, 401);
});

test("usage with odd page names is refused", async () => {
  const r = await handle(post("/v1/usage", { install: "install-aaaa", days: 1, pages: { "<script>": 1 } }), env());
  assert.equal(r.status, 400);
});
