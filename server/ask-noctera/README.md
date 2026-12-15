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

## Tests

`npm test` runs the server with a fake AI: limits, refusals, errors and the shape of what is sent.
