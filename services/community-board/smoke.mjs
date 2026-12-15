// Live smoke test for the community board Worker.
// Usage: node smoke.mjs [baseUrl] [adminKeyFile]
// It creates a throwaway user and post, checks every endpoint, then
// removes its own test post and resets its test name so the board is clean.

import { readFileSync } from "node:fs";
import { randomBytes } from "node:crypto";
import { homedir } from "node:os";
import { join } from "node:path";

const base = (process.argv[2] || "https://zox-board.zoxboard.workers.dev").replace(/\/+$/, "");
const keyFile =
  process.argv[3] ||
  join(process.env.LOCALAPPDATA || join(homedir(), "AppData", "Local"), "Zox", "community", "admin-key.txt");
const adminKey = readFileSync(keyFile, "utf8").trim();

let failures = 0;
function check(name, ok, detail = "") {
  console.log(`${ok ? "PASS" : "FAIL"}  ${name}${detail ? "  — " + detail : ""}`);
  if (!ok) failures++;
}

async function call(method, path, { body, token, admin } = {}) {
  const headers = {};
  if (body !== undefined) headers["content-type"] = "application/json";
  if (token) headers["authorization"] = "Bearer " + token;
  if (admin) headers["x-admin-key"] = adminKey;
  const res = await fetch(base + path, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  let data = null;
  try {
    data = await res.json();
  } catch {
    /* non-JSON */
  }
  return { status: res.status, data };
}

const run = randomBytes(3).toString("hex");
const username = `qa_${run}`;
let postId = null;
let token = null;
let reservedPattern = `qa${run}`;

try {
  // Health
  const health = await call("GET", "/health");
  check("health", health.status === 200 && health.data?.ok === true);

  // Reserved name is blocked
  const reserved = await call("POST", "/identities/claim", { body: { username: "zox" } });
  check("reserved name blocked", reserved.status === 403 && reserved.data?.error === "name_reserved");

  // Claim a fresh name
  const claim = await call("POST", "/identities/claim", { body: { username } });
  token = claim.data?.token;
  check("claim name", claim.status === 201 && typeof token === "string" && token.length > 20);

  // Same name again is taken
  const taken = await call("POST", "/identities/claim", { body: { username: username.toUpperCase() } });
  check("claim case-insensitive conflict", taken.status === 409 && taken.data?.error === "name_taken");

  // Bad flag name is rejected (a bare prefix with no name after it)
  const badFlags = await call("POST", "/posts", {
    token,
    body: { title: "Bad", tags: ["fps"], flags: { FFlag: "true" } },
  });
  check("flag prefix validation", badFlags.status === 400 && badFlags.data?.error === "bad_flags");

  // Two risk tags rejected
  const badTags = await call("POST", "/posts", {
    token,
    body: { title: "Bad", tags: ["illegal", "safe"], flags: { FFlagQa: "true" } },
  });
  check("one risk tag rule", badTags.status === 400 && badTags.data?.error === "bad_tags");

  // Create post
  const created = await call("POST", "/posts", {
    token,
    body: {
      title: `QA test ${run}`,
      description: "Temporary smoke-test list.",
      tags: ["fps", "ping"],
      flags: { FFlagQaSmoke: "true", DFIntQaSmoke: "60", FStringQaSmoke: "ok" },
    },
  });
  postId = created.data?.post?.id;
  check("create post", created.status === 201 && !!postId && created.data?.post?.flagCount === 3);

  // List with tag filter and search
  const list = await call("GET", `/posts?sort=latest&tags=fps,ping&q=${encodeURIComponent(`QA test ${run}`)}`);
  check(
    "list filter + search",
    list.status === 200 && list.data?.posts?.some((p) => p.id === postId) && list.data.posts[0].tags.join(",") === "fps,ping"
  );

  // Detail has flags
  const detail = await call("GET", `/posts/${postId}`, { token });
  check(
    "get post detail",
    detail.status === 200 && detail.data?.post?.flags?.FFlagQaSmoke === "true" && detail.data.post.myVote === 0
  );

  // Votes
  const up = await call("POST", `/posts/${postId}/vote`, { token, body: { value: 1 } });
  check("vote up", up.status === 200 && up.data?.score === 1 && up.data?.myVote === 1);
  const down = await call("POST", `/posts/${postId}/vote`, { token, body: { value: -1 } });
  check("vote down moves vote", down.status === 200 && down.data?.score === -1 && down.data?.upvotes === 0);
  const clear = await call("POST", `/posts/${postId}/vote`, { token, body: { value: 0 } });
  check("vote clear", clear.status === 200 && clear.data?.score === 0 && clear.data?.myVote === 0);

  // Uses count once per name
  const use1 = await call("POST", `/posts/${postId}/use`, { token });
  const use2 = await call("POST", `/posts/${postId}/use`, { token });
  check("use counted once", use1.data?.counted === true && use2.data?.counted === false && use2.data?.uses === 1);

  // Reports
  const report1 = await call("POST", `/posts/${postId}/report`, {
    token,
    body: { reason: "spam", text: "smoke test" },
  });
  const report2 = await call("POST", `/posts/${postId}/report`, {
    token,
    body: { reason: "spam", text: "smoke test" },
  });
  check("report + duplicate block", report1.status === 201 && report2.status === 409);

  // Admin auth
  const noAdmin = await call("POST", "/admin/pin", { body: { id: postId, pinned: true } });
  check("admin route needs key", noAdmin.status === 403);

  const pin = await call("POST", "/admin/pin", { admin: true, body: { id: postId, pinned: true } });
  check("admin pin", pin.status === 200 && pin.data?.pinned === true);

  const pinnedList = await call("GET", "/posts?sort=latest");
  check(
    "pinned post comes first",
    pinnedList.data?.posts?.length > 0 && pinnedList.data.posts[0].pinned === true && pinnedList.data.posts[0].id === postId
  );

  const reports = await call("GET", "/admin/reports", { admin: true });
  check("admin reports list", reports.status === 200 && reports.data?.reports?.some((r) => r.postId === postId));

  // Reserve a temp name, verify blocked, then remove it
  const reserve = await call("POST", "/admin/reserve-name", {
    admin: true,
    body: { pattern: reservedPattern, kind: "exact" },
  });
  const blocked = await call("POST", "/identities/claim", { body: { username: reservedPattern } });
  const unreserve = await call("POST", "/admin/reserve-name", {
    admin: true,
    body: { pattern: reservedPattern, kind: "exact", remove: true },
  });
  check("reserve name blocks claim", reserve.status === 200 && blocked.status === 403 && unreserve.status === 200);

  // Edit keeps votes
  await call("POST", `/posts/${postId}/vote`, { token, body: { value: 1 } });
  const edit = await call("PATCH", `/posts/${postId}`, {
    token,
    body: { title: `QA test ${run} (edited)`, tags: ["funny"] },
  });
  check("edit keeps votes", edit.status === 200 && edit.data?.post?.score === 1 && edit.data?.post?.version === 2);

  // Reset the name, then the old token must fail and the name is free again
  const reset = await call("POST", "/admin/reset-name", { admin: true, body: { username } });
  const oldToken = await call("POST", "/posts", {
    token,
    body: { title: "Should fail", tags: ["fps"], flags: { FFlagQa: "true" } },
  });
  check("reset kills old token", reset.status === 200 && oldToken.status === 401);

  const reclaim = await call("POST", "/identities/claim", { body: { username } });
  check("reset name can be claimed again", reclaim.status === 201 && !!reclaim.data?.token);
  token = reclaim.data?.token;

  // New token cannot edit the old owner's post
  const editByNew = await call("PATCH", `/posts/${postId}`, { token, body: { title: "Not mine" } });
  check("new owner cannot edit old post", editByNew.status === 403);
} finally {
  // Cleanup: remove the test post and reset the test name.
  if (postId) await call("POST", "/admin/status", { admin: true, body: { id: postId, status: "removed" } });
  const afterRemove = postId ? await call("GET", `/posts/${postId}`) : null;
  if (afterRemove) check("removed post hidden", afterRemove.status === 404);
  await call("POST", "/admin/reset-name", { admin: true, body: { username } });
  await call("POST", "/admin/reserve-name", {
    admin: true,
    body: { pattern: reservedPattern, kind: "exact", remove: true },
  });
  console.log(failures === 0 ? "\nALL PASS" : `\n${failures} FAILED`);
  process.exit(failures === 0 ? 0 : 1);
}
