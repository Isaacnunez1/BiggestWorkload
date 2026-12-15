import { test } from "node:test";
import assert from "node:assert/strict";
import { handle, buildMessages, parseRequest, type Env, type CounterStore } from "../src/ask.ts";

class MemoryStore implements CounterStore {
  data = new Map<string, string>();
  async get(k: string) { return this.data.get(k) ?? null; }
  async put(k: string, v: string) { this.data.set(k, v); }
}

const env = (over: Partial<Env> = {}): Env => ({
  ANTHROPIC_API_KEY: "test-key", MODEL: "test-model", LIMITS: new MemoryStore(), FREE_PER_DAY: "2", ...over,
});

const message = (content: object[], stop_reason = "end_turn") => ({
  id: "msg_1", type: "message", role: "assistant", model: "test-model", content, stop_reason, stop_sequence: null,
  usage: { input_tokens: 10, output_tokens: 5 },
});

/** A fake API: records each request body, answers with `reply`. */
function fakeApi(reply: object, status = 200) {
  const seen: { url: string; headers: Headers; body: any }[] = [];
  const f = (async (input: RequestInfo | URL, init?: RequestInit) => {
    seen.push({ url: String(input), headers: new Headers(init?.headers), body: JSON.parse(String(init?.body)) });
    return new Response(JSON.stringify(reply), { status, headers: { "content-type": "application/json", "request-id": "req_1" } });
  }) as typeof fetch;
  return { f, seen };
}

const ask = (body: object, ip = "1.2.3.4") =>
  new Request("https://ask.example/v1/ask", { method: "POST", body: JSON.stringify(body), headers: { "cf-connecting-ip": ip } });

const base = { tool: "afina", install: "abcd1234-ef", lang: "en", question: "Why is my PC slow?", context: "CPU: Ryzen 5 5600X\nGrade: C" };

test("answers, counts the question and says how many are left", async () => {
  const e = env();
  const api = fakeApi(message([{ type: "thinking", thinking: "", signature: "x" }, { type: "text", text: "Your start-up is crowded." }]));
  const r = await handle(ask(base), e, api.f);
  assert.equal(r.status, 200);
  const j = await r.json() as any;
  assert.equal(j.answer, "Your start-up is crowded.");
  assert.equal(j.left, 1);
  const sent = api.seen[0];
  assert.equal(sent.body.model, "test-model");
  assert.equal(sent.body.fallbacks, "default");
  assert.match(sent.headers.get("anthropic-beta") ?? "", /server-side-fallback-2026-07-01/);
  assert.equal(sent.body.output_config.effort, "low");
  assert.match(sent.body.system, /Answer in English\.$/);
  assert.match(sent.body.messages[0].content, /^<pc_context>\nCPU: Ryzen 5 5600X/);
  assert.match(sent.body.messages[0].content, /Why is my PC slow\?$/);
});

test("stops at the daily limit", async () => {
  const e = env();
  const api = fakeApi(message([{ type: "text", text: "ok" }]));
  assert.equal((await handle(ask(base), e, api.f)).status, 200);
  assert.equal((await handle(ask(base), e, api.f)).status, 200);
  const third = await handle(ask(base), e, api.f);
  assert.equal(third.status, 429);
  assert.deepEqual(await third.json(), { error: "limit", message: "No questions left today.", left: 0 });
  assert.equal(api.seen.length, 2);
});

test("another install on the same address is held by the address limit", async () => {
  const e = env({ FREE_PER_DAY: "10", IP_PER_DAY: "1" });
  const api = fakeApi(message([{ type: "text", text: "ok" }]));
  assert.equal((await handle(ask(base), e, api.f)).status, 200);
  assert.equal((await handle(ask({ ...base, install: "zzzz9999" }), e, api.f)).status, 429);
  assert.equal((await handle(ask({ ...base, install: "zzzz9999" }, "5.6.7.8"), e, api.f)).status, 200);
});

test("the day's total cap says busy", async () => {
  const e = env({ TOTAL_PER_DAY: "0" });
  const r = await handle(ask(base), e, fakeApi(message([])).f);
  assert.equal(r.status, 503);
  assert.equal(((await r.json()) as any).error, "busy");
});

test("a declined answer is plain and not counted", async () => {
  const e = env();
  const api = fakeApi(message([], "refusal"));
  const j = await (await handle(ask({ ...base, lang: "es" }), e, api.f)).json() as any;
  assert.equal(j.refused, true);
  assert.match(j.answer, /^No puedo ayudar/);
  assert.equal(j.left, 2);
});

test("not set up yet: no model or key", async () => {
  const r = await handle(ask(base), env({ MODEL: undefined }), fakeApi(message([])).f);
  assert.equal(r.status, 503);
  assert.equal(((await r.json()) as any).error, "unavailable");
});

test("an API error becomes a plain failure and is not counted", async () => {
  const e = env();
  const api = fakeApi({ type: "error", error: { type: "invalid_request_error", message: "bad" } }, 400);
  const r = await handle(ask(base), e, api.f);
  assert.equal(r.status, 502);
  assert.equal(((await r.json()) as any).error, "failed");
  assert.equal((e.LIMITS as MemoryStore).data.size, 0);
});

test("fallbacks can be turned off", async () => {
  const api = fakeApi(message([{ type: "text", text: "ok" }]));
  await handle(ask(base), env({ FALLBACKS: "off" }), api.f);
  assert.equal(api.seen[0].body.fallbacks, undefined);
});

test("bad requests are refused before any AI call", async () => {
  const api = fakeApi(message([]));
  for (const body of [{ ...base, question: "" }, { ...base, install: "x" }, { ...base, tool: "other" }, { ...base, lang: "fr" }, { ...base, question: "x".repeat(1001) }]) {
    assert.equal((await handle(ask(body), env(), api.f)).status, 400);
  }
  assert.equal((await handle(new Request("https://ask.example/v1/ask", { method: "POST", body: "{" }), env(), api.f)).status, 400);
  assert.equal((await handle(new Request("https://ask.example/v1/ask"), env(), api.f)).status, 405);
  assert.equal(api.seen.length, 0);
});

test("history alternates, with the PC summary at the head of the first question", () => {
  const req = parseRequest({ ...base, history: [{ q: "First?", a: "One." }, { q: "Second?", a: "Two." }] });
  const m = buildMessages(req);
  assert.deepEqual(m.map((x) => x.role), ["user", "assistant", "user", "assistant", "user"]);
  assert.match(m[0].content as string, /^<pc_context>[\s\S]*First\?$/);
  assert.equal(m[4].content, "Why is my PC slow?");
});

test("only the last turns of a long history are kept", () => {
  const history = Array.from({ length: 10 }, (_, i) => ({ q: `q${i}`, a: `a${i}` }));
  assert.equal(parseRequest({ ...base, history }).history!.length, 6);
});
