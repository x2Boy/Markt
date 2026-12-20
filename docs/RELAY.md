# Your own Cloudflare relay (step by step)

A relay is a tiny program that runs in **your own** free Cloudflare account. When your internet connection cannot reach Trakt, Markt talks to
your relay instead, and the relay talks to Trakt for you. It also fetches the posters.

> **What the relay can see:** everything Markt sends to Trakt, including your Trakt sign-in token. That is why it must be a relay you made
> yourself, and why Markt stores the relay key encrypted (Windows DPAPI). It never sees file names, paths or subtitles: Markt does not send those.

Do you need it? Open Markt > **Connection** and press **Test** with the method on **Automatic**. If it says Trakt is reachable, you do not need a relay.
Try the other methods first (split handshake, a proxy). The relay is the last resort and is only used in Automatic mode after the others fail.

## Option A: the Cloudflare dashboard (no tools to install)

1. Make a free account at <https://dash.cloudflare.com/sign-up> and sign in.
2. In the left menu open **Workers & Pages** > **Create** > **Create Worker** (or "Hello World"). Name it for example `markt-relay` and press **Deploy**.
3. Press **Edit code**. Delete what is there, open [`docs/relay/cloudflare-worker.js`](relay/cloudflare-worker.js) on GitHub, copy all of it, paste it in the editor and press **Deploy**.
4. In Markt, open **Connection**, choose **Use my Cloudflare relay**, and press **Generate key**. Copy the key from the key box (it is shown as text so you can copy it).
5. Back in Cloudflare: your Worker > **Settings** > **Variables and Secrets** > **Add**. Type **Secret**, name `RELAY_KEY`, value = the same key. Press **Deploy**.
6. Copy your Worker address (it looks like `https://markt-relay.yourname.workers.dev`) into Markt's **Relay address** box.
7. Press **Test**. When it says the relay works, press **Apply**. Press **Connect** if you have not signed in yet.

Tip: if you made your own key instead of using the button, any random text of 24 characters or more is fine. Keep it private.

## Option B: the Wrangler command line

Needs Node.js. In a folder with `cloudflare-worker.js` and `wrangler.toml` (both are in `docs/relay`):

    npx wrangler login
    npx wrangler deploy
    npx wrangler secret put RELAY_KEY      (paste the key from Markt)

Wrangler prints the address of the Worker. Put it in Markt as in step 6 above.

## How Markt uses it

| Method chosen | What happens |
|---|---|
| **Use my Cloudflare relay** | Everything goes through the relay, always. |
| **Automatic** | Normal connection first, then the split handshake, and the relay last, only if a relay address and key are saved. |

The check is **not** done when a video starts. After Windows starts and then about every 3 hours, the launcher runs a short `MarktLauncher.exe --probe`
that tries the ways in that order (all at once, in under 6 seconds) and saves the winner in `%LOCALAPPDATA%\Markt\route.json`. Markt just reads that file.
It does not keep a connection open between checks. The relay answers `/ping` for this check and serves posters from Cloudflare's cache, so it stays fast.

## If something does not work

- **"The relay says Forbidden"**: the key in Markt and the `RELAY_KEY` secret are not identical. Paste it again in both places and press **Deploy** in Cloudflare.
- **The relay address does not load at all**: `workers.dev` addresses are blocked on some connections. Add a custom domain to the Worker in Cloudflare (Worker > Settings > Domains & Routes) and use that address.
- **Test works but nothing shows**: press **Apply** and check the Activity page.
- You can use the command line tool as well: `dotnet run --project tools\Markt.TraktTool -- set-relay https://YOUR-WORKER.workers.dev YOUR-KEY`, then `diagnose`. `set-relay none` removes it.

## Limits

- The free Cloudflare plan allows 100,000 requests a day, far more than Markt needs.
- This has not been tested by the author against a real Cloudflare account yet. If a step differs, please open an issue.
- Google Apps Script could do the same job but is slow (seconds per call) and has daily quotas. GitHub cannot act as a live relay.

## Other ways round a blocked connection

- **Split handshake**: Markt cuts the first packet of each connection in pieces, which beats filters that read the site name. Nothing passes through a third party.
- **A proxy**: if you run a proxy on this PC (for example `127.0.0.1:10810`), choose **Use a proxy**, pick the type and press **Apply**. **Auto-detect** finds an active one.
- Whatever you use to get around a filter is your decision; check the rules that apply to you.
