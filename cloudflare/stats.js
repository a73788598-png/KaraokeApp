// ---------- Статистика карточек и баны по устройству (база D1: привязка DB) ----------
// Лестница банов: 1-й — час, 2-й — сутки, 3-й — 3 дня, 4-й — неделя, 5-й — 10 дней, 6-й — 2 недели,
// 7-й — месяц, 8-й — 3 месяца, 9-й — 4 месяца, 10-й — 181 день, дальше — навсегда (только ручное снятие).
const BAN_LADDER = [3600, 86400, 259200, 604800, 864000, 1209600, 2592000, 7776000, 10368000, 15638400];
const VIEW_TRACK_DAY = 20, VIEW_ALL_DAY = 100;      // просмотры: засчитываются не больше
const VIEW_TRACK_BAN = 40, VIEW_ALL_BAN = 130;      // при таком числе попыток за сутки — автобан
const DEV_RE = /^[A-Za-z0-9_\-]{16,64}$/;
let dbReady = false;

async function dbEnsure(env) {
  if (dbReady) return;
  await env.DB.batch([
    env.DB.prepare("CREATE TABLE IF NOT EXISTS stats (k TEXT PRIMARY KEY, t TEXT, v INTEGER DEFAULT 0, l INTEGER DEFAULT 0, c INTEGER DEFAULT 0, h INTEGER DEFAULT 0)"),
    env.DB.prepare("CREATE TABLE IF NOT EXISTS dev (id TEXT PRIMARY KEY, lvl INTEGER DEFAULT 0, until INTEGER DEFAULT 0, perm INTEGER DEFAULT 0, reason TEXT, seen INTEGER DEFAULT 0)"),
    env.DB.prepare("CREATE TABLE IF NOT EXISTS dv (d TEXT, day INTEGER, k TEXT, n INTEGER DEFAULT 0, PRIMARY KEY (d, day, k))"),
    env.DB.prepare("CREATE TABLE IF NOT EXISTS hs (d TEXT, k TEXT, PRIMARY KEY (d, k))"),
    env.DB.prepare("CREATE TABLE IF NOT EXISTS ks (d TEXT, k TEXT, PRIMARY KEY (d, k))"),
    env.DB.prepare("CREATE TABLE IF NOT EXISTS ll (d TEXT, k TEXT, ts INTEGER, PRIMARY KEY (d, k))"),
  ]);
  try { await env.DB.prepare("ALTER TABLE dev ADD COLUMN hard INTEGER DEFAULT 0").run(); } catch (e) { /* колонка уже есть */ }
  dbReady = true;
}

function banOf(d, now) {
  if (!d) return null;
  if (d.perm) return { perm: true, until: 0, reason: d.reason || "Доступ ограничен", level: d.lvl, hard: !!d.hard };
  if (d.until > now) return { perm: false, until: d.until, reason: d.reason || "Доступ ограничен", level: d.lvl, hard: !!d.hard };
  return null;
}

async function devRow(env, id, now) {
  await env.DB.prepare("INSERT INTO dev (id, seen) VALUES (?1, ?2) ON CONFLICT(id) DO UPDATE SET seen = ?2").bind(id, now).run();
  return await env.DB.prepare("SELECT * FROM dev WHERE id = ?1").bind(id).first();
}

/** Проверка бана для других маршрутов (Каратель, озвучка). Без заголовка x-dev (старые версии) — пропускаем. */
async function banCheck(req, env) {
  try {
    const id = req.headers.get("x-dev") || "";
    if (env.REQUIRE_DEV === "1" && env.DB && !DEV_RE.test(id)) return { perm: false, until: Math.floor(Date.now() / 1000) + 3600, reason: "Доступ ограничен", level: 0, hard: false };   // опционально (переменная REQUIRE_DEV=1): запросы без id устройства не принимаются
    if (!env.DB || !DEV_RE.test(id)) return null;
    await dbEnsure(env);
    const d = await env.DB.prepare("SELECT * FROM dev WHERE id = ?1").bind(id).first();
    return banOf(d, Math.floor(Date.now() / 1000));
  } catch (e) { return null; }
}

async function applyBan(env, id, now, reason, d) {
  // атомарно: уровень растёт один раз, даже если параллельные запросы одновременно заметили накрутку
  const lvl = (d?.lvl || 0) + 1;
  const sec = BAN_LADDER[lvl - 1];
  const perm = sec ? 0 : 1;
  const until = sec ? now + sec : 0;
  const r = await env.DB.prepare("UPDATE dev SET lvl = ?2, until = ?3, perm = ?4, reason = ?5, hard = 0 WHERE id = ?1 AND lvl = ?6 AND perm = 0 AND until <= ?7")
    .bind(id, lvl, until, perm, reason, d?.lvl || 0, now).run();
  if (!r.meta?.changes) {                       // кого-то опередили — отдаём фактическое состояние
    const cur = await env.DB.prepare("SELECT * FROM dev WHERE id = ?1").bind(id).first();
    return banOf(cur, now) || { perm: false, until: now + 3600, reason, level: cur?.lvl || lvl, hard: false };
  }
  return { perm: !!perm, until, reason, level: lvl, hard: false };
}

async function statsHandler(req, env) {
  if (!env.DB) return jsonNC({ error: "no db" }, 503);
  if (limited(req, 240, "stats")) return jsonNC({ error: "limit" }, 429);   // на IP; лимит на устройство — ниже
  const rj = await readJson(req, 30000);
  if (rj.status) return jsonNC({ error: rj.status === 413 ? "too large" : "bad json" }, rj.status);
  const b = rj.v;
  if (!b || typeof b !== "object") return jsonNC({ error: "bad json" }, 400);
  const dev = String(b.dev || "");
  if (!DEV_RE.test(dev) || dev !== b.dev) return jsonNC({ error: "bad dev" }, 400);
  // заголовок x-dev (если есть) должен совпадать с id в теле
  const hdr = req.headers.get("x-dev");
  if (hdr && hdr !== dev) return jsonNC({ error: "bad dev" }, 400);
  await dbEnsure(env);
  const now = Math.floor(Date.now() / 1000), day = Math.floor(now / 86400);
  // подделка id: новые устройства создаются не чаще N в час с одного IP (иначе бан обходится бесконечной сменой id и раздувается база)
  const known = await env.DB.prepare("SELECT id FROM dev WHERE id = ?1").bind(dev).first();
  if (!known && limited(req, 12, "newdev")) return jsonNC({ error: "limit" }, 429);
  if (Math.random() < 0.02) {                      // изредка чистим старые суточные счётчики
    try { await env.DB.prepare("DELETE FROM dv WHERE day < ?1 OR (day >= 1000000 AND day < ?2)").bind(day - 2, 1000000 + day - 2).run(); } catch (e) {}
  }
  let d = await devRow(env, dev, now);
  let ban = banOf(d, now);
  const keys = [...new Set((Array.isArray(b.keys) ? b.keys : []).slice(0, 40).map(k => String(k).slice(0, 160)).filter(Boolean))];

  if (!ban) {
    const evs = (Array.isArray(b.events) ? b.events : []).slice(0, 60);
    for (const e of evs) {
      const k = String(e?.k || "").slice(0, 160), ev = String(e?.ev || "");
      if (!k || !["view", "listen", "karaoke", "heart", "unheart"].includes(ev)) continue;   // неизвестные события не создают записей
      const t = String(e?.t || "").slice(0, 120);
      await env.DB.prepare("INSERT OR IGNORE INTO stats (k, t) VALUES (?1, ?2)").bind(k, t).run();
      if (ev === "view") {
        await env.DB.prepare("INSERT INTO dv (d, day, k, n) VALUES (?1, ?2, ?3, 1) ON CONFLICT(d, day, k) DO UPDATE SET n = n + 1").bind(dev, day, k).run();
        const r = await env.DB.prepare("SELECT n, (SELECT SUM(n) FROM dv WHERE d = ?1 AND day = ?2) AS tot FROM dv WHERE d = ?1 AND day = ?2 AND k = ?3").bind(dev, day, k).first();
        if (r.n >= VIEW_TRACK_BAN || r.tot >= VIEW_ALL_BAN) {
          ban = await applyBan(env, dev, now, "Замечена подозрительная активность на этом устройстве", d);
          break;
        }
        if (r.n <= VIEW_TRACK_DAY && r.tot <= VIEW_ALL_DAY)
          await env.DB.prepare("UPDATE stats SET v = v + 1 WHERE k = ?1").bind(k).run();
      } else if (ev === "listen") {
        const last = await env.DB.prepare("SELECT ts FROM ll WHERE d = ?1 AND k = ?2").bind(dev, k).first();
        if (last && now - last.ts < 50) continue;        // не чаще одного раза в ~минуту на трек
        await env.DB.prepare("INSERT INTO ll (d, k, ts) VALUES (?1, ?2, ?3) ON CONFLICT(d, k) DO UPDATE SET ts = ?3").bind(dev, k, now).run();
        await env.DB.prepare("UPDATE stats SET l = l + 1 WHERE k = ?1").bind(k).run();
      } else if (ev === "karaoke") {
        const cr = await env.DB.prepare("SELECT n FROM dv WHERE d = ?1 AND day = ?2 AND k = '#karaoke'").bind(dev, 1000000 + day).first();
        if (cr && cr.n >= 30) continue;   // потолок «сделали караоке» на устройство в сутки (накрутка по разным трекам)
        const r = await env.DB.prepare("INSERT OR IGNORE INTO ks (d, k) VALUES (?1, ?2)").bind(dev, k).run();
        if (r.meta?.changes) {
          await env.DB.prepare("UPDATE stats SET c = c + 1 WHERE k = ?1").bind(k).run();
          await env.DB.prepare("INSERT INTO dv (d, day, k, n) VALUES (?1, ?2, '#karaoke', 1) ON CONFLICT(d, day, k) DO UPDATE SET n = n + 1").bind(dev, 1000000 + day).run();
        }
      } else if (ev === "heart") {
        const cr = await env.DB.prepare("SELECT n FROM dv WHERE d = ?1 AND day = ?2 AND k = '#heart'").bind(dev, 1000000 + day).first();
        if (cr && cr.n >= 80) continue;   // потолок новых сердечек на устройство в сутки
        const r = await env.DB.prepare("INSERT OR IGNORE INTO hs (d, k) VALUES (?1, ?2)").bind(dev, k).run();
        if (r.meta?.changes) {
          await env.DB.prepare("UPDATE stats SET h = h + 1 WHERE k = ?1").bind(k).run();
          await env.DB.prepare("INSERT INTO dv (d, day, k, n) VALUES (?1, ?2, '#heart', 1) ON CONFLICT(d, day, k) DO UPDATE SET n = n + 1").bind(dev, 1000000 + day).run();
        }
      } else if (ev === "unheart") {
        const r = await env.DB.prepare("DELETE FROM hs WHERE d = ?1 AND k = ?2").bind(dev, k).run();
        if (r.meta?.changes) await env.DB.prepare("UPDATE stats SET h = MAX(h - 1, 0) WHERE k = ?1").bind(k).run();
      }
    }
  }

  const out = {};
  if (keys.length) {
    const ph = keys.map((_, i) => "?" + (i + 1)).join(",");
    const rows = await env.DB.prepare(`SELECT k, v, l, c, h FROM stats WHERE k IN (${ph})`).bind(...keys).all();   // ph — только номера ?N, значения идут через bind
    for (const r of rows.results || []) out[r.k] = { v: r.v, l: r.l, c: r.c, h: r.h };
  }
  return jsonNC({ ban, stats: out, now });
}

// ---------- закрытая админ-страница ----------
const ADMIN_HTML = `<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>KaraNova — админка</title>
<body style="margin:0;background:#0A0A0F;color:#F4F4F8;font-family:system-ui,sans-serif;padding:16px;max-width:900px;margin:auto">
<h2 style="color:#FF3EA5">KaraNova — баны и статистика</h2>
<div id="login"><input id="key" type="password" placeholder="Секретный ключ" style="padding:10px;width:70%;border-radius:8px;border:1px solid #333;background:#15151F;color:#fff">
<button onclick="go()" style="padding:10px 16px;border-radius:8px;border:0;background:#FF3EA5;color:#fff">Войти</button></div>
<div id="app" style="display:none">
<p><button onclick="load()">Обновить</button>
<span style="margin-left:12px">Забанить устройство: <input id="bd" placeholder="id устройства" style="padding:6px;width:260px">
<input id="bdays" placeholder="дней (пусто = навсегда)" style="padding:6px;width:150px"> <input id="brs" placeholder="причина" style="padding:6px;width:160px">
<select id="bhard" style="padding:6px"><option value="0">Ограничить функции</option><option value="1">ПОЛНЫЙ бан (ничего не работает)</option></select>
<button onclick="ban()">Забанить</button></span></p>
<h3>Забанены сейчас</h3><div id="bans"></div>
<h3>Больше всего просмотров сегодня</h3><div id="top"></div>
<h3>Популярные треки</h3><div id="tracks"></div></div>
<script>
let K=sessionStorage.getItem("k")||"";
async function api(a){const r=await fetch("/admin/api",{method:"POST",headers:{"x-admin":K,"content-type":"application/json"},body:JSON.stringify(a)});if(r.status==401){sessionStorage.removeItem("k");document.getElementById("login").style.display="";document.getElementById("app").style.display="none";throw "401"}return r.json()}
function go(){K=document.getElementById("key").value;sessionStorage.setItem("k",K);load()}
function fmt(t){return t?new Date(t*1000).toLocaleString("ru"):"навсегда"}
function E(s){return String(s==null?"":s).replace(/[&<>"']/g,c=>({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]))}
function tbl(h,rows){return "<table style='width:100%;border-collapse:collapse;font-size:13px'><tr>"+h.map(x=>"<th style='text-align:left;color:#9A9AB0;padding:4px'>"+x+"</th>").join("")+"</tr>"+rows.map(r=>"<tr>"+r.map(x=>"<td style='padding:4px;border-top:1px solid #222;word-break:break-all'>"+(x&&x.raw?x.raw:E(x))+"</td>").join("")+"</tr>").join("")+"</table>"}
async function load(){try{const j=await api({a:"list"});document.getElementById("login").style.display="none";document.getElementById("app").style.display="";
document.getElementById("bans").innerHTML=j.bans.length?tbl(["Устройство","Тип","Уровень","До","Причина",""],j.bans.map(b=>[b.id,b.hard?"ПОЛНЫЙ":"функции",b.lvl,b.perm?"навсегда":fmt(b.until),b.reason||"",{raw:'<button data-d="'+E(b.id)+'" onclick="unban(this.dataset.d)">Разбанить</button>'}])):"Нет";
document.getElementById("top").innerHTML=j.top.length?tbl(["Устройство","Просмотров","Уровень",""],j.top.map(t=>[t.d,t.n,t.lvl||0,{raw:'<button data-d="'+E(t.d)+'" onclick="fill(this.dataset.d)">В поле</button>'}])):"Пока пусто";
document.getElementById("tracks").innerHTML=j.tracks.length?tbl(["Трек","Просм.","Прослуш.","Караоке","♥"],j.tracks.map(t=>[t.t||t.k,t.v,t.l,t.c,t.h])):"Пока пусто"}catch(e){}}
function fill(d){document.getElementById("bd").value=d}
async function ban(){const d=document.getElementById("bd").value.trim();if(!d)return;const n=document.getElementById("bdays").value.trim();await api({a:"ban",d,days:n?Number(n):0,hard:document.getElementById("bhard").value==="1",reason:document.getElementById("brs").value||"Ручной бан"});load()}
async function unban(d){await api({a:"unban",d});load()}
if(K)load();
</script></body></html>`;

async function adminHandler(req, env, url) {
  if (url.pathname === "/admin") return new Response(ADMIN_HTML, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store", "x-frame-options": "DENY", "x-content-type-options": "nosniff", "referrer-policy": "no-referrer", "content-security-policy": "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'" } });
  if (req.method !== "POST") return jsonNC({ error: "no" }, 405);
  // ключ только из env.ADMIN_KEY; пока он не задан (или короче 12 знаков) — ответ как при неверном ключе, без подсказок
  if (limited(req, 30, "admin")) return jsonNC({ error: "limit" }, 429);
  const given = req.headers.get("x-admin") || "";
  const okKey = !!env.DB && typeof env.ADMIN_KEY === "string" && env.ADMIN_KEY.length >= 12;
  const same = await safeEq(given, okKey ? env.ADMIN_KEY : "\u0000no-key\u0000" + crypto.randomUUID());
  if (!okKey || !same) return jsonNC({ error: "no" }, 401);
  await dbEnsure(env);
  const rj = await readJson(req, 4000);
  if (rj.status) return jsonNC({ error: rj.status === 413 ? "too large" : "bad json" }, rj.status);
  const b = rj.v || {};
  const now = Math.floor(Date.now() / 1000), day = Math.floor(now / 86400);
  if (b.a === "ban") {
    const id = String(b.d || "");
    if (!DEV_RE.test(id)) return jsonNC({ error: "bad dev" }, 400);
    await devRow(env, id, now);
    let days = Number(b.days);
    if (!Number.isFinite(days) || days < 0) return jsonNC({ error: "bad days" }, 400);
    days = Math.min(days, 36500);                  // 0 = навсегда
    await env.DB.prepare("UPDATE dev SET until = ?2, perm = ?3, reason = ?4, lvl = lvl + 1, hard = ?5 WHERE id = ?1")
      .bind(id, days ? now + Math.floor(days * 86400) : 0, days ? 0 : 1, String(b.reason || "Ручной бан").slice(0, 120), b.hard ? 1 : 0).run();
    return jsonNC({ ok: true });
  }
  if (b.a === "unban") {
    await env.DB.prepare("UPDATE dev SET until = 0, perm = 0, hard = 0 WHERE id = ?1").bind(String(b.d || "").slice(0, 64)).run();
    return jsonNC({ ok: true });
  }
  const bans = await env.DB.prepare("SELECT id, lvl, until, perm, reason, hard FROM dev WHERE perm = 1 OR until > ?1 ORDER BY seen DESC LIMIT 100").bind(now).all();
  const top = await env.DB.prepare("SELECT dv.d AS d, SUM(dv.n) AS n, dev.lvl AS lvl FROM dv LEFT JOIN dev ON dev.id = dv.d WHERE dv.day = ?1 GROUP BY dv.d ORDER BY n DESC LIMIT 20").bind(day).all();
  const tracks = await env.DB.prepare("SELECT k, t, v, l, c, h FROM stats ORDER BY (l + c * 3 + v) DESC LIMIT 30").all();
  return jsonNC({ bans: bans.results || [], top: top.results || [], tracks: tracks.results || [] });
}
