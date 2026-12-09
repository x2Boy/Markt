# If Trakt is not reachable from your connection

Some internet connections cannot reach Trakt directly (it works only through a VPN). Run this first, WITHOUT the VPN:

    dotnet run --project tools\Markt.TraktTool -- diagnose

It tells you which of these you have, and the fix differs:

| What `diagnose` says | Meaning | What helps |
|---|---|---|
| "Reachable directly" | Not a network problem | nothing needed |
| "Only your DNS is wrong" | Only DNS is filtered | encrypted DNS inside Markt (planned; no relay needed) |
| "a handshake sent in pieces gets through" | The network cuts the handshake by looking for the site name in one packet | `set-bypass on`: Markt does it by itself, no VPN/proxy/relay |
| "cut during the secure handshake" / "no answer" | The site or its addresses are blocked harder | a proxy (below) or your own relay |

## Option 0: let Markt split the handshake (ON by default for now; `diagnose` tells you if it is needed)

    dotnet run --project tools\Markt.TraktTool -- set-bypass on

Only the first packet of each connection is cut into pieces; the connection is still normally encrypted and nothing passes through any
third party. It cannot be combined with a proxy. `set-bypass off` undoes it. `set-bypass auto` tries a normal connection first and uses the split handshake only if the normal one is cut (slower on the first request of each run on a filtered network). It only helps against filters that look at one packet at a time.

## Option 1: a local proxy (nothing leaves your control)
If you already run a proxy tool on this PC (for example one that exposes `socks5://127.0.0.1:1080`):

    dotnet run --project tools\Markt.TraktTool -- set-proxy socks5://127.0.0.1:1080

Markt then sends only its Trakt traffic through it, without a system-wide VPN. `set-proxy none` undoes it.

## Option 2: your own relay on Cloudflare Workers
This is the same idea as Stremio: something outside your network talks to Trakt for you. The difference is that the relay
is YOURS, not the Markt author's.

1. Create a free Cloudflare account and deploy `docs/relay/cloudflare-worker.js` as a Worker (instructions are inside the file).
2. Give it a secret named `RELAY_KEY` (any long random string).
3. Tell Markt (use your Worker's address):

       dotnet run --project tools\Markt.TraktTool -- set-relay https://YOUR-WORKER.workers.dev YOUR-RELAY-KEY

4. `login` again, then `diagnose` to check the relay is alive. `set-relay none` goes back to direct.

What the relay can see: everything Markt sends to Trakt, including your Trakt sign-in token. That is why it must be your own
Worker and why the key is stored encrypted. It cannot see file names, paths or subtitles (Markt never sends those).

Limits you should know:
- `workers.dev` addresses are themselves blocked on some connections. A custom domain on your own Cloudflare account may be needed.
- This has not been tested by the author yet.
- Google Apps Script could do the same job but is slow (seconds per call), has daily quotas and is a poor fit for live scrobbling.
  GitHub cannot act as a live relay.

## About Stremio
Stremio does not contact Trakt from your PC: its Trakt integration is an add-on that runs on Stremio's side, so Trakt sees
Stremio's servers, not your connection. Markt is built without any central server (no developer-owned backend, no collection of
viewing data), so the equivalent here is a relay that you run yourself.

## A note
A bare request to Trakt's root address returns HTTP 403 even on a working connection, so `diagnose` treats any HTTP answer as "reachable".
A network filter that cuts the handshake is a local restriction on your connection, not Trakt's. Whatever you use to get around it
is your decision; check the rules that apply to you.
