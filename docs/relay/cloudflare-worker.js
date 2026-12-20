// Markt relay for Cloudflare Workers. Deploy it in YOUR OWN Cloudflare account (full tutorial: docs/RELAY.md).
//
// It forwards three things only, and refuses everyone who does not send your secret key:
//   /api/*    -> https://api.trakt.tv/*      (Trakt API)
//   /auth/*   -> https://auth.trakt.tv/*     (sign-in)
//   /media/*  -> https://media.trakt.tv/*    (posters; cached at Cloudflare so they load fast)
//   /ping     -> "markt-relay"               (the quick check Markt runs after Windows starts and every 3 hours)
//
// Setup: Cloudflare dashboard -> Workers & Pages -> Create -> "Hello World" Worker -> paste this file -> Deploy.
//        Then Settings -> Variables and Secrets -> add a SECRET named RELAY_KEY (Markt's "Generate key" button makes a good one).
// Not tested by the author against a real account yet: see docs/RELAY.md.

const TARGETS = {
  "/api/": "https://api.trakt.tv/",
  "/auth/": "https://auth.trakt.tv/",
  "/media/": "https://media.trakt.tv/",
};

// Compares two strings without stopping at the first difference.
function sameKey(a, b) {
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

export default {
  async fetch(request, env) {
    if (!env.RELAY_KEY || !sameKey(request.headers.get("x-relay-key"), env.RELAY_KEY)) {
      return new Response("Forbidden", { status: 403 });
    }

    const url = new URL(request.url);
    if (url.pathname === "/ping") return new Response("markt-relay", { status: 200, headers: { "cache-control": "no-store" } });

    const prefix = Object.keys(TARGETS).find((p) => url.pathname.startsWith(p));
    if (!prefix) return new Response("Not found", { status: 404 });

    const isMedia = prefix === "/media/";
    if (isMedia && request.method !== "GET" && request.method !== "HEAD") return new Response("Method not allowed", { status: 405 });

    const target = TARGETS[prefix] + url.pathname.slice(prefix.length) + url.search;

    const headers = new Headers(request.headers);
    headers.delete("x-relay-key");   // the key stays between Markt and your Worker
    headers.delete("host");
    headers.delete("cf-connecting-ip");
    headers.delete("x-forwarded-for");

    const hasBody = request.method !== "GET" && request.method !== "HEAD";
    const init = { method: request.method, headers, body: hasBody ? request.body : undefined, redirect: "follow" };
    // Posters never change, so Cloudflare keeps them for a week: the second request is served from its nearest data centre.
    if (isMedia) init.cf = { cacheEverything: true, cacheTtl: 604800 };
    return fetch(target, init);   // the answer is streamed straight back, nothing is stored or logged by this code
  },
};
