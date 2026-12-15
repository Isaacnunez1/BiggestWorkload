# Ask Noctera server

The small server between Noctera's apps and the AI. It keeps the API key, gives each install a free number of
questions a day, and caps the whole day so the bill can't run away. It runs on Cloudflare Workers (the free plan is
enough to start).

The app sends: which tool is asking (`afina`), a random install id (no name, no email), the language, the question, a
short summary of the PC, and the last few questions and answers. Nothing is stored but today's counters, which expire
after two days.

## One-time setup

1. Make a free Cloudflare account, and an Anthropic Console account with billing at console.anthropic.com. In the
   Console, create an API key for Noctera. Keep it to yourself: it goes only into Cloudflare, step 5.
2. On your computer, in this folder: `npm install`, then `npx wrangler login`.
3. `npx wrangler kv namespace create LIMITS`, and paste the id it prints into `wrangler.toml`.
4. `npx wrangler deploy`. It prints the address, like `https://ask-noctera.<you>.workers.dev`.
5. `npx wrangler secret put ANTHROPIC_API_KEY` and paste the key when it asks.
6. In the Cloudflare dashboard: Workers > ask-noctera > Settings > Variables, add `MODEL` with the model to use.
7. Put the address from step 4 into `AskServer.Address` in `src/Noctera.App/Platform/AskNoctera.cs`.

Open the address in a browser: "Ask Noctera is running." means it's up.

## Knobs (wrangler.toml)

- `FREE_PER_DAY`: questions per install per day (10).
- `IP_PER_DAY`: questions per internet address per day, so a reinstall doesn't reset it (30).
- `TOTAL_PER_DAY`: all questions from everyone in a day; past it, people see "busy, try tomorrow" (300).
- `EFFORT`: how hard the AI thinks. `low` is quick and cheap and fits short help answers.
- `FALLBACKS`: `default` retries a declined answer on another model; `off` turns that off.

Also set a monthly spend limit in the Anthropic Console as a last safety net.

## Similar PCs and usage counts (both opt-in in the app)

The same Worker also answers two small things, off in the app until the person turns them on in Settings:

- `POST /v1/fps`: after a game, the game, graphics card, resolution and frame rates. It answers with the middle frame
  rate of other PCs with the same card in the same game, once at least 3 others have sent one. Kept 180 days.
- `POST /v1/usage`: once a week, how many days Noctera was opened and how often each page was. Added into one total
  per day; install ids are not kept (only a hash, for a week, so a PC counts once).
- `GET /v1/stats?days=7`: the totals, for you only. Set the key once with `npx wrangler secret put ADMIN_TOKEN` (any
  long random text), then open it with:
  `curl -H "Authorization: Bearer <your token>" https://ask-noctera.<you>.workers.dev/v1/stats?days=7`

They use the same KV namespace as the limits. To keep them apart, create a second one
(`npx wrangler kv namespace create STATS`) and add it to `wrangler.toml` with `binding = "STATS"`.
The free Cloudflare plan allows 1,000 KV writes a day; past a few hundred players a day, the $5 plan lifts that.

## Tests

`npm test` runs the server with a fake AI: limits, refusals, errors and the shape of what is sent, plus the
similar-PCs comparison and the usage totals.
