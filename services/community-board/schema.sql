-- Zox Community Board schema (D1 / SQLite).
-- Rules live in docs/community-board.md.

PRAGMA foreign_keys = ON;

-- One row per claimed username. name_key = trimmed lowercase username.
CREATE TABLE IF NOT EXISTS names (
  name_key TEXT PRIMARY KEY,
  display TEXT NOT NULL,
  token_hash TEXT,
  is_owner INTEGER NOT NULL DEFAULT 0,
  ip_hash TEXT,
  created_at INTEGER NOT NULL,
  last_post_at INTEGER
);

-- Owner-managed reserved names. System names live in the Worker code and
-- can never be un-reserved.
CREATE TABLE IF NOT EXISTS reserved (
  pattern TEXT PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('exact', 'prefix')),
  created_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS posts (
  id TEXT PRIMARY KEY,
  title TEXT NOT NULL,
  description TEXT NOT NULL DEFAULT '',
  author_key TEXT NOT NULL,
  -- token hash of the identity that created the post; binds edit/delete
  -- rights to that identity even after a name reset and re-claim.
  author_hash TEXT NOT NULL DEFAULT '',
  flags TEXT NOT NULL,
  flag_count INTEGER NOT NULL,
  version INTEGER NOT NULL DEFAULT 1,
  created_at INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  pinned INTEGER NOT NULL DEFAULT 0,
  status TEXT NOT NULL DEFAULT 'live' CHECK (status IN ('live', 'hidden', 'removed')),
  upvotes INTEGER NOT NULL DEFAULT 0,
  downvotes INTEGER NOT NULL DEFAULT 0,
  uses INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_posts_status_sort
  ON posts (status, pinned DESC, updated_at DESC);

CREATE TABLE IF NOT EXISTS post_tags (
  post_id TEXT NOT NULL,
  tag TEXT NOT NULL,
  PRIMARY KEY (post_id, tag)
);

CREATE INDEX IF NOT EXISTS idx_post_tags_tag ON post_tags (tag);

-- One vote per name per post. Value is +1 or -1.
CREATE TABLE IF NOT EXISTS votes (
  post_id TEXT NOT NULL,
  name_key TEXT NOT NULL,
  value INTEGER NOT NULL CHECK (value IN (-1, 1)),
  created_at INTEGER NOT NULL,
  PRIMARY KEY (post_id, name_key)
);

-- One use per name per post. Total uses = COUNT(*) for the post.
CREATE TABLE IF NOT EXISTS post_uses (
  post_id TEXT NOT NULL,
  name_key TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  PRIMARY KEY (post_id, name_key)
);

CREATE TABLE IF NOT EXISTS reports (
  id TEXT PRIMARY KEY,
  post_id TEXT NOT NULL,
  reporter_key TEXT NOT NULL,
  reason TEXT NOT NULL,
  text TEXT NOT NULL DEFAULT '',
  status TEXT NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'closed')),
  created_at INTEGER NOT NULL
);

-- One open report per name per post.
CREATE UNIQUE INDEX IF NOT EXISTS idx_reports_open_unique
  ON reports (post_id, reporter_key) WHERE status = 'open';

CREATE TABLE IF NOT EXISTS admin_log (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  action TEXT NOT NULL,
  detail TEXT NOT NULL DEFAULT '',
  created_at INTEGER NOT NULL
);

-- Owner-picked reserved names (docs/community-board.md section 5a).
INSERT OR IGNORE INTO reserved (pattern, kind, created_at) VALUES
  ('zox', 'exact', 0),
  ('egirl', 'exact', 0),
  ('poop', 'exact', 0),
  ('vamp', 'exact', 0),
  ('ball', 'exact', 0),
  ('meow', 'exact', 0),
  ('cat', 'exact', 0),
  ('kitty', 'exact', 0),
  ('push', 'exact', 0),
  ('k1', 'exact', 0),
  ('void', 'exact', 0),
  ('ghost', 'exact', 0),
  ('neon', 'exact', 0),
  ('shadow', 'exact', 0),
  ('frost', 'exact', 0);

-- Community-shared struct offset tables, one row per Roblox build.
-- Written by POST /offsets/upload (any Zox user's local dump) and read back
-- by GET /offsets/struct/<version> (the app's offset fetcher).
CREATE TABLE IF NOT EXISTS struct_offsets (
  version TEXT PRIMARY KEY,
  offsets TEXT NOT NULL,
  uploaded_at INTEGER NOT NULL,
  uploads INTEGER NOT NULL DEFAULT 1,
  reporter_hash TEXT NOT NULL DEFAULT ''
);

-- Community-shared FastFlag offset tables, one row per Roblox build. Written
-- by POST /offsets/flags/upload (any Zox user's local flag dump) so everyone
-- else on the same build gets the table without dumping. Read back by
-- GET /offsets/flags/<version> (first source the app's offset fetcher tries).
CREATE TABLE IF NOT EXISTS flag_offsets (
  version TEXT PRIMARY KEY,
  offsets TEXT NOT NULL,
  uploaded_at INTEGER NOT NULL,
  uploads INTEGER NOT NULL DEFAULT 1,
  reporter_hash TEXT NOT NULL DEFAULT ''
);
