# Cloudflare setup guide (owner)

One-time setup for the community board backend (Workers + D1).
Everything below is free. No payment card is needed.

## 1. Make the Cloudflare account

1. Open <https://dash.cloudflare.com/sign-up> in a browser.
2. Type your email and a password. Click **Create account**.
3. Open your email inbox. Click the verification link.
4. When Cloudflare asks you to pick a plan, choose **Free**.
5. If it asks you to add a domain, skip it. The Worker gets a free
   `https://zox-board.<your-name>.workers.dev` address.

Done when: you see the Cloudflare dashboard in the browser.

## 2. Log this computer in to Cloudflare

Wrangler is installed on this computer.

1. In this project folder, open a terminal.
2. Run:

   ```
   wrangler login
   ```

3. A browser tab opens. Click **Allow**.
4. The terminal prints `Successfully logged in.`
5. Check the account:

   ```
   wrangler whoami
   ```

   It prints your email and account id.

If the browser tab does not open, copy the link printed in the terminal
into a browser by hand.

Done when: `wrangler whoami` shows your account.

## 2b. Register a workers.dev address (one click)

Cloudflare needs one account-wide address for Workers before the first
deploy. Open:

Open the Cloudflare dashboard, go to **Workers & Pages** and open the
workers.dev onboarding link shown there.

Pick a subdomain (letters, digits, hyphens — for example `yourname`). Save.
The board URL will then be `https://zox-board.<subdomain>.workers.dev`.

## 3. Database, secret, deploy

These steps run after the Worker code and `schema.sql` exist in
`services/community-board/`. The agent drives them with you. For
reference:

```
cd services/community-board
npm install
wrangler d1 create zox-board-db
# copy the printed database_id into wrangler.toml
wrangler d1 execute zox-board-db --file schema.sql --remote
wrangler secret put ADMIN_KEY
wrangler deploy
```

- `wrangler d1 create` makes the free SQLite database.
- `schema.sql` makes the tables.
- `wrangler secret put ADMIN_KEY` asks you to type the admin key. It is
  stored on Cloudflare and never in the repo. Use a long random value
  (at least 32 characters). Keep a copy in your password manager.
- `wrangler deploy` uploads the Worker and prints its URL. Put that URL
  in the Zox app as the board URL.

Status 2026-12-15: **live and tested.**

- Account made, Wrangler logged in (workers.dev address `zoxboard`).
- Database `zox-board-db` created (APAC, id
  `16f68b7a-b3f1-4d74-b73e-68ef8b3d4ca4`), schema applied (8 tables,
  15 reserved names, `posts.author_hash` for post ownership).
- `ADMIN_KEY` secret set; copy saved at
  `%LOCALAPPDATA%\Zox\community\admin-key.txt`.
- Worker deployed: **https://zox-board.zoxboard.workers.dev**
  (the earlier personal-name subdomain was deleted and replaced on
  2026-12-15).
- Live smoke test (`node smoke.mjs` in `services/community-board/`) —
  all 24 checks pass: health, reserved names, claim, case conflict,
  validation, create, list filter, detail, votes, uses, reports, admin
auth, pin, reports list, reserve, edit keeps votes, reset kills old
token, re-claim, new owner cannot edit old post, removed post hidden.
- Test rows removed afterwards: posts 0, names 0, reserved 15.

Step 2b is no longer needed (Wrangler registered the address itself).

## 4. Check the Worker

After deploy, the terminal prints a URL like
`https://zox-board.<your-name>.workers.dev`. Test it:

```
curl https://zox-board.<your-name>.workers.dev/
```

A healthy Worker answers with a small JSON health message.

## Limits to remember (free plan)

- 100,000 Worker requests per day.
- 5 million database rows read per day; 100,000 rows written per day.
- 5 GB storage, 500 MB per database.
- If the board grows past these, the paid plan starts at $5 per month.

## What you do now

1. Section 1 (make the account).
2. Section 2 (`wrangler login` and `wrangler whoami`).

Then tell the agent, and the Worker code, schema and deploy come next.
