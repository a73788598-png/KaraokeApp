// KaraNova: посредник. Ключи лежат в секретах Cloudflare, в приложении и в репозитории их нет.
//   POST /gemini?model=...     -> Gemini (секрет GEMINI_KEY)
//   GET  /cover?title=&artist= -> обложка из Spotify (секреты SPOTIFY_ID, SPOTIFY_SECRET), только при точном совпадении
const hits = new Map();   // мягкий лимит на IP внутри одного экземпляра
const LIMIT = 40, WINDOW = 3600 * 1000;
const COVER_LIMIT = 120;

function limited(req, max) {
  const ip = req.headers.get("cf-connecting-ip") || "x";
  const now = Date.now();
  const key = max + ip;
  const rec = (hits.get(key) || []).filter(t => now - t < WINDOW);
  if (rec.length >= max) return true;
  rec.push(now); hits.set(key, rec);
  return false;
}

// ---- Spotify ----
let spToken = null, spExp = 0;
async function spotifyToken(env) {
  if (spToken && Date.now() < spExp - 30000) return spToken;
  const r = await fetch("https://accounts.spotify.com/api/token", {
    method: "POST",
    headers: {
      "content-type": "application/x-www-form-urlencoded",
      authorization: "Basic " + btoa(env.SPOTIFY_ID + ":" + env.SPOTIFY_SECRET),
    },
    body: "grant_type=client_credentials",
  });
  if (!r.ok) throw new Error("spotify token " + r.status);
  const j = await r.json();
  spToken = j.access_token; spExp = Date.now() + j.expires_in * 1000;
  return spToken;
}

// название без скобок, feat., знаков и регистра
function norm(s) {
  return (s || "").toLowerCase()
    .replace(/\(.*?\)|\[.*?\]/g, " ")
    .replace(/\b(feat|ft|prod)\.?\s.*$/g, " ")
    .replace(/ё/g, "е")
    .replace(/[^a-z0-9а-я]+/g, " ").trim();
}
function sameTitle(a, b) { a = norm(a); b = norm(b); return a.length > 0 && (a === b || a.startsWith(b + " ") || b.startsWith(a + " ")); }
function artistMatch(want, got) {
  const w = norm(want);
  if (!w) return true;
  return got.some(g => { const n = norm(g); return n === w || n.includes(w) || w.includes(n); });
}

async function cover(req, env, url) {
  if (!env.SPOTIFY_ID || !env.SPOTIFY_SECRET) return json({ error: "spotify not set" }, 500);
  if (limited(req, COVER_LIMIT)) return json({ error: "rate limit" }, 429);
  const title = (url.searchParams.get("title") || "").slice(0, 150);
  const artist = (url.searchParams.get("artist") || "").slice(0, 150);
  if (!title) return json({ error: "no title" }, 400);

  const token = await spotifyToken(env);
  const seen = [];
  const queries = [`track:${title} artist:${artist}`.trim(), `${artist} ${title}`.trim()];
  for (const q of queries) {
    const r = await fetch("https://api.spotify.com/v1/search?type=track&limit=10&q=" + encodeURIComponent(q), {
      headers: { authorization: "Bearer " + token },
    });
    if (!r.ok) continue;
    const j = await r.json();
    for (const t of (j.tracks?.items || [])) {
      const names = (t.artists || []).map(a => a.name);
      if (seen.length < 8) seen.push(t.name + " — " + names.join(", "));
      if (!sameTitle(t.name, title) || !artistMatch(artist, names)) continue;
      const img = (t.album?.images || [])[0];
      if (!img) continue;
      return json({ url: img.url, title: t.name, artist: names.join(", "), album: t.album?.name || "" });
    }
  }
  return json({ found: false, seen }, 404);
}

function json(o, status = 200) {
  return new Response(JSON.stringify(o), { status, headers: { "content-type": "application/json", "cache-control": "public, max-age=3600" } });
}

export default {
  async fetch(req, env) {
    const url = new URL(req.url);

    if (req.method === "GET" && url.pathname === "/cover") {
      try { return await cover(req, env, url); }
      catch (e) { return json({ error: String(e.message || e) }, 502); }
    }

    if (req.method !== "POST" || url.pathname !== "/gemini") return new Response("not found", { status: 404 });
    if (!env.GEMINI_KEY) return new Response("server key is not set", { status: 500 });

    if (limited(req, LIMIT)) return new Response("rate limit", { status: 429 });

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
