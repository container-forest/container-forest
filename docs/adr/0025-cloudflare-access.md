# ADR-0025. The CLI behind Cloudflare Access: the aggregator hands the browser's Access token to the CLI

- Status: accepted
- Date: 2026-12-06

## Context

An installation can put the panel and its API behind [Cloudflare Access](https://developers.cloudflare.com/cloudflare-one/applications/): Cloudflare lets a request reach the origin only after the person signed in with the organisation's identity provider. The browser keeps that sign-in in the `CF_Authorization` cookie, and every request Access lets through reaches the origin with the same token in the `Cf-Access-Jwt-Assertion` header.

The CLI has no such cookie. Every request it sends through Access, the first `POST /api/cli/authorizations` of `forest login` included, gets a `302` to the Access login page instead of an answer. People inside a private network (a VPN that reaches the origin directly) are not affected, but those who can't join it have no CLI at all.

Access accepts its token from a non-browser client in the `cf-access-token` header (checked against a live installation on 2026-12-06: with it, a request reaches the aggregator; with the forest token in `Authorization` as well, the API answers). The question is how the CLI gets the token.

Options considered:

1. **`cloudflared access login`.** Cloudflare's own tool runs a browser flow and stores the token; the CLI would call `cloudflared access token`. One more program to install and keep up to date on every machine, and an exchange through `login.cloudflareaccess.org` that Cloudflare doesn't document.
2. **Reimplement `cloudflared`'s exchange in the CLI.** No extra program, but the protocol is defined only by `cloudflared`'s source and may change without notice; it also needs a NaCl box implementation the base library doesn't have.
3. **Access's managed OAuth** (an OAuth 2.1 server per Access application, with dynamic client registration and refresh tokens). Standard, but in open beta, off by default, and its documentation doesn't say in which header the client sends the token; if it is `Authorization`, it collides with forest's own token.
4. **Service tokens for people** (`CF-Access-Client-Id` / `CF-Access-Client-Secret`). Shared secrets with no person behind them at Cloudflare, rotated by hand. Right for CI, wrong for people.
5. **A bypass policy for `/api/*`.** Takes Access away exactly where the most powerful requests are.
6. **The aggregator hands the token over** (chosen). The browser already passes Access when the person opens the aggregator, and the aggregator sees the token in `Cf-Access-Jwt-Assertion`. It sends it back to the CLI through the same `127.0.0.1` redirect `forest login` uses (ADR-0008), encrypted to a key only the waiting CLI has.

## Decision

### The handoff

1. The CLI notices Access: a response that redirects to `*.cloudflareaccess.com` (or to `/cdn-cgi/access/login`), or a `401` with `WWW-Authenticate: Cloudflare-Access`. Such a request never reached the aggregator, so the CLI may send it again after getting a token, a POST included.
2. The CLI creates an ephemeral P-256 key pair and a random `state`, listens on `127.0.0.1:<random port>` and opens `<server>/api/cli/cloudflare-access?port=<port>&state=<state>&key=<public key>` in the browser. The person signs in to Access there if their browser isn't signed in yet.
3. The aggregator (anonymous, rate-limited per address) takes the request's `Cf-Access-Jwt-Assertion`, seals it to the CLI's key and redirects the browser to `http://127.0.0.1:<port>/access?state=<state>&token=<sealed>`. Without the header (the request didn't come through Access) it redirects with `error=not-protected`, so the CLI can say so.
4. The CLI opens the sealed token, stores it for that server and sends it as `cf-access-token` from then on.

Sealing is ECDH on P-256 with a fresh key on the aggregator's side, HKDF-SHA256 to a 256-bit key, and AES-GCM with the `state` as associated data: `base64url(aggregator's public key) "." base64url(nonce ‖ ciphertext ‖ tag)`. Everything is in the .NET base library on both sides, with no new dependency, and NativeAOT keeps working.

Why it is safe:

- **The token never appears in plain text in a URL.** The redirect passes through the browser's history, Cloudflare and the reverse proxy's logs, which may record the `Location` header. All of them see only ciphertext. The private key lives only in the memory of the CLI process that is waiting.
- **The redirect only goes to `127.0.0.1`**, with the port from the request, as in ADR-0008. A link someone else made can only deliver the victim's own token, sealed, to the victim's own machine.
- **The aggregator doesn't verify the token.** It returns to the browser what the browser's own request carried. A request that bypasses Access with a forged header gets back its own forgery. Verifying the Access JWT on every public request is a separate decision, not needed for the handoff.
- **The Access token doesn't replace forest's.** It only gets the request through Cloudflare; the aggregator still demands an API token, and permissions are still checked only on the aggregator (invariant 4).

### In the CLI

- **Storage:** the token is kept per server (scheme, host, port) in the CLI's configuration file (0600), next to the contexts, so it also serves `forest login` before a context exists and an address given with `--url`. It is sent only to that server, like the API token. `forest logout` forgets it.
- **Expiry:** the CLI reads `exp` from the JWT's payload (only to schedule, never to trust), fetches a new token before sending a request with an expired one, and once more if Access still answers with a challenge. The browser usually still has an Access session, so this is a tab that opens and closes.
- **Not at a terminal** (no person on standard error): the CLI doesn't open a browser and fails with a message saying what to do.
- **Service tokens** for CI: with `CF_ACCESS_CLIENT_ID` and `CF_ACCESS_CLIENT_SECRET` set, the CLI sends `CF-Access-Client-Id` and `CF-Access-Client-Secret` and never runs the handoff.
- Terminals (`forest container exec`, `attach`) send the same headers on the WebSocket handshake.

## Consequences

- People outside the private network use the CLI with no extra software, signing in to Access the same way as in the panel.
- One new anonymous endpoint, `GET /api/cli/cloudflare-access`. It is a browser navigation, so it isn't in the OpenAPI document.
- The handoff needs a browser on the machine running the CLI: `forest login --device` over SSH behind Access needs a service token, or the CLI used where a browser is.
- Nothing changes for installations without Access, or for requests that reach the origin directly: no challenge, no handoff.
- If Access's managed OAuth leaves beta and settles the header question, it can replace the handoff without changing anything on the aggregator.
