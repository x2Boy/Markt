// Markt relay for Cloudflare Workers. Deploy it in YOUR OWN Cloudflare account.
// It forwards two things only: /api/*  -> https://api.trakt.tv/*   and   /auth/* -> https://auth.trakt.tv/*
// and refuses everyone who does not send your secret key, so nobody else can use your Worker.
//
// Setup: Cloudflare dashboard -> Workers & Pages -> Create -> "Hello World" Worker -> paste this file -> Deploy.
//        Then Settings -> Variables and Secrets -> add a SECRET named RELAY_KEY (a long random string).
// Not tested by the author yet: see docs/RELAY.md.

const TARGETS = {
  "/api/": "https://api.trakt.tv/",
  "/auth/": "https://auth.trakt.tv/",
};

export default {
  async fetch(request, env) {
    if (!env.RELAY_KEY || request.headers.get("x-relay-key") !== env.RELAY_KEY) {
      return new Response("Forbidden", { status: 403 });
    }

    const url = new URL(request.url);
    const prefix = Object.keys(TARGETS).find((p) => url.pathname.startsWith(p));
    if (!prefix) return new Response("Not found", { status: 404 });

    const target = TARGETS[prefix] + url.pathname.slice(prefix.length) + url.search;

    const headers = new Headers(request.headers);
    headers.delete("x-relay-key");   // the key stays between Markt and your Worker
    headers.delete("host");
    headers.delete("cf-connecting-ip");

    const hasBody = request.method !== "GET" && request.method !== "HEAD";
    return fetch(target, { method: request.method, headers, body: hasBody ? request.body : undefined });
  },
};
