// Zox Community Board Worker.
// API for shared flag lists. All rules are in docs/community-board.md.
//
// Secrets (set with `wrangler secret put`, never committed):
//   ADMIN_KEY — the owner's admin key.
// Identity tokens are random values; only their SHA-256 hash is stored.

const TAGS = ["illegal", "safe", "fps", "ping", "random", "funny", "nice"];
const RISK_TAGS = ["illegal", "safe"];
const REPORT_REASONS = ["spam", "stolen", "broken", "content", "other"];

// Always blocked, even if the owner edits the reserved table.
const SYSTEM_RESERVED = [
  "admin", "owner", "mod", "moderator", "staff",
  "official", "support", "system", "zoxteam",
];

// Same list as Zox.Core/Flags/FlagTypes.cs.
const FLAG_PREFIXES = [
  "FFlag", "DFFlag", "SFFlag",
  "FInt", "DFInt", "SFInt",
  "FFloat", "DFFloat", "SFFloat",
  "FString", "DFString", "SFString",
  "FLog", "DFLog", "SFLog",
];

const USERNAME_RE = /^[A-Za-z0-9_-]{3,20}$/;
const RESERVED_PATTERN_RE = /^[a-z0-9_-]{2,20}$/;
const FLAG_NAME_RE = /^[A-Za-z][A-Za-z0-9_]{2,99}$/;

const MAX_BODY = 5 * 1024 * 1024;
const MAX_FLAGS = 20000;
const MAX_TITLE = 48;
const MAX_DESC = 200;
const MAX_REPORT_TEXT = 500;
const MAX_VALUE_TEXT = 4096;

const CLAIMS_PER_IP_HOUR = 3;
const POSTS_PER_NAME_DAY = 10;
const HOUR = 3600 * 1000;
const DAY = 24 * HOUR;

// ---------------------------------------------------------------------------
// Entry
// ---------------------------------------------------------------------------

export default {
  async fetch(request, env) {
    try {
      return await route(request, env);
    } catch (e) {
      console.error("board error", (e && e.stack) || e);
      return json({ error: "server_error", message: "Something went wrong." }, 500);
    }
  },
};

async function route(request, env) {
  const url = new URL(request.url);
  const path = url.pathname.replace(/\/+$/, "") || "/";
  const parts = path.split("/").filter(Boolean);
  const method = request.method;

  if (method === "GET" && (path === "/" || path === "/health")) {
    return json({ ok: true, service: "zox-board", schema: 1 });
  }

  // Public shared struct offsets: anyone who dumps a build contributes it, and
  // Zox reads the table for its own build from here (see CheatOffsetFetcher).
  if (method === "POST" && path === "/offsets/upload") {
    return uploadOffsets(request, env);
  }
  if (method === "GET" && path === "/offsets/latest") {
    return latestOffsets(env);
  }
  if (method === "GET" && parts[0] === "offsets" && parts[1] === "struct" && parts.length === 3) {
    return getStructOffsets(env, parts[2]);
  }

  // Community-shared FastFlag tables: a local flag dump is posted here and
  // every other user on the same build downloads it on their next update.
  if (method === "POST" && path === "/offsets/flags/upload") {
    return uploadFlagOffsets(request, env);
  }
  if (method === "GET" && parts[0] === "offsets" && parts[1] === "flags" && parts.length === 3) {
    return getFlagOffsets(env, parts[2]);
  }

  if (method === "POST" && path === "/identities/claim") {
    return claimName(request, env);
  }

  if (path === "/posts") {
    if (method === "GET") return listPosts(request, env, url);
    if (method === "POST") return createPost(request, env);
  }

  if (parts[0] === "posts" && parts.length === 2) {
    if (method === "GET") return getPost(request, env, parts[1]);
    if (method === "PATCH") return editPost(request, env, parts[1]);
    if (method === "DELETE") return deletePost(request, env, parts[1]);
  }

  if (parts[0] === "posts" && parts.length === 3) {
    if (method === "POST" && parts[2] === "vote") return votePost(request, env, parts[1]);
    if (method === "POST" && parts[2] === "use") return usePost(request, env, parts[1]);
    if (method === "POST" && parts[2] === "report") return reportPost(request, env, parts[1]);
  }

  if (parts[0] === "admin") {
    if (!env.ADMIN_KEY || !(await adminKeyOk(request, env.ADMIN_KEY))) {
      return fail(403, "forbidden", "Admin key missing or wrong.");
    }
    if (method === "POST" && path === "/admin/pin") return adminPin(request, env);
    if (method === "POST" && path === "/admin/status") return adminStatus(request, env);
    if (method === "GET" && path === "/admin/reports") return adminReports(env);
    if (method === "POST" && path === "/admin/reset-name") return adminResetName(request, env);
    if (method === "POST" && path === "/admin/reserve-name") return adminReserveName(request, env);
    if (method === "POST" && path === "/admin/claim-reserved") return adminClaimReserved(request, env);
    return fail(404, "not_found", "Unknown admin route.");
  }

  return fail(404, "not_found", "Unknown route.");
}

// ---------------------------------------------------------------------------
// Responses and small helpers
// ---------------------------------------------------------------------------

function json(data, status = 200) {
  return new Response(JSON.stringify(data), {
    status,
    headers: {
      "content-type": "application/json; charset=utf-8",
      "cache-control": "no-store",
    },
  });
}

function fail(status, code, message) {
  return json({ error: code, message }, status);
}

async function readJson(request) {
  const len = request.headers.get("content-length");
  if (len && Number(len) > MAX_BODY) {
    return { error: fail(413, "too_large", "The post is too large.") };
  }
  const text = await request.text();
  if (text.length > MAX_BODY) {
    return { error: fail(413, "too_large", "The post is too large.") };
  }
  if (!text.trim()) return { json: {} };
  try {
    const v = JSON.parse(text);
    if (!v || typeof v !== "object" || Array.isArray(v)) {
      return { error: fail(400, "bad_json", "Expected a JSON object.") };
    }
    return { json: v };
  } catch {
    return { error: fail(400, "bad_json", "Invalid JSON.") };
  }
}

async function sha256hex(text) {
  const d = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(d)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

function newToken() {
  const b = new Uint8Array(32);
  crypto.getRandomValues(b);
  let s = "";
  for (const x of b) s += String.fromCharCode(x);
  return btoa(s).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function newId(len) {
  const chars = "abcdefghijklmnopqrstuvwxyz0123456789";
  const b = new Uint8Array(len);
  crypto.getRandomValues(b);
  let s = "";
  for (const x of b) s += chars[x % chars.length];
  return s;
}

async function adminKeyOk(request, adminKey) {
  const given = request.headers.get("x-admin-key") || "";
  if (!given) return false;
  const [a, b] = await Promise.all([sha256hex(given), sha256hex(adminKey)]);
  let diff = a.length ^ b.length;
  for (let i = 0; i < Math.min(a.length, b.length); i++) {
    diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  }
  return diff === 0;
}

async function getIdentity(request, env) {
  const auth = (request.headers.get("authorization") || "").trim();
  const m = /^Bearer\s+(.+)$/i.exec(auth);
  if (!m) return null;
  const hash = await sha256hex(m[1].trim());
  return await env.DB
    .prepare("SELECT name_key, display, is_owner, token_hash FROM names WHERE token_hash = ?")
    .bind(hash)
    .first();
}

async function isReserved(env, key) {
  if (SYSTEM_RESERVED.includes(key)) return true;
  const exact = await env.DB
    .prepare("SELECT 1 AS x FROM reserved WHERE pattern = ? AND kind = 'exact'")
    .bind(key)
    .first();
  if (exact) return true;
  const rows = await env.DB
    .prepare("SELECT pattern FROM reserved WHERE kind = 'prefix'")
    .all();
  return (rows.results || []).some((r) => key.startsWith(r.pattern));
}

// ---------------------------------------------------------------------------
// Validation
// ---------------------------------------------------------------------------

function parseUsername(raw) {
  if (typeof raw !== "string") return null;
  const trimmed = raw.trim();
  if (!USERNAME_RE.test(trimmed)) return null;
  return { key: trimmed.toLowerCase(), display: trimmed };
}

function parseTitle(raw) {
  if (typeof raw !== "string") return { error: "Title is required." };
  const t = raw.trim();
  if (t.length < 1 || t.length > MAX_TITLE) {
    return { error: `Title must be 1 to ${MAX_TITLE} characters.` };
  }
  return { title: t };
}

function parseDescription(raw) {
  if (raw === undefined || raw === null) return { description: "" };
  if (typeof raw !== "string") return { error: "Description must be text." };
  const d = raw.trim();
  if (d.length > MAX_DESC) return { error: `Description can be at most ${MAX_DESC} characters.` };
  return { description: d };
}

function parseTags(raw) {
  if (!Array.isArray(raw)) return { error: "Tags must be a list." };
  const tags = [];
  for (const t of raw) {
    if (typeof t !== "string" || !TAGS.includes(t)) return { error: "Unknown tag." };
    if (!tags.includes(t)) tags.push(t);
  }
  if (tags.length < 1 || tags.length > 4) return { error: "Choose 1 to 4 tags." };
  if (tags.filter((t) => RISK_TAGS.includes(t)).length > 1) {
    return { error: "Choose one risk tag: illegal or safe." };
  }
  return { tags };
}

// Neutral prefix for a bare name, picked from its value. Mirrors
// FlagTypes.PrefixForType in the app.
function prefixForValue(text) {
  const s = text.trim();
  if (/^(true|false)$/i.test(s)) return "FFlag";
  if (/^-?\d+$/.test(s)) return "FInt";
  if (/^-?(\d+\.\d*|\.\d+)$/.test(s)) return "FFloat";
  return "FString";
}

function parseFlags(raw) {
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
    return { error: "Flags must be an object of name to value." };
  }
  const names = Object.keys(raw);
  if (names.length < 1) return { error: "A list needs at least one flag." };
  if (names.length > MAX_FLAGS) return { error: `No more than ${MAX_FLAGS} flags.` };

  const map = {};
  for (const name of names) {
    if (!FLAG_NAME_RE.test(name)) return { error: `Bad flag name: ${name.slice(0, 40)}` };
    const v = raw[name];
    let text;
    if (typeof v === "string") text = v;
    else if (typeof v === "boolean") text = v ? "true" : "false";
    else if (typeof v === "number" && Number.isFinite(v)) text = String(v);
    else return { error: `Bad value for ${name.slice(0, 40)}` };
    if (text.length > MAX_VALUE_TEXT) {
      return { error: `Value too long for ${name.slice(0, 40)}` };
    }
    // Older app builds can send a bare name. Give it the prefix its value
    // implies instead of asking the poster to know one.
    const fixed = FLAG_PREFIXES.some((p) => name.startsWith(p))
      ? name
      : prefixForValue(text) + name;
    if (!FLAG_PREFIXES.some((p) => fixed.startsWith(p) && fixed.length > p.length)) {
      return { error: `Flag name needs a name after its prefix: ${fixed.slice(0, 40)}` };
    }
    if (fixed.length > 100) {
      return { error: `Bad flag name: ${fixed.slice(0, 40)}` };
    }
    map[fixed] = text;
  }

  const serialized = JSON.stringify(map);
  if (serialized.length > MAX_BODY) return { error: "The flag list is too large." };
  return { map, serialized, count: names.length };
}

// ---------------------------------------------------------------------------
// Names and identity
// ---------------------------------------------------------------------------

async function claimName(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;

  const u = parseUsername(body.json.username);
  if (!u) return fail(400, "bad_username", "Username must be 3 to 20 letters, digits, _ or -.");
  if (await isReserved(env, u.key)) return fail(403, "name_reserved", "That name is reserved.");

  const ip = request.headers.get("cf-connecting-ip") || "unknown";
  const ipHash = (await sha256hex((env.ADMIN_KEY || "no-key") + "|" + ip)).slice(0, 24);
  const now = Date.now();

  const recent = await env.DB
    .prepare("SELECT COUNT(*) AS n FROM names WHERE ip_hash = ? AND created_at > ?")
    .bind(ipHash, now - HOUR)
    .first();
  if ((recent && recent.n ? recent.n : 0) >= CLAIMS_PER_IP_HOUR) {
    return fail(429, "rate_limited", "Too many new names from this network. Try again later.");
  }

  const token = newToken();
  const hash = await sha256hex(token);

  // Atomic first claim: the unique key decides the winner.
  const inserted = await env.DB
    .prepare(
      "INSERT INTO names (name_key, display, token_hash, is_owner, ip_hash, created_at) " +
      "VALUES (?, ?, ?, 0, ?, ?) ON CONFLICT(name_key) DO NOTHING"
    )
    .bind(u.key, u.display, hash, ipHash, now)
    .run();
  if (inserted.meta.changes === 1) {
    return json({ username: u.display, token }, 201);
  }

  // A reset name has no token_hash bound; it can be claimed again.
  const reclaimed = await env.DB
    .prepare(
      "UPDATE names SET display = ?, token_hash = ?, is_owner = 0, ip_hash = ?, created_at = ? " +
      "WHERE name_key = ? AND token_hash IS NULL"
    )
    .bind(u.display, hash, ipHash, now, u.key)
    .run();
  if (reclaimed.meta.changes === 1) {
    return json({ username: u.display, token }, 201);
  }

  return fail(409, "name_taken", "That name is already claimed.");
}

// ---------------------------------------------------------------------------
// Posts
// ---------------------------------------------------------------------------

const POST_COLUMNS =
  "p.id, p.title, p.description, p.author_key, p.flag_count, p.version, " +
  "p.created_at, p.updated_at, p.pinned, p.status, p.upvotes, p.downvotes, p.uses, " +
  "n.display AS author_display, n.is_owner AS author_is_owner";

function cardOf(row, tagMap, votes) {
  return {
    id: row.id,
    title: row.title,
    description: row.description,
    author: row.author_display || row.author_key,
    authorOwner: !!row.author_is_owner,
    tags: (tagMap && tagMap.get(row.id)) || [],
    flagCount: row.flag_count,
    createdAt: new Date(row.created_at).toISOString(),
    updatedAt: new Date(row.updated_at).toISOString(),
    version: row.version,
    pinned: !!row.pinned,
    upvotes: row.upvotes,
    downvotes: row.downvotes,
    score: row.upvotes - row.downvotes,
    uses: row.uses,
    myVote: (votes && votes.get(row.id)) || 0,
  };
}

async function tagsFor(env, ids) {
  const map = new Map();
  if (!ids.length) return map;
  const ph = ids.map(() => "?").join(",");
  const rows = (await env.DB
    .prepare(`SELECT post_id, tag FROM post_tags WHERE post_id IN (${ph})`)
    .bind(...ids)
    .all()).results || [];
  for (const r of rows) {
    if (!map.has(r.post_id)) map.set(r.post_id, []);
    map.get(r.post_id).push(r.tag);
  }
  for (const list of map.values()) list.sort();
  return map;
}

async function votesFor(env, nameKey, ids) {
  const map = new Map();
  if (!ids.length) return map;
  const ph = ids.map(() => "?").join(",");
  const rows = (await env.DB
    .prepare(`SELECT post_id, value FROM votes WHERE name_key = ? AND post_id IN (${ph})`)
    .bind(nameKey, ...ids)
    .all()).results || [];
  for (const r of rows) map.set(r.post_id, r.value);
  return map;
}

async function loadPost(env, id, me) {
  const row = await env.DB
    .prepare(
      `SELECT ${POST_COLUMNS}, p.flags FROM posts p LEFT JOIN names n ON n.name_key = p.author_key WHERE p.id = ?`
    )
    .bind(id)
    .first();
  if (!row) return null;
  const tags = await tagsFor(env, [id]);
  const votes = me ? await votesFor(env, me.name_key, [id]) : new Map();
  const card = cardOf(row, tags, votes);
  return { ...card, status: row.status, flags: JSON.parse(row.flags) };
}

async function listPosts(request, env, url) {
  const me = await getIdentity(request, env);
  const sort = url.searchParams.get("sort") || "latest";
  const mine = url.searchParams.get("mine") === "1";
  if (mine && !me) return fail(401, "login_required", "Pick a username first.");

  const rawTags = (url.searchParams.get("tags") || "")
    .split(",")
    .map((s) => s.trim())
    .filter(Boolean);
  for (const t of rawTags) {
    if (!TAGS.includes(t)) return fail(400, "bad_tags", "Unknown tag.");
  }
  const tags = [...new Set(rawTags)];
  const q = (url.searchParams.get("q") || "").trim().slice(0, 60);

  const where = ["p.status = 'live'"];
  const binds = [];

  if (mine) {
    where.push("p.author_key = ?");
    binds.push(me.name_key);
  }
  for (const t of tags) {
    where.push("EXISTS (SELECT 1 FROM post_tags pt WHERE pt.post_id = p.id AND pt.tag = ?)");
    binds.push(t);
  }
  if (q) {
    const like = "%" + q.replace(/[\\%_]/g, (c) => "\\" + c) + "%";
    where.push(
      "(p.title LIKE ? ESCAPE '\\' OR n.display LIKE ? ESCAPE '\\' " +
      "OR p.author_key LIKE ? ESCAPE '\\' OR p.flags LIKE ? ESCAPE '\\')"
    );
    binds.push(like, like, like, like);
  }

  let order;
  if (sort === "uses") order = "p.pinned DESC, p.uses DESC, p.updated_at DESC";
  else if (sort === "random") order = "p.pinned DESC, RANDOM()";
  else order = "p.pinned DESC, p.updated_at DESC";

  const sql =
    `SELECT ${POST_COLUMNS} FROM posts p ` +
    `LEFT JOIN names n ON n.name_key = p.author_key ` +
    `WHERE ${where.join(" AND ")} ORDER BY ${order} LIMIT 200`;

  const rows = (await env.DB.prepare(sql).bind(...binds).all()).results || [];
  const ids = rows.map((r) => r.id);
  const tagMap = await tagsFor(env, ids);
  const votes = me ? await votesFor(env, me.name_key, ids) : new Map();

  return json({ posts: rows.map((r) => cardOf(r, tagMap, votes)) });
}

async function getPost(request, env, id) {
  const me = await getIdentity(request, env);
  const post = await loadPost(env, id, me);
  if (!post || post.status !== "live") return fail(404, "not_found", "Post not found.");
  return json({ post });
}

async function createPost(request, env) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const body = await readJson(request);
  if (body.error) return body.error;
  const b = body.json;

  const title = parseTitle(b.title);
  if (title.error) return fail(400, "bad_title", title.error);
  const desc = parseDescription(b.description);
  if (desc.error) return fail(400, "bad_description", desc.error);
  const tags = parseTags(b.tags);
  if (tags.error) return fail(400, "bad_tags", tags.error);
  const flags = parseFlags(b.flags);
  if (flags.error) return fail(400, "bad_flags", flags.error);

  const now = Date.now();
  const countRow = await env.DB
    .prepare("SELECT COUNT(*) AS n FROM posts WHERE author_key = ? AND created_at > ?")
    .bind(me.name_key, now - DAY)
    .first();
  if ((countRow && countRow.n ? countRow.n : 0) >= POSTS_PER_NAME_DAY) {
    return fail(429, "rate_limited", "You reached the daily post limit for this name.");
  }

  let id = null;
  for (let attempt = 0; attempt < 5 && !id; attempt++) {
    const candidate = newId(8);
    const stmts = [
      env.DB.prepare(
        "INSERT INTO posts (id, title, description, author_key, author_hash, flags, flag_count, version, " +
        "created_at, updated_at, pinned, status, upvotes, downvotes, uses) " +
        "VALUES (?, ?, ?, ?, ?, ?, ?, 1, ?, ?, 0, 'live', 0, 0, 0)"
      ).bind(candidate, title.title, desc.description, me.name_key, me.token_hash, flags.serialized, flags.count, now, now),
    ];
    for (const t of tags.tags) {
      stmts.push(env.DB.prepare("INSERT INTO post_tags (post_id, tag) VALUES (?, ?)").bind(candidate, t));
    }
    try {
      await env.DB.batch(stmts);
      id = candidate;
    } catch (e) {
      if (!String(e).includes("UNIQUE")) throw e;
    }
  }
  if (!id) return fail(500, "id_failed", "Could not make a post id.");

  await env.DB
    .prepare("UPDATE names SET last_post_at = ? WHERE name_key = ?")
    .bind(now, me.name_key)
    .run();

  return json({ post: await loadPost(env, id, me) }, 201);
}

async function editPost(request, env, id) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const row = await env.DB.prepare("SELECT * FROM posts WHERE id = ?").bind(id).first();
  if (!row || row.status === "removed") return fail(404, "not_found", "Post not found.");
  if (row.author_hash !== me.token_hash) return fail(403, "not_your_post", "Only the author can edit this post.");

  const body = await readJson(request);
  if (body.error) return body.error;
  const b = body.json;

  const sets = [];
  const binds = [];
  const tagStmts = [];

  if (b.title !== undefined) {
    const title = parseTitle(b.title);
    if (title.error) return fail(400, "bad_title", title.error);
    sets.push("title = ?");
    binds.push(title.title);
  }
  if (b.description !== undefined) {
    const desc = parseDescription(b.description);
    if (desc.error) return fail(400, "bad_description", desc.error);
    sets.push("description = ?");
    binds.push(desc.description);
  }
  if (b.tags !== undefined) {
    const tags = parseTags(b.tags);
    if (tags.error) return fail(400, "bad_tags", tags.error);
    tagStmts.push(env.DB.prepare("DELETE FROM post_tags WHERE post_id = ?").bind(id));
    for (const t of tags.tags) {
      tagStmts.push(env.DB.prepare("INSERT INTO post_tags (post_id, tag) VALUES (?, ?)").bind(id, t));
    }
  }
  if (b.flags !== undefined) {
    const flags = parseFlags(b.flags);
    if (flags.error) return fail(400, "bad_flags", flags.error);
    sets.push("flags = ?", "flag_count = ?");
    binds.push(flags.serialized, flags.count);
  }

  const now = Date.now();
  sets.push("updated_at = ?", "version = version + 1");
  binds.push(now);

  await env.DB.batch([
    env.DB.prepare(`UPDATE posts SET ${sets.join(", ")} WHERE id = ?`).bind(...binds, id),
    ...tagStmts,
  ]);

  return json({ post: await loadPost(env, id, me) });
}

async function deletePost(request, env, id) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const res = await env.DB
    .prepare(
      "UPDATE posts SET status = 'removed', updated_at = ? " +
      "WHERE id = ? AND author_hash = ? AND status != 'removed'"
    )
    .bind(Date.now(), id, me.token_hash)
    .run();
  if (res.meta.changes !== 1) return fail(404, "not_found", "Post not found.");
  return json({ ok: true });
}

async function votePost(request, env, id) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const body = await readJson(request);
  if (body.error) return body.error;
  const v = body.json.value;
  if (v !== 1 && v !== -1 && v !== 0) {
    return fail(400, "bad_vote", "Vote must be 1, -1 or 0.");
  }

  const post = await env.DB.prepare("SELECT id, status FROM posts WHERE id = ?").bind(id).first();
  if (!post || post.status !== "live") return fail(404, "not_found", "Post not found.");

  const now = Date.now();
  const stmts = [];
  if (v === 0) {
    stmts.push(
      env.DB.prepare("DELETE FROM votes WHERE post_id = ? AND name_key = ?").bind(id, me.name_key)
    );
  } else {
    stmts.push(
      env.DB.prepare(
        "INSERT INTO votes (post_id, name_key, value, created_at) VALUES (?, ?, ?, ?) " +
        "ON CONFLICT(post_id, name_key) DO UPDATE SET value = excluded.value, created_at = excluded.created_at"
      ).bind(id, me.name_key, v, now)
    );
  }
  stmts.push(
    env.DB.prepare(
      "UPDATE posts SET " +
      "upvotes = (SELECT COUNT(*) FROM votes WHERE post_id = ? AND value = 1), " +
      "downvotes = (SELECT COUNT(*) FROM votes WHERE post_id = ? AND value = -1) WHERE id = ?"
    ).bind(id, id, id)
  );
  await env.DB.batch(stmts);

  const counts = await env.DB
    .prepare("SELECT upvotes, downvotes FROM posts WHERE id = ?")
    .bind(id)
    .first();
  return json({
    upvotes: counts.upvotes,
    downvotes: counts.downvotes,
    score: counts.upvotes - counts.downvotes,
    myVote: v,
  });
}

async function usePost(request, env, id) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const post = await env.DB.prepare("SELECT id, status FROM posts WHERE id = ?").bind(id).first();
  if (!post || post.status !== "live") return fail(404, "not_found", "Post not found.");

  const ins = await env.DB
    .prepare("INSERT OR IGNORE INTO post_uses (post_id, name_key, created_at) VALUES (?, ?, ?)")
    .bind(id, me.name_key, Date.now())
    .run();
  const counted = ins.meta.changes === 1;
  if (counted) {
    await env.DB
      .prepare("UPDATE posts SET uses = (SELECT COUNT(*) FROM post_uses WHERE post_id = ?) WHERE id = ?")
      .bind(id, id)
      .run();
  }
  const row = await env.DB.prepare("SELECT uses FROM posts WHERE id = ?").bind(id).first();
  return json({ uses: row.uses, counted });
}

async function reportPost(request, env, id) {
  const me = await getIdentity(request, env);
  if (!me) return fail(401, "login_required", "Pick a username first.");

  const post = await env.DB.prepare("SELECT id, status FROM posts WHERE id = ?").bind(id).first();
  if (!post || post.status !== "live") return fail(404, "not_found", "Post not found.");

  const body = await readJson(request);
  if (body.error) return body.error;
  const reason = body.json.reason;
  if (!REPORT_REASONS.includes(reason)) {
    return fail(400, "bad_reason", "Report reason must be spam, stolen, broken, content or other.");
  }
  const rawText = body.json.text;
  if (rawText !== undefined && rawText !== null && typeof rawText !== "string") {
    return fail(400, "bad_text", "Report text must be text.");
  }
  const text = typeof rawText === "string" ? rawText.trim().slice(0, MAX_REPORT_TEXT) : "";

  try {
    await env.DB
      .prepare(
        "INSERT INTO reports (id, post_id, reporter_key, reason, text, status, created_at) " +
        "VALUES (?, ?, ?, ?, ?, 'open', ?)"
      )
      .bind(newId(10), id, me.name_key, reason, text, Date.now())
      .run();
  } catch (e) {
    if (String(e).includes("UNIQUE")) {
      return fail(409, "already_reported", "You already reported this post.");
    }
    throw e;
  }
  return json({ ok: true }, 201);
}

// ---------------------------------------------------------------------------
// Admin
// ---------------------------------------------------------------------------

async function adminLog(env, action, detail) {
  await env.DB
    .prepare("INSERT INTO admin_log (action, detail, created_at) VALUES (?, ?, ?)")
    .bind(action, detail, Date.now())
    .run();
}

async function adminPin(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const id = body.json.id;
  const pinned = body.json.pinned;
  if (typeof id !== "string" || typeof pinned !== "boolean") {
    return fail(400, "bad_request", "Send id and pinned (true or false).");
  }
  const res = await env.DB
    .prepare("UPDATE posts SET pinned = ? WHERE id = ?")
    .bind(pinned ? 1 : 0, id)
    .run();
  if (res.meta.changes !== 1) return fail(404, "not_found", "Post not found.");
  await adminLog(env, pinned ? "pin" : "unpin", id);
  return json({ ok: true, pinned });
}

async function adminStatus(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const id = body.json.id;
  const status = body.json.status;
  if (typeof id !== "string" || !["live", "hidden", "removed"].includes(status)) {
    return fail(400, "bad_request", "Send id and status (live, hidden or removed).");
  }
  const res = await env.DB
    .prepare("UPDATE posts SET status = ?, updated_at = ? WHERE id = ?")
    .bind(status, Date.now(), id)
    .run();
  if (res.meta.changes !== 1) return fail(404, "not_found", "Post not found.");
  await adminLog(env, "status:" + status, id);
  return json({ ok: true, status });
}

async function adminReports(env) {
  const rows = (await env.DB
    .prepare(
      "SELECT r.id, r.post_id, r.reporter_key, r.reason, r.text, r.status, r.created_at, " +
      "p.title AS post_title, p.author_key AS post_author, p.status AS post_status " +
      "FROM reports r LEFT JOIN posts p ON p.id = r.post_id " +
      "ORDER BY r.created_at DESC LIMIT 200"
    )
    .all()).results || [];
  return json({
    reports: rows.map((r) => ({
      id: r.id,
      postId: r.post_id,
      postTitle: r.post_title,
      postAuthor: r.post_author,
      postStatus: r.post_status,
      reporter: r.reporter_key,
      reason: r.reason,
      text: r.text,
      status: r.status,
      createdAt: new Date(r.created_at).toISOString(),
    })),
  });
}

async function adminResetName(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const u = parseUsername(body.json.username);
  if (!u) return fail(400, "bad_username", "Username must be 3 to 20 letters, digits, _ or -.");

  const res = await env.DB
    .prepare("UPDATE names SET token_hash = NULL WHERE name_key = ?")
    .bind(u.key)
    .run();
  if (res.meta.changes !== 1) return fail(404, "not_found", "That name is not claimed.");
  await adminLog(env, "reset-name", u.key);
  return json({ ok: true, username: u.display });
}

async function adminReserveName(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const b = body.json;
  const pattern = typeof b.pattern === "string" ? b.pattern.trim().toLowerCase() : "";
  const kind = b.kind === "prefix" ? "prefix" : "exact";
  const remove = b.remove === true;

  if (!RESERVED_PATTERN_RE.test(pattern)) {
    return fail(400, "bad_pattern", "Pattern must be 2 to 20 lowercase letters, digits, _ or -.");
  }

  if (remove) {
    const res = await env.DB
      .prepare("DELETE FROM reserved WHERE pattern = ? AND kind = ?")
      .bind(pattern, kind)
      .run();
    if (res.meta.changes !== 1) return fail(404, "not_found", "That reserved name is not in the list.");
    await adminLog(env, "unreserve-name", `${kind}:${pattern}`);
    return json({ ok: true, removed: true, pattern, kind });
  }

  await env.DB
    .prepare(
      "INSERT INTO reserved (pattern, kind, created_at) VALUES (?, ?, ?) " +
      "ON CONFLICT(pattern) DO UPDATE SET kind = excluded.kind"
    )
    .bind(pattern, kind, Date.now())
    .run();
  await adminLog(env, "reserve-name", `${kind}:${pattern}`);
  return json({ ok: true, pattern, kind });
}

async function adminClaimReserved(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const u = parseUsername(body.json.username);
  if (!u) return fail(400, "bad_username", "Username must be 3 to 20 letters, digits, _ or -.");
  if (!(await isReserved(env, u.key))) {
    return fail(400, "not_reserved", "That name is not reserved. Use the normal claim instead.");
  }

  const token = newToken();
  const hash = await sha256hex(token);
  const now = Date.now();

  const inserted = await env.DB
    .prepare(
      "INSERT INTO names (name_key, display, token_hash, is_owner, ip_hash, created_at) " +
      "VALUES (?, ?, ?, 1, NULL, ?) ON CONFLICT(name_key) DO NOTHING"
    )
    .bind(u.key, u.display, hash, now)
    .run();
  if (inserted.meta.changes !== 1) {
    const reclaimed = await env.DB
      .prepare(
        "UPDATE names SET display = ?, token_hash = ?, is_owner = 1, ip_hash = NULL, created_at = ? " +
        "WHERE name_key = ? AND token_hash IS NULL"
      )
      .bind(u.display, hash, now, u.key)
      .run();
    if (reclaimed.meta.changes !== 1) return fail(409, "name_taken", "That name is already claimed.");
  }

  await adminLog(env, "claim-reserved", u.key);
  return json({ username: u.display, token, owner: true }, 201);
}

// ---------------------------------------------------------------------------
// Shared struct offsets
// ---------------------------------------------------------------------------
// Shape is the same object Zox's dumper writes:
//   { "version": "version-<16 hex>", "offsets": { "Camera.Rotation": 192, ... } }
// The uploader is anonymous (no username needed): these are offsets, not posts.
// Validation is structural so a junk/truncated upload cannot poison a build.

const OFFSET_VERSION_RE = /^version-[0-9a-f]{16}$/;
const OFFSET_KEY_RE = /^[A-Za-z][A-Za-z0-9_.]{0,79}$/;
const OFFSET_KEY_MIN = 16;
const OFFSET_KEY_MAX = 1000; // a full getvexor table is ~500 keys
const OFFSET_VALUE_MAX = 256 * 1024 * 1024; // RVAs and field offsets sit far below 256 MB
const OFFSET_REQUIRED = [
  "FakeDataModel.Pointer",
  "FakeDataModel.RealDataModel",
  "Instance.ChildrenStart",
  "Primitive.Position",
  "VisualEngine.ViewMatrix",
  "Workspace.CurrentCamera",
];

async function uploadOffsets(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const b = body.json;

  const version = typeof b.version === "string" ? b.version.trim() : "";
  if (!OFFSET_VERSION_RE.test(version)) {
    return fail(400, "bad_version", "version must look like version-<16 hex>.");
  }
  if (!b.offsets || typeof b.offsets !== "object" || Array.isArray(b.offsets)) {
    return fail(400, "bad_offsets", "offsets must be an object of key -> number.");
  }

  const keys = Object.keys(b.offsets);
  if (keys.length < OFFSET_KEY_MIN) {
    return fail(400, "too_few", `Expected at least ${OFFSET_KEY_MIN} offset keys.`);
  }
  if (keys.length > OFFSET_KEY_MAX) {
    return fail(400, "too_many", `Expected at most ${OFFSET_KEY_MAX} offset keys.`);
  }

  const clean = {};
  for (const key of keys) {
    if (!OFFSET_KEY_RE.test(key)) {
      return fail(400, "bad_key", `Bad offset key: ${key}`);
    }
    const value = b.offsets[key];
    if (typeof value !== "number" || !Number.isFinite(value) || !Number.isInteger(value) ||
        value < 0 || value > OFFSET_VALUE_MAX) {
      return fail(400, "bad_value", `Bad value for ${key}.`);
    }
    clean[key] = value;
  }

  for (const key of OFFSET_REQUIRED) {
    if (!(key in clean) || clean[key] <= 0) {
      return fail(400, "missing_required", `Missing required offset: ${key}`);
    }
  }

  const ip = request.headers.get("cf-connecting-ip") || "unknown";
  const reporter = await sha256hex("offsets:" + ip);
  const now = Date.now();

  await env.DB
    .prepare(
      "INSERT INTO struct_offsets (version, offsets, uploaded_at, uploads, reporter_hash) " +
      "VALUES (?, ?, ?, 1, ?) " +
      "ON CONFLICT(version) DO UPDATE SET " +
      "offsets = excluded.offsets, uploaded_at = excluded.uploaded_at, " +
      "uploads = struct_offsets.uploads + 1, reporter_hash = excluded.reporter_hash"
    )
    .bind(version, JSON.stringify(clean), now, reporter)
    .run();

  return json({ ok: true, version, keys: keys.length, updatedAt: now });
}

// ---------------------------------------------------------------------------
// Community FastFlag offset tables
// ---------------------------------------------------------------------------

const FLAG_KEY_RE = /^[A-Za-z][A-Za-z0-9_]{1,79}$/;
const FLAG_KEY_MIN = 100;
const FLAG_KEY_MAX = 40000;

// POST /offsets/flags/upload  { version, offsets: { Name: rva, ... } }
async function uploadFlagOffsets(request, env) {
  const body = await readJson(request);
  if (body.error) return body.error;
  const b = body.json;

  const version = typeof b.version === "string" ? b.version.trim() : "";
  if (!OFFSET_VERSION_RE.test(version)) {
    return fail(400, "bad_version", "version must look like version-<16 hex>.");
  }
  if (!b.offsets || typeof b.offsets !== "object" || Array.isArray(b.offsets)) {
    return fail(400, "bad_offsets", "offsets must be an object of name -> number.");
  }

  const keys = Object.keys(b.offsets);
  if (keys.length < FLAG_KEY_MIN) {
    return fail(400, "too_few", `Expected at least ${FLAG_KEY_MIN} flag offsets.`);
  }
  if (keys.length > FLAG_KEY_MAX) {
    return fail(400, "too_many", `Expected at most ${FLAG_KEY_MAX} flag offsets.`);
  }

  const clean = {};
  for (const key of keys) {
    if (!FLAG_KEY_RE.test(key)) {
      return fail(400, "bad_key", `Bad flag name: ${key}`);
    }
    const value = b.offsets[key];
    if (typeof value !== "number" || !Number.isFinite(value) ||
        !Number.isInteger(value) || value <= 0 || value > OFFSET_VALUE_MAX) {
      return fail(400, "bad_value", `Bad offset for ${key}.`);
    }
    clean[key] = value;
  }

  const ip = request.headers.get("cf-connecting-ip") || "unknown";
  const reporter = await sha256hex("flag-offsets:" + ip);
  const now = Date.now();

  await env.DB
    .prepare(
      "INSERT INTO flag_offsets (version, offsets, uploaded_at, uploads, reporter_hash) " +
      "VALUES (?, ?, ?, 1, ?) " +
      "ON CONFLICT(version) DO UPDATE SET " +
      "offsets = excluded.offsets, uploaded_at = excluded.uploaded_at, " +
      "uploads = flag_offsets.uploads + 1, reporter_hash = excluded.reporter_hash"
    )
    .bind(version, JSON.stringify(clean), now, reporter)
    .run();

  return json({ ok: true, version, keys: keys.length, updatedAt: now });
}

async function getFlagOffsets(env, version) {
  if (!OFFSET_VERSION_RE.test(version)) {
    return fail(400, "bad_version", "version must look like version-<16 hex>.");
  }

  const row = await env.DB
    .prepare("SELECT version, offsets, uploaded_at, uploads FROM flag_offsets WHERE version = ?")
    .bind(version)
    .first();
  if (!row) return fail(404, "not_found", "No shared flag table for this build yet.");

  let offsets;
  try {
    offsets = JSON.parse(row.offsets);
  } catch {
    return fail(500, "bad_stored", "Stored flag table is unreadable.");
  }

  return json({
    version: row.version,
    client_version: row.version,
    format: 1,
    updatedAt: row.uploaded_at,
    uploads: row.uploads,
    offsets,
  });
}

async function latestOffsets(env) {
  const row = await env.DB
    .prepare(
      "SELECT version, uploaded_at, uploads, length(offsets) AS size " +
      "FROM struct_offsets ORDER BY uploaded_at DESC LIMIT 1"
    )
    .first();
  if (!row) return json({ ok: true, latest: null });
  return json({
    ok: true,
    latest: {
      version: row.version,
      updatedAt: row.uploaded_at,
      uploads: row.uploads,
    },
  });
}

async function getStructOffsets(env, version) {
  if (!OFFSET_VERSION_RE.test(version)) {
    return fail(400, "bad_version", "version must look like version-<16 hex>.");
  }
  const row = await env.DB
    .prepare("SELECT version, offsets, uploaded_at, uploads FROM struct_offsets WHERE version = ?")
    .bind(version)
    .first();
  if (!row) return fail(404, "not_found", "No shared table for this build yet.");

  let offsets;
  try {
    offsets = JSON.parse(row.offsets);
  } catch {
    return fail(500, "bad_stored", "Stored table is unreadable.");
  }

  return json({
    version: row.version,
    format: 1,
    updatedAt: row.uploaded_at,
    uploads: row.uploads,
    offsets,
  });
}
