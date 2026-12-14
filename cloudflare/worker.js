// KaraNova: посредник. Ключи лежат в секретах Cloudflare, в приложении и в репозитории их нет.
//   POST /gemini?model=...     -> Gemini (секрет GEMINI_KEY)
//   GET  /cover?title=&artist= -> обложка из Spotify (секреты SPOTIFY_ID, SPOTIFY_SECRET), только при точном совпадении
//   GET  /auth/vk?sid=&link=   -> вход через ВК ID (PKCE, без секретов ВК). Возврат от ВК приходит на тот же адрес.
//   GET  /auth/yandex?sid=&link= -> вход через Яндекс ID (PKCE, без секрета)
//   GET  /auth/result?sid=     -> приложение забирает готовый токен Firebase (один раз)
//   Нужны: секрет FIREBASE_SA (JSON сервисного аккаунта Firebase) и KV-хранилище с привязкой AUTH_KV.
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


// ---------------- вход через ВК и Яндекс ----------------
const VK_ID = "54963916";
const YA_ID = "a77338a678cc4cb88c08097eb2f9f6c9";
const FB_KEY = "AIzaSyA9w_8avUAunmSVpuJsqs6La5M_70L2Zbg";   // публичный идентификатор проекта Firebase, не секрет

const b64u = (buf) => btoa(String.fromCharCode(...new Uint8Array(buf))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
const b64uText = (s) => b64u(new TextEncoder().encode(s));
function rnd(n = 32) { const a = new Uint8Array(n); crypto.getRandomValues(a); return b64u(a).slice(0, n); }
async function challengeOf(verifier) { return b64u(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))); }

function page(title, text, ok = true) {
  const html = `<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<body style="margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:#0A0A0F;color:#F4F4F8;font-family:system-ui,sans-serif;text-align:center">
<div style="padding:32px"><div style="font-size:56px">${ok ? "✓" : "✕"}</div><h1 style="margin:12px 0;color:${ok ? "#FF3EA5" : "#FF6B6B"}">${title}</h1><p style="color:#9A9AB0;font-size:18px">${text}</p></div></body></html>`;
  return new Response(html, { headers: { "content-type": "text/html; charset=utf-8" } });
}

async function customToken(env, uid) {
  const sa = JSON.parse(env.FIREBASE_SA);
  const now = Math.floor(Date.now() / 1000);
  const head = b64uText(JSON.stringify({ alg: "RS256", typ: "JWT" }));
  const body = b64uText(JSON.stringify({
    iss: sa.client_email, sub: sa.client_email,
    aud: "https://identitytoolkit.googleapis.com/google.identity.identitytoolkit.v1.IdentityToolkit",
    iat: now, exp: now + 3000, uid,
  }));
  const pem = sa.private_key.replace(/-----[A-Z ]+-----/g, "").replace(/\s+/g, "");
  const der = Uint8Array.from(atob(pem), c => c.charCodeAt(0));
  const key = await crypto.subtle.importKey("pkcs8", der, { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }, false, ["sign"]);
  const sig = await crypto.subtle.sign("RSASSA-PKCS1-v1_5", key, new TextEncoder().encode(head + "." + body));
  return head + "." + body + "." + b64u(sig);
}

// кто сейчас вошёл в приложении (чтобы привязать ВК/Яндекс как запасной вход)
async function uidFromIdToken(idToken) {
  const r = await fetch("https://identitytoolkit.googleapis.com/v1/accounts:lookup?key=" + FB_KEY, {
    method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify({ idToken }),
  });
  if (!r.ok) return null;
  const j = await r.json();
  return j.users?.[0]?.localId || null;
}

async function authStart(env, url, prov) {
  if (!env.AUTH_KV || !env.FIREBASE_SA) return page("Вход пока не настроен", "На сервере не хватает ключей. Вернитесь в приложение и попробуйте позже.", false);
  const sid = url.searchParams.get("sid") || "";
  if (!/^[A-Za-z0-9_-]{24,64}$/.test(sid)) return page("Ошибка", "Неверный запрос.", false);
  let link = null;
  const lt = url.searchParams.get("link");
  if (lt) link = await uidFromIdToken(lt);
  const verifier = rnd(64);
  await env.AUTH_KV.put("s:" + sid, JSON.stringify({ verifier, link, prov }), { expirationTtl: 600 });
  const redirect = url.origin + "/auth/" + prov;
  const ch = await challengeOf(verifier);
  let to;
  if (prov === "vk") {
    to = "https://id.vk.ru/authorize?" + new URLSearchParams({
      response_type: "code", client_id: VK_ID, redirect_uri: redirect, state: sid,
      code_challenge: ch, code_challenge_method: "S256", scope: "vkid.personal_info",
    });
  } else {
    to = "https://oauth.yandex.ru/authorize?" + new URLSearchParams({
      response_type: "code", client_id: YA_ID, redirect_uri: redirect, state: sid,
      code_challenge: ch, code_challenge_method: "S256", force_confirm: "no",
    });
  }
  return Response.redirect(to, 302);
}

async function authCallback(env, url, prov) {
  const sid = url.searchParams.get("state") || "";
  const code = url.searchParams.get("code");
  const st = await env.AUTH_KV.get("s:" + sid, "json");
  if (!st || st.prov !== prov) return page("Ссылка устарела", "Вернитесь в приложение и нажмите вход ещё раз.", false);
  await env.AUTH_KV.delete("s:" + sid);
  const fail = async (m) => { await env.AUTH_KV.put("r:" + sid, JSON.stringify({ status: "error", message: m }), { expirationTtl: 300 }); return page("Не получилось войти", m, false); };
  if (!code) return fail(url.searchParams.get("error_description") || url.searchParams.get("error") || "Вход отменён");
  const redirect = url.origin + "/auth/" + prov;
  let extId, name = "";
  try {
    if (prov === "vk") {
      const r = await fetch("https://id.vk.ru/oauth2/auth", {
        method: "POST", headers: { "content-type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({
          grant_type: "authorization_code", code, code_verifier: st.verifier, redirect_uri: redirect,
          client_id: VK_ID, device_id: url.searchParams.get("device_id") || "", state: sid,
        }),
      });
      const t = await r.json();
      if (!r.ok || !t.access_token) return fail("ВК не подтвердил вход");
      extId = String(t.user_id || "");
      const u = await fetch("https://id.vk.ru/oauth2/user_info", {
        method: "POST", headers: { "content-type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ client_id: VK_ID, access_token: t.access_token }),
      });
      if (u.ok) { const uj = await u.json(); const x = uj.user || {}; extId = String(x.user_id || extId); name = ((x.first_name || "") + " " + (x.last_name || "")).trim(); }
    } else {
      const r = await fetch("https://oauth.yandex.ru/token", {
        method: "POST", headers: { "content-type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({ grant_type: "authorization_code", code, code_verifier: st.verifier, client_id: YA_ID }),
      });
      const t = await r.json();
      if (!r.ok || !t.access_token) return fail("Яндекс не подтвердил вход");
      const u = await fetch("https://login.yandex.ru/info?format=json", { headers: { authorization: "OAuth " + t.access_token } });
      if (!u.ok) return fail("Яндекс не отдал данные профиля");
      const x = await u.json();
      extId = String(x.id || "");
      name = x.display_name || x.real_name || x.login || "";
    }
    if (!extId) return fail("Не удалось узнать ваш номер в сервисе");
    const prefix = prov === "vk" ? "vk" : "ya";
    const key = "link:" + prefix + ":" + extId;
    let uid = await env.AUTH_KV.get(key);
    if (st.link) { uid = st.link; await env.AUTH_KV.put(key, uid); }
    else if (!uid) uid = prefix + "_" + extId;
    const token = await customToken(env, uid);
    await env.AUTH_KV.put("r:" + sid, JSON.stringify({ status: "ok", token, name, provider: prov, linked: !!st.link }), { expirationTtl: 300 });
    return page("Готово!", "Вернитесь в приложение KaraNova: вход выполнен.");
  } catch (e) {
    return fail("Ошибка сервера: " + String(e.message || e).slice(0, 120));
  }
}

async function authResult(env, url) {
  const sid = url.searchParams.get("sid") || "";
  if (!/^[A-Za-z0-9_-]{24,64}$/.test(sid) || !env.AUTH_KV) return new Response(JSON.stringify({ status: "error", message: "bad sid" }), { status: 400, headers: { "content-type": "application/json" } });
  const r = await env.AUTH_KV.get("r:" + sid);
  if (!r) return new Response(JSON.stringify({ status: "pending" }), { headers: { "content-type": "application/json", "cache-control": "no-store" } });
  await env.AUTH_KV.delete("r:" + sid);
  return new Response(r, { headers: { "content-type": "application/json", "cache-control": "no-store" } });
}

export default {
  async fetch(req, env) {
    const url = new URL(req.url);

    if (req.method === "GET" && (url.pathname === "/auth/vk" || url.pathname === "/auth/yandex")) {
      const prov = url.pathname.endsWith("vk") ? "vk" : "yandex";
      try {
        if (url.searchParams.has("code") || url.searchParams.has("error")) return await authCallback(env, url, prov);
        return await authStart(env, url, prov);
      } catch (e) { return page("Ошибка", String(e.message || e).slice(0, 150), false); }
    }
    if (req.method === "GET" && url.pathname === "/auth/result") return await authResult(env, url);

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
