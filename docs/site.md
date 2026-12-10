# cinder.example.com

Public landing page plus a member page for people in her server. No Authelia, people log in with Discord.

Code: `src/Cinder.Web/Site.cs` (settings, signed cookies, Discord OAuth, member check, choices, kill switch), `SiteRoutes.cs` (routes, CSP, pages, watch API, owner routes), `SiteBio.cs` (`cinder set-bio-link`). Pages: `ui/site/` (published to `/srv/cinder/cs/ui/site/`). Tests: `tests/Cinder.Tests/SiteTests.cs`.

## How requests are split

The site middleware runs first and only looks at requests whose `Host` is `SITE_HOST` (default `cinder.example.com`). On that host:

- `/activity*` goes on to the Activity code, unchanged.
- `/`, `/robots.txt`, `/site/site.css`, `/face/<atlas file>`, `/auth/login`, `/auth/callback`, `/auth/logout` (POST), `/me`, `/me/change` (POST), `/watch`, `/watch/api/*` are the site.
- Everything else is a 404, including the dashboard routes, even with an `X-Cinder-Key` header.

Any other host (the auth proxy's `example.net/cinder`, LAN, OBS) sees the bot exactly as before.

## Login

1. `/auth/login?next=/me|/watch` sets `__Host-cinder_o` (signed: state, PKCE verifier, next, 10 min, HttpOnly, Secure, SameSite=Lax) and redirects to `https://discord.com/oauth2/authorize` with `scope=identify`, `prompt=none` and the fixed `redirect_uri`.
2. `/auth/callback` checks the state against the cookie (constant time, single use, 10 min), swaps the code (client id + secret, plus `code_verifier` when `SITE_PKCE=1`), reads `/users/@me`, then checks the member with the bot token (`GET /guilds/<guild>/members/<id>`).
3. Members get `__Host-cinder_s` (signed, 12 h, HttpOnly, Secure, SameSite=Lax) and go to `next`. Anyone else gets the "join the server first" page and no cookie.
4. Membership is checked again at most every 10 minutes on `/me`, `/watch` and the watch API. Someone who left loses the page and their cookie.
5. Logout is a POST with the CSRF field. It stores `site_out:<uid>` (ms) so every cookie issued before it stops working, not just the one in that browser.

Cookies are signed with HMAC-SHA256 under `SITE_SIGNING_KEY` or a random key kept in `gate_state.site_key`, with a purpose in the MAC (`cinder-site.session.`, `cinder-site.oauth.`, `cinder-site.csrf.`), so activity tokens and state cookies can't pass as sessions. The CSRF token is a MAC of the session id. POSTs also need `Sec-Fetch-Site: same-origin` or a matching `Origin`.

`next` is never a URL: only `/me` and `/watch` are accepted, anything else becomes `/me`.

## Env

| name | default | what |
|---|---|---|
| `SITE_HOST` | `cinder.example.com` | host the site answers on |
| `DISCORD_SITE_REDIRECT` | `https://<SITE_HOST>/auth/callback` | must match a redirect in the Discord portal |
| `DISCORD_INVITE_URL` | empty | `https://discord.gg/...` or `https://discord.com/invite/...`; the join button is hidden when unset or anything else |
| `SITE_PKCE` | `0` | `1` sends `code_challenge` (S256) and `code_verifier`. Discord documents PKCE for the token swap; sending it together with the client secret isn't documented, so turn it on and try one login before keeping it |
| `SITE_SIGNING_KEY` | random in db | cookie signing key |

Uses the existing `DISCORD_CLIENT_ID`, `DISCORD_CLIENT_SECRET`, `DISCORD_TOKEN`, `ALLOWED_GUILD_ID`, `OWNER_ID`.

## Member page

- Standing: verified (answered the Verify question), crew role, learning, DMs, watch list.
- What she's up to: the same safe status line as the Activity (`Activity.Status`: life sim or desktop, mood, voice).
- Choices go through the bot's own code only: `optin` = `Memory.SetOptin` (only offered after Verify, because a consent row is what Verify writes), `optout` and `forget` = `Feedback.Forget` + `Memory.ForgetUser` (both delete their messages, the form needs a ticked box), DMs = `Messaging.NodmCommand`.
- Rate limits: 300 requests a minute per IP, 600 per user, 20 changes a minute, 3 forgets an hour, 20 login starts/callbacks a minute per IP (200 overall).

## Watch

`/watch` serves the same `ui/watch.*` with base `/watch` and the site CSRF token. The API matches `WatchPublic` but uses the Discord session. By default sharing is open: every logged-in member of her guild (re-checked every 10 minutes, so banned or removed members lose it) can share a screen or camera. Switch `watch_open` (default on) is changed with `/cinder watch open|closed` (owner) or the dashboard Screen watching card; when closed only the owner and `<discord id>@discord` entries on the watch list (`watch_allow`) can share. `watch_block` is a block list (`/cinder watch block|unblock <member>`, dashboard Block/Unblock, entries like `<discord id>@discord`) that wins over open and the list and ends the person's session. Consent text, the pulsing bar, 1 session per user, 3 overall, frame limits, RAM-only frames, the owner kill switch and "stop all" are unchanged. Sessions show up in her prompt as `<discord username>@discord`. On phones without `getDisplayMedia` (iOS Safari) the page hides screen sharing and says so. The old `example.net/cinder/watch` (Authelia `Remote-User`) is unchanged: list based, block list applies. Remove it when the owner says.

## Owner switches

Fastest way: put the `.bak-site-*` Caddyfile back on the reverse proxy host and reload. From the dashboard page (example.net/cinder, devtools console): `fetch('/cinder/api/site/kill',{method:'POST',headers:{'Content-Type':'application/json','X-Cinder-Ask':'1','X-Cinder-Csrf':document.body.dataset.csrf},body:'{}'}).then(r=>r.json()).then(console.log)`.

Dashboard (key + gate): `GET /cinder/api/site`, `POST /cinder/api/site/enabled {"on": false}` (logins off, every session ended, site sharing stopped), `POST /cinder/api/site/kill` (every session ended and site sharing stopped, logins stay on).

## Bio link

`cinder set-bio-link [--dry-run] [--off]` reads her app description, builds `her bio (gate_state.bio) + pronouns + "come hang: https://cinder.example.com"` (or keeps the portal text when she never set one), prints old and new, saves the old text next to the db, `PATCH /applications/@me` with the bot token, and sets `gate_state.bio_link` so her own `set_bio` keeps the line (C# `Profile.BioWithPronouns`). The Python bot doesn't know `bio_link`, so if Python runs `set_bio` the link drops until the C# bot is live or the command runs again.
