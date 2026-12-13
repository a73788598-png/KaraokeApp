// KaraNova: посредник к Gemini. Ключ лежит в секрете Cloudflare (GEMINI_KEY), в приложении его нет.
const hits = new Map();   // мягкий лимит на IP внутри одного экземпляра
const LIMIT = 40, WINDOW = 3600 * 1000;

export default {
  async fetch(req, env) {
    const url = new URL(req.url);
    if (req.method !== "POST" || url.pathname !== "/gemini") return new Response("not found", { status: 404 });
    if (!env.GEMINI_KEY) return new Response("server key is not set", { status: 500 });

    const ip = req.headers.get("cf-connecting-ip") || "x";
    const now = Date.now();
    const rec = (hits.get(ip) || []).filter(t => now - t < WINDOW);
    if (rec.length >= LIMIT) return new Response("rate limit", { status: 429 });
    rec.push(now); hits.set(ip, rec);

    const len = Number(req.headers.get("content-length") || 0);
    if (len > 14_000_000) return new Response("too large", { status: 413 });

    const model = url.searchParams.get("model") || "gemini-2.5-flash";
    if (!/^gemini-[0-9a-z.\-]+$/.test(model)) return new Response("bad model", { status: 400 });

    const r = await fetch(`https://generativelanguage.googleapis.com/v1beta/models/${model}:generateContent`, {
      method: "POST",
      headers: { "content-type": "application/json", "x-goog-api-key": env.GEMINI_KEY },
      body: req.body,
    });
    return new Response(r.body, { status: r.status, headers: { "content-type": "application/json" } });
  },
};
