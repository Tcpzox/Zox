# Zox Community Board — design

Status: draft, 2026-12-15.
Scope: what a shared flag list is, how people post, browse, vote and apply it.
Hosting comes next (see section 10). This file is the contract for both.

## 1. What it is

A board of **flag lists** that people share with each other.
One post = one title + one username + tags + a list of flags.
Anyone can browse the board and apply a post to their own list with
**Replace** or **Merge**.

No accounts. No passwords. No email. A person picks a free username the
first time they post (section 5).

## 2. One post (data model)

The post file uses the same flag shape as a preset file
(`{"FFlagFoo": "true"}`), so `PresetStore` and `FlagsImporter` can read the
flags with no new parser.

```json
{
  "schema": 1,
  "id": "k7m2x9",
  "title": "Low ping pack",
  "description": "Cuts network wait, keeps FPS stable.",
  "author": "milo",
  "tags": ["ping", "fps"],
  "flags": { "FFlagFoo": "true", "DFIntBar": "60" },
  "createdAt": "2026-12-15T10:00:00Z",
  "updatedAt": "2026-12-15T10:00:00Z",
  "version": 1
}
```

Server-only fields (not sent by the poster):

| Field | Meaning |
|---|---|
| `id` | Server makes it. Short, lowercase. Never reused. |
| `pinned` | True only when the owner pins it (section 6). |
| `status` | `live`, `hidden`, `removed`. Only `live` is shown. |
| `uses` | How many times the list was applied. |
| `score` | Upvotes minus downvotes. |
| `upvotes` / `downvotes` | Raw counts. |
| `flagCount` | Number of flags, computed on save. |

Limits:

- `title`: 1–48 characters.
- `description`: 0–200 characters.
- `flags`: no count limit in the app. The server keeps one large safety cap (5 MB per post, 20,000 flags) only to stop an upload from filling storage.
- Every flag name must start with a real Roblox prefix (`FFlag`, `DFFlag`,
  `FInt`, `DFInt`, `FString`, `DFString`, …). When a person posts a bare name
  (for example `RenderTextureTotalBudgetCount`), the app adds the prefix from
  the flag type or value (`FFlag` bool, `FInt` int, `FFloat` float, `FString`
  text) before sending. The server does the same for older app builds, so a
  poster never has to know a prefix. A name that is only a prefix (`FFlag`)
  is still rejected.
- Duplicate names are rejected, not merged.
- Bad posts are rejected with a clear reason, never silently trimmed.

## 3. Tags

The tag set is **fixed**. People pick from the list. People do not type tags.
This keeps filter chips stable and stops tag spam.

| id | Label | Group | Meaning |
|---|---|---|---|
| `illegal` | Illegal | Risk | Flags that break Roblox rules. Use at your own risk. |
| `safe` | Safe | Risk | On the Roblox allowlist. |
| `fps` | FPS | Goal | Helps frame rate. |
| `ping` | Ping | Goal | Helps network latency. |
| `random` | Random | Goal | Mixed changes with no single goal. |
| `funny` | Funny | Goal | Joke or meme lists. |
| `nice` | Nice | Goal | Clean look, small polish. |

Rules:

- Every post needs 1–4 tags.
- A post can have at most one risk tag: `illegal` or `safe`, never both.
- Unknown tag ids are rejected.
- Every tag is open to every poster. No tag needs review first.
- Every live post is free to use by anyone. No login or permission is needed to Replace or Merge it.
- `illegal` shows as a red badge on the card and adds one extra
  "This list is marked Illegal. Apply anyway?" confirm on Replace/Merge.

The labels are easy to rename later. The ids never change once used.

## 4. Browse: sort, filter, search

Sort options (exactly the three requested, plus pins):

1. **Latest** — newest `updatedAt` first.
2. **Most used** — highest `uses` first.
3. **Random** — server shuffles the order. The app keeps one shuffled order
   for the session, so scrolling or refreshing does not jump the list.

Rules for all sorts:

- **Pinned posts always come first**, then the chosen sort.
- `hidden` and `removed` posts never show.
- New posts start with 0 uses, so "Most used" needs ties broken by
  `updatedAt`.

Filter and search:

- Tag chips row. `All` is the default. More than one chip selected means
  **all** selected tags must be on the post.
- Text search matches title, author, and flag name.
- `My posts` toggle shows only posts from the saved username.

## 5. Username (no account)

- A username is 3–20 characters: ASCII letters, digits, `_`, `-`.
  Nothing else is allowed, so two names can never look alike by a trick
  character (no unicode look-alikes, no spaces).
- Names are stored trimmed and compared case-insensitively:
  `Milo` and `milo` are the same name. The display keeps the case the
  person chose.
- **First claim wins.** When a person posts with a free name, the server
  binds the name to a new **identity token** (32 random bytes).
- The app saves the token at `%LOCALAPPDATA%\Zox\community\identity.json`.
  It never leaves the machine except in write requests.
- Writes need the token: post, edit own post, delete own post, vote, report.
  Reading the board needs nothing.
- The token is sent as `Authorization: Bearer <token>`. The server stores
  only a hash of it and never sends a token back.
- A person can pick a second free name later. Each name is its own identity
  with its own token.
- **Lost device = the name stays locked.** The owner can release the name
  with the admin key (section 5b). No self-service recovery in v1.
- Votes are one per identity per post. Vote values are `+1`, `-1`, or none.
  Pressing the same arrow again removes the vote. Changing sides moves it.

### 5a. Reserved names

- A reserved name can never be claimed by a normal poster.
- Two lists: a built-in list, and a list the owner edits with the admin key
  (`POST /admin/reserve-name`). The owner can add single names, a prefix
  rule such as `zox_*`, and can remove a name from the list.
- Built-in reserved list (owner-picked, not many): `zox`, `egirl`,
  `poop`, `vamp`, `ball`, `meow`, `cat`, `kitty`, `push`, `k1`.
- A few cool starter names, easy to remove or replace: `void`, `ghost`,
  `neon`, `shadow`, `frost`.
- System names stay blocked always and cannot be un-reserved: `admin`,
  `owner`, `mod`, `moderator`, `staff`, `official`, `support`, `system`,
  `zoxteam`.
- Reserved is checked against the normalized name, so `Admin` or
  ` aDmin ` is also blocked.
- The owner can claim a reserved name for themself with the admin key
  (for example `zox` or `zoxteam`). Those posts show a small owner badge.

### 5b. Reset a username (owner only)

- Only the admin key can reset a claimed name. There is no self-service
  reset. A person who lost their device asks the owner.
- A reset clears the name's token binding. The name becomes free to claim
  again, and the old token can no longer write as that name.
- Posts already made under that name stay on the board. Their author text
  stays the same. The old token cannot edit or delete them any more.
- The next person to claim the name gets a fresh token.
- A reset is logged (name, time). The owner can see the log in the admin
  view.

### 5c. Claim abuse and glitches

The code is public on GitHub. That is fine: safety comes from the server
checking every call, not from hiding the rules.

- **Two people claim the same name at the same moment.** The server does
  one atomic insert keyed by the normalized name (a unique key or a
  conditional insert). Exactly one wins. The other gets "name taken".
- **Impersonation.** No token, no write. A post's author is always the
  identity that owns the token. A request cannot set `author` to another
  name.
- **Edited requests.** The server validates everything itself: length,
  allowed characters, tag ids, flag names, body size. The app's checks
  are only a fast early answer.
- **Name squatting (no accounts means no proof of person).** People can
  claim several names. Limits: at most 3 claims per IP per hour, at most
  10 posts per identity per day. The owner can release an unused or
  abusive name with the admin key (reset, section 5b). A name with no posts
  for 180 days can be reset by the owner on request (owner tool, never
  automatic in v1).
- **Count inflation.** `uses` counts one per identity per post, so one
  person cannot pump it by clicking Replace again. Votes are one per
  identity per post. The server keeps the counts; the app only sends the
  action.
- **Secrets stay on the server.** The admin key and the identity token
  hashes live only in the server data store. GitHub holds public data
  only. GitHub Pages is static and cannot be the write backend.

## 6. Pin

- Only the owner can pin and unpin. The admin key is never inside the
  shipped exe. The owner types it in Settings (or sets `ZOX_ADMIN_KEY`).
  Without it the pin button is hidden, and the server rejects the call.
- A pin is a server field. Posters cannot set or send `pinned`.
- Pinned posts show a pin mark and sort first in every sort mode.
- There is no pin limit in the code. The owner keeps it small.

## 7. Moderation

- **Report** on any post: reason (spam, stolen list, broken flags, bad
  content, other) plus optional text. One open report per identity per post.
- Owner tools, behind the admin key: pin/unpin, hide, remove, restore,
  view reports, reset a username (section 5b), edit the reserved-name list
  and prefix rules, claim a reserved name.
- A poster can edit or delete their own post with their token.
  An edit bumps `version` and `updatedAt`; votes stay.
- `illegal` is a warning label, not a ban. The owner can remove a post
  that abuses it.

## 8. Apply: Replace and Merge

Both actions live on the post card. The app downloads the post's flag file
once, then works fully offline.

- **Replace** — asks first: "Replace your N flags with this list (M flags)?"
  Then the user's list becomes exactly the post's flags.
- **Merge** — uses the existing `FlagStore.MergeConflicts` flow and the
  same Overwrite / Keep existing / Cancel prompt as preset merge.
  New flags are always added. Conflicts are asked one time for the batch.
- Both actions show a result line: added, overwritten, kept.
- After a successful apply, offer **Save as preset** with the post title
  as the default name (through `PresetStore.IsValidName`).
- `uses` goes up by 1 when the user confirms Replace or Merge, once per
  identity per post (section 5c). The app sends one use ping per apply.
  A failed ping never blocks the apply.
- `used` is one per identity per post. A later Replace or Merge by the
  same identity still works but does not add to `uses`.
- Before applying, the app runs the same checks as the server: parse with
  `FlagsImporter` and non-empty. The `illegal` tag adds the extra confirm.

## 9. In-app screen

A new sidebar page **Community** (between Presets and Tweaks, icon
`PeopleTeam24`). It follows the Precision Dark tokens and existing card
style. No new colors.

```
[ Search...            ] [ Latest v ] [ All | Illegal | Safe | FPS | Ping | Random | Funny | Nice ]  [ My posts ] [ Post a list ]
┌───────────────────────────────────────────────────────────────────────────────┐
│  Low ping pack                         ★ pinned        ▲ 12   ▼ 1   used 340  │
│  by milo   [ping] [fps]   24 flags                                            │
│  Cuts network wait, keeps FPS stable.                                         │
│  [ Replace ] [ Merge ]                                    [ Report ]          │
└───────────────────────────────────────────────────────────────────────────────┘
```

- **Post a list** opens a dialog: username (prefilled from saved identity,
  or pick a free one), title, description, tags (chips, max 4, one risk
  tag), and the flag source: current list, a preset, or paste/import from
  file. Needs `illegal` confirm if that tag is picked.
- Card actions: Replace, Merge, vote up/down, Report, and Pin (only with
  admin key), Edit/Delete (only on your own posts).
- Empty, loading, offline and error states say what happened in the
  status line. The board caches the last good list in
  `cache/community.json` and shows it when offline with a "cached" note.
- All confirmations use `ConfirmDialog` (`Ask` / `AskOverride` / `Danger`).

## 10. Backend (next step)

The backend must support: claim a username, post, edit, delete own post,
list with sort/filter/search, vote, count uses, report, admin pin/hide/
remove/release, and rate limits. It must keep identity tokens and the
admin key out of the public data.

Candidate shapes to pick from next:

1. **A small hosted API** (for example Cloudflare Workers + D1, or
   Supabase) with one JSON API. Handles votes, tokens and rate limits
   cleanly. Read data can be snapshotted to GitHub raw for the same
   offline/CDN path the offset sources use.
2. **GitHub-only**: a repo with JSON files and Actions. Cheap, but it
   cannot keep secrets, count votes or rate limit without a relay.

API outline (draft, same for either shape):

| Method and path | Who | Does |
|---|---|---|
| `POST /identities/claim` | anyone | Claim a free username. Returns the token once. |
| `GET /posts?sort=latest\|uses\|random&tags=a,b&q=&mine=` | anyone | List live posts, pinned first. |
| `GET /posts/{id}` | anyone | One post with its flags. |
| `POST /posts` | token | Create a post after validation. |
| `PATCH /posts/{id}` | owner token | Edit title, description, tags or flags. |
| `DELETE /posts/{id}` | owner token | Remove own post. |
| `POST /posts/{id}/vote` | token | Set `+1`, `-1` or clear the vote. |
| `POST /posts/{id}/use` | token | Add 1 to `uses`. |
| `POST /posts/{id}/report` | token | Send a report. |
| `POST /admin/pin` | admin key | Pin or unpin a post. |
| `POST /admin/status` | admin key | Hide, remove or restore a post. |
| `GET /admin/reports` | admin key | Report queue. |
| `POST /admin/reset-name` | admin key | Reset a claimed username: free it and kill its old token. |
| `POST /admin/reserve-name` | admin key | Add or remove a reserved name or prefix rule. |
| `POST /admin/claim-reserved` | admin key | Give the owner a token for a reserved name. |

Rate limits (draft): 3 name claims per IP per hour, 10 new posts per
identity per day, 60 requests per minute per client, one vote per
identity per post, one use per identity per post, one open report per
identity per post.

## 11. Decisions recorded (2026-12-15)

1. `Illegal` is open to every poster. No review before posting.
2. `Safe` means on the Roblox allowlist.
3. Votes are kept when a post is edited.
4. No flag count limit in the app. The server keeps one large safety cap
   (5 MB, 20,000 flags) to protect storage.
5. Every live post is free for anyone to use. No permission needed.

Still open: none. See section 12 for the chosen backend (Cloudflare Workers + D1).

## 12. Backend: Cloudflare Workers + D1

Chosen 2026-12-15. The owner has no host yet, and this one needs no server
to manage.

### 12a. What it is

- **One Worker** (small JavaScript program) serves the JSON API over
  HTTPS at `https://zox-board.<name>.workers.dev`.
- **One D1 database** (SQLite) holds names, posts, votes, uses, reports
  and the reserved-name list.
- **Code lives in the public repo** at `services/community-board/`:
  `src/worker.js`, `schema.sql`, `wrangler.toml`, `smoke.mjs`. Public code is fine:
  the secrets are not in the repo.
- **Two secrets** are set with `wrangler secret put`, never committed:
  `ADMIN_KEY` (the owner's admin key) and nothing else. Identity tokens
  are random values stored only as hashes in the database.

### 12b. Free plan limits (checked 2026-12-15)

| Limit | Free plan | Enough? |
|---|---|---|
| Worker requests | 100,000 per day | Yes, for a small board. |
| Worker CPU time | 10 ms per request | Yes. Waiting on D1 does not count as CPU time. |
| D1 rows read | 5 million per day | Yes. |
| D1 rows written | 100,000 per day | Yes. |
| D1 storage | 5 GB total, 500 MB per database | Yes for normal use. See note below. |
| Cost | $0 | Paid plan starts at $5/month if the board grows. |

Note on the 500 MB database cap: the app has no flag limit, and the server
cap is 5 MB per post. A few hundred huge posts could reach 500 MB. The
owner can see database size in the Cloudflare dashboard. If it gets close,
we lower the per-post cap or move flag bodies to R2 (object storage).

### 12c. Tables

| Table | Key | Columns |
|---|---|---|
| `names` | `name_key` TEXT PK | `display`, `token_hash`, `is_owner`, `ip_hash`, `created_at`, `last_post_at` |
| `reserved` | `pattern` TEXT PK | `kind` (`exact` or `prefix`), `created_at` |
| `posts` | `id` TEXT PK | `title`, `description`, `author_key`, `author_hash` (creator's token hash), `flags` TEXT (JSON), `flag_count`, `version`, `created_at`, `updated_at`, `pinned`, `status`, `upvotes`, `downvotes`, `uses` |
| `post_tags` | (`post_id`, `tag`) PK | `post_id`, `tag` |
| `votes` | (`post_id`, `name_key`) PK | `value` (`+1` or `-1`) |
| `post_uses` | (`post_id`, `name_key`) PK | `created_at` |
| `reports` | `id` TEXT PK | `post_id`, `reporter_key`, `reason`, `text`, `status`, `created_at` |
| `admin_log` | `id` INTEGER PK | `action`, `detail`, `created_at` |

`name_key` is the normalized username (trimmed, lowercase ASCII).
`display` keeps the case the person chose.

`upvotes`, `downvotes` and `uses` are counters kept on the post row, in
the same database write as the vote or use row. This makes the list query
cheap. The vote and use rows are the source of truth; the counters can be
rebuilt from them.

### 12d. How the security rules are enforced

- **Claim:** one statement:
  `INSERT INTO names (name_key, display, token_hash, ...) VALUES (...)
  ON CONFLICT DO NOTHING`. If it inserts 1 row, this caller owns the
  name and gets the token once. If it inserts 0 rows, the name is taken
  (409). Two people at the same moment cannot both win.
- **Token check:** every write hashes the Bearer token with SHA-256 and
  looks up the `names` row by `token_hash`. No row = 401. The author is
  always that row's `name_key`; the request body cannot set the author.
- **Admin key check:** compared with the `ADMIN_KEY` secret in a
  constant-time compare. No key, no admin route.
- **Reserved names:** checked against the built-in list, then the
  `reserved` table (exact match, then prefix rules). A normal claim that
  hits the list gets 403 "name reserved".
- **Reset (owner only):** `POST /admin/reset-name` sets `token_hash = NULL`
  and writes an `admin_log` row. The name is free again and the old token
  no longer matches any row. Posts are not touched.
- **Own posts:** edit and delete require the caller's token hash = the
  post's `author_hash`. This binds a post to the identity that made it, so
  a person who re-claims a reset name cannot edit the old owner's posts.
- **Votes and uses:** `INSERT ... ON CONFLICT DO UPDATE` on the primary
  key, and the counter is updated in the same batch. One row per name per
  post, as the rules say.
- **Validation:** the Worker re-checks length, character set, tag ids,
  flag prefixes, duplicate names and body size before any write.
- **Rate limits:** counted by SQL query. Claims per IP per hour (kind of
  hash of the request IP), posts per name per day. Over the limit = 429.
- **No CORS and no HTML output:** the API answers the desktop app only.
  This avoids browser abuse of the endpoints.

### 12e. Queries

- List: `SELECT p.*, ... FROM posts p WHERE status = 'live'` plus one
  `post_tags` lookup per selected tag (all tags must match), plus text
  search. Order:
  - latest: `ORDER BY pinned DESC, updated_at DESC`
  - uses: `ORDER BY pinned DESC, uses DESC, updated_at DESC`
  - random: `ORDER BY pinned DESC, RANDOM()` (the app keeps the order for
    the session, so it does not reshuffle on every redraw)
- One post: by `id`, only when `status = 'live'` (owner routes can see
  hidden and removed).

### 12f. App side

- Base URL is one setting in the app (defaults to
  `https://zox-board.zoxboard.workers.dev`).
- Admin key goes in Settings, saved locally. The Community page shows
  Pin, Hide, Remove, Reports, Reserve names and Reset user only when the
  key is set and the server accepts it.
- Identity token lives in `%LOCALAPPDATA%\Zox\community\identity.json`.
- Last good list is cached in `cache/community.json` for offline view.

### 12g. Deploy steps (owner, once)

1. Make a free Cloudflare account.
2. Install Node.js and Wrangler (`npm install -g wrangler`).
3. `wrangler login`.
4. `wrangler d1 create zox-board-db`, copy the id into `wrangler.toml`.
5. `wrangler d1 execute zox-board-db --file schema.sql --remote`.
6. `wrangler secret put ADMIN_KEY` (type your admin key).
7. `wrangler deploy`. The command prints the Worker URL; put it in the
   app as the board URL.

These steps need the owner's Cloudflare login, so they happen on the
owner's machine. The code and schema can be written and reviewed before
that.
