# cinder.example.com

A public landing page and a member page for people in her server. There's no Authelia in front, people just log in with Discord.

Code: `src/Cinder.Web/Site.cs` (settings, signed cookies, Discord OAuth, member check, choices, kill switch), `SiteRoutes.cs` (routes, CSP, pages, watch API, owner routes), `SiteBio.cs` (`cinder set-bio-link`). Pages: `ui/site/` (published to `/srv/cinder/cs/ui/site/`). Tests: `tests/Cinder.Tests/SiteTests.cs`.

## How requests are split

The site middleware runs first and only cares about requests where `Host` is `SITE_HOST` (default `cinder.example.com`). On that host:

- `/activity*` goes on to the Activity code, unchanged.
- `/`, `/robots.txt`, `/site/site.css`, `/face/<atlas file>`, `/auth/login`, `/auth/callback`, `/auth/logout` (POST), `/me`, `/me/change` (POST), `/watch`, `/watch/api/*` are the site.
- Everything else is a 404, including the dashboard routes, even with an `X-Cinder-Key` header.

Any other host (the auth proxy's `example.net/cinder`, LAN, OBS) sees the bot exactly as before.

## Login

1. `/auth/login?next=/me|/watch` sets `__Host-cinder_o` (signed: state, PKCE verifier, next, 10 min, HttpOnly, Secure, SameSite=Lax) and redirects to `https://discord.com/oauth2/authorize` with `scope=identify`, `prompt=none` and the fixed `redirect_uri`.
2. `/auth/callback` checks the state against the cookie (constant time, single use, 10 min), swaps the code (client id + secret, plus `code_verifier` when `SITE_PKCE=1`), reads `/users/@me` and then looks you up as a member with the bot token (`GET /guilds/<guild>/members/<id>`).
3. Members get `__Host-cinder_s` (signed, 12 h, HttpOnly, Secure, SameSite=Lax) and go to `next`. Everyone else gets the "join the server first" page and no cookie.
4. Membership is checked again at most every 10 minutes on `/me`, `/watch` and the watch API. Someone who left loses the page and their cookie.
5. Logout is a POST with the CSRF field. It stores `site_out:<uid>` (ms), which kills every cookie issued before then, in any browser.

Cookies are signed with HMAC-SHA256 using `SITE_SIGNING_KEY`, or a random key kept in `gate_state.site_key`. The MAC includes what the cookie is for (`cinder-site.session.`, `cinder-site.oauth.`, `cinder-site.csrf.`), so activity tokens and state cookies can't pass as sessions. The CSRF token is a MAC of the session id, and POSTs also need `Sec-Fetch-Site: same-origin` or a matching `Origin`.

`next` is never a URL. Only `/me` and `/watch` are accepted and anything else turns into `/me`.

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

It shows where you stand with her (verified, meaning you answered the Verify question, crew role, learning, DMs, watch list) and what she's up to, using the same safe status line as the Activity (`Activity.Status`: life sim or desktop, mood, voice).

Anything you change there goes through the bot's own code. `optin` is `Memory.SetOptin`, and it's only offered after Verify because a consent row is what Verify writes. `optout` and `forget` are `Feedback.Forget` + `Memory.ForgetUser`, both delete your messages and need the box ticked. DMs are `Messaging.NodmCommand`.

Rate limits are 300 requests a minute per IP, 600 per user, 20 changes a minute, 3 forgets an hour and 20 login starts/callbacks a minute per IP (200 overall).

## Watch

`/watch` serves the same `ui/watch.*` with base `/watch` and the site CSRF token. The API matches `WatchPublic` but uses the Discord session.

Sharing is open by default, so any logged-in member of her server can share a screen or camera. Membership gets re-checked every 10 minutes, so banned or removed people lose it. The owner can flip `watch_open` (default on) with `/cinder watch open|closed` or the dashboard Screen watching card. When it's closed only the owner and `<discord id>@discord` entries on the watch list (`watch_allow`) can share.

`watch_block` is the block list (`/cinder watch block|unblock <member>` or Block/Unblock on the dashboard, entries look like `<discord id>@discord`). It beats both open sharing and the watch list, and ends that person's session.

The rest works like normal watching: consent text, the pulsing bar, 1 session per user and 3 overall, frame limits, frames kept in RAM only, the owner kill switch and "stop all". Sessions show up in her prompt as `<discord username>@discord`. Phones without `getDisplayMedia` (iOS Safari) can't share a screen, the page hides it and says so.

The old `example.net/cinder/watch` (Authelia `Remote-User`) still works too. It's list based and the block list applies.

## Owner switches

The fastest way to shut it all off is putting the `.bak-site-*` Caddyfile back on the reverse proxy host and reloading. From the dashboard page (example.net/cinder, devtools console): `fetch('/cinder/api/site/kill',{method:'POST',headers:{'Content-Type':'application/json','X-Cinder-Ask':'1','X-Cinder-Csrf':document.body.dataset.csrf},body:'{}'}).then(r=>r.json()).then(console.log)`.

Dashboard (key + gate): `GET /cinder/api/site`, `POST /cinder/api/site/enabled {"on": false}` (logins off, every session ended, site sharing stopped), `POST /cinder/api/site/kill` (every session ended and site sharing stopped, logins stay on).

## Bio link

`cinder set-bio-link [--dry-run] [--off]` reads her app description and builds `her bio (gate_state.bio) + pronouns + "come hang: https://cinder.example.com"`, keeping the portal text if she never set a bio. It prints the old and new one, saves the old text next to the db, does a `PATCH /applications/@me` with the bot token and sets `gate_state.bio_link`, so her own `set_bio` keeps the line (C# `Profile.BioWithPronouns`).

The Python bot doesn't know about `bio_link`. If Python runs `set_bio` the link drops off until the C# bot is live or you run the command again.
