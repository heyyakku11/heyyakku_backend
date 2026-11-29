# Yakku Backend

ASP.NET Core API for Hey Yakku. Users prove ownership of their mobile number with a 6-digit OTP sent by SMS. A user row is created only after verification succeeds. Until then, Redis holds a short-lived challenge — not a user.

Postgres stores users, profiles, sessions, guests, polls, votes, and system logs. Redis (any provider via `REDIS_URL`) stores OTP challenges, coordination state, and a short-TTL GET response cache for hot catalogs (see [`docs/response-cache.md`](docs/response-cache.md)).

## Stack

- .NET 10 / ASP.NET Core
- PostgreSQL (EF Core + Npgsql)
- Redis over TCP (`REDIS_URL`; local, Upstash, Redis Cloud, etc.)
- JWT access tokens (15 minutes) + refresh sessions (30 days); Development uses 5 minutes / 7 days via `appsettings.Development.json`
- FluentValidation, Swagger (Swashbuckle)

## Layout

| Project | Role |
|---|---|
| `src/Yakku.API` | HTTP controllers, middleware, Swagger, guest cookie |
| `src/Yakku.Application` | Auth, polls, votes, users, validators, DTOs |
| `src/Yakku.Domain` | Entities and enums |
| `src/Yakku.Infrastructure` | Postgres, Redis, email |

Auth internals (Redis key shape, challenge JSON) are in [`docs/INTRO.md`](docs/INTRO.md). OTP TTL in code is **5 minutes**.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- PostgreSQL (local or hosted)
- A Redis instance reachable via `REDIS_URL`
- EF Core tools: `dotnet tool install --global dotnet-ef`

## Setup

```powershell
Copy-Item .env.example .env
```

Fill in `.env`. Never commit that file; `.env.example` is the template that stays in git.

| Variable | Required | Purpose |
|---|---|---|
| `DB_CONNECTION_STRING` | Yes | Postgres connection string |
| `DB_AUTO_MIGRATE` | No | Pending EF migrations are applied at startup so the schema always matches the code; the app will not start if one fails. Set `false` to run `dotnet ef database update` yourself. |
| `REDIS_URL` | Yes | Redis connection URL (`redis://`, `rediss://`, or StackExchange form). Provider-agnostic. |
| `JWT_SECRET` | Yes | Access-token signing key (at least 32 characters) |
| `MSG91_AUTH_KEY`, `MSG91_FLOW_ID` | Yes when `Msg91:Enabled` is true (Staging/Production) | OTP SMS delivery; see [MSG91 configuration](#msg91-configuration). `MSG91_SENDER_ID` is optional. Enablement is set in appsettings, not `.env`. |
| `Otp__ReviewAccount__Enabled`, `Otp__ReviewAccount__PhoneNumber`, `Otp__ReviewAccount__Code` | No | Optional review (test) account for app-store reviewers; see [Review account](#review-account-fixed-otp). Off unless `Enabled` is `true`. |
| `ADMIN_*`, `TRUSTED_PROXY_HOPS` | No | Admin cookie-session, CSRF and login-throttle settings with secure defaults; see [docs/admin-auth.md](docs/admin-auth.md). |
| `CORS_ORIGINS` | No | Comma-separated browser origins allowed to send credentials (`yakku_guest` cookie). Leave empty when the API and web app share the same origin. |
| `AWS_ENDPOINT_URL_S3` | Yes | Neon Object Storage S3 endpoint (path-style) |
| `AWS_REGION` | Yes | Storage region |
| `AWS_ACCESS_KEY_ID` | Yes | Storage access key |
| `AWS_SECRET_ACCESS_KEY` | Yes | Storage secret key |
| `POLL_MEDIA_IMAGE_BUCKET` | No | Image bucket (default `images`) |
| `POLL_MEDIA_VIDEO_BUCKET` | No | Video bucket (default `videos`) |
| `POLL_MEDIA_AUDIO_BUCKET` | No | Audio bucket (default `audio`) |
| `PORT` | No | Listen port. Used by the host (Docker / PaaS). Local launch settings use 5012 / 7086. |

Optional media policy knobs (defaults in parentheses): `POLL_MEDIA_IMAGE_MAX_BYTES` (10 MiB), `POLL_MEDIA_AUDIO_MAX_BYTES` (20 MiB), `POLL_MEDIA_VIDEO_MAX_BYTES` (100 MiB), `POLL_MEDIA_VIDEO_MAX_DURATION_SECONDS` (60), `POLL_MEDIA_AUDIO_MAX_DURATION_SECONDS` (120), pending/concurrent/storage quotas, upload/download URL TTLs, session TTL, cleanup interval. See [`.env.example`](.env.example).

Apply migrations:

```powershell
dotnet ef database update --project src/Yakku.Infrastructure --startup-project src/Yakku.API
```

## Run

```powershell
dotnet restore
dotnet run --project src/Yakku.API
```

Local URLs: `http://localhost:5012` and `https://localhost:7086`. In Development, Swagger UI is at `/swagger`.

HTTP samples: [`src/Yakku.API/Yakku.API.http`](src/Yakku.API/Yakku.API.http).

## Docker

```powershell
docker build -t yakku-api .
docker run --env-file .env -p 8080:8080 yakku-api
```

The image listens on `8080`. Pass the same env vars as `.env`.

## Auth

OTPs are delivered by SMS through the [MSG91 Flow API](https://control.msg91.com/api/v5/flow) (Indian mobile numbers, `+91` and ten digits).

1. `POST /api/v1/auth/send` with `{ "phoneNumber": "+919876543210" }`. Missing user → registration challenge; existing user → login challenge.
2. The backend generates a 6-digit OTP (`RandomNumberGenerator`) and, in **one atomic Redis step** (Lua), checks the resend cooldown and the per-number send limit and stores the challenge at `auth:otp:{phone}` with the OTP validity as its TTL. Only a SHA-256 hash of the OTP is stored.
3. It then calls MSG91 (`Msg91SmsService`). The request succeeds only if MSG91 answers 2xx **and** `"type":"success"`. If MSG91 does not accept it, the stored OTP is invalidated (compare-and-delete by challenge id, so a newer OTP is never removed), the send allowance is given back, and the client gets `503 SERVICE_UNAVAILABLE` with no provider details.
4. `POST /api/v1/auth/verify` with `{ "phoneNumber": "...", "otp": "483921" }`. Compare, attempt counting and consumption are one atomic Redis step: a correct OTP works exactly once, and parallel guesses all count. Success on registration inserts `users` (which holds the anonymous name) + `user_permissions`; success on login updates `LastLoginAt`. Response includes access and refresh tokens.
5. Limits: 60 s resend cooldown (`OTP_RESEND_COOLDOWN`), 5 OTPs per number per 10 minutes (`RATE_LIMITED`, 429), 5 wrong guesses per OTP (`OTP_ATTEMPTS_EXCEEDED`), and per-client-address rate limits on both endpoints (429).

If the code is never verified, the Redis key expires. No unverified user is left in Postgres. The API never returns the OTP, and the OTP, the MSG91 AuthKey and full phone numbers are never logged.

### MSG91 configuration

Credentials come from environment variables (the Render dashboard in production; a git-ignored `.env` locally). **Enablement is appsettings-only** (`Msg91:Enabled`): `false` in Development, `true` in Staging and Production. Do not set `MSG91_ENABLED` in `.env`. When enabled, the app **refuses to start** if a required credential is missing. When disabled, OTP is still issued and stored in plaintext in Redis (no SMS).

| Variable / setting | Required | Purpose |
|---|---|---|
| `Msg91:Enabled` (appsettings) | Yes | Per-environment flag in `appsettings.{Environment}.json`. |
| `MSG91_AUTH_KEY` | When enabled | MSG91 AuthKey. Server-side only. |
| `MSG91_FLOW_ID` | When enabled | Flow (template) id sent as `template_id`. |
| `MSG91_SENDER_ID` | No | DLT sender header (3–11 letters/digits). Bound to the flow in MSG91, so it is validated but not sent. |

The OTP validity is not configurable by environment: it is the constant `OtpOptions.ExpiryMinutes` (5) in `src/Yakku.Application/Auth/OtpOptions.cs`. It drives the Redis TTL and `expiresInSeconds`. If you change it, update the "valid for N minutes" text of the MSG91 and DLT templates to match, because the SMS no longer carries it.

The approved flow template must define exactly one variable, `##otp##`; the validity is fixed text:

> Your YAKKU verification code is ##otp##. Use this OTP to verify your mobile number. It is valid for 5 minutes. Do not share it with anyone.

### Review account (fixed OTP)

For app-store reviewers (for example Google Play) who cannot receive an SMS, one phone number can be given a fixed OTP. It is configured only through environment variables and is **off by default**:

| Variable | Purpose |
|---|---|
| `Otp__ReviewAccount__Enabled` | `true` to turn the review account on. |
| `Otp__ReviewAccount__PhoneNumber` | The review number: `+91` followed by ten digits (an Indian mobile). |
| `Otp__ReviewAccount__Code` | The fixed OTP. Exactly 6 digits (the verify endpoint only accepts 6). A secret: pick a non-obvious value. |

When enabled, `POST /api/v1/auth/send` for that number stores the fixed code and **sends no SMS**; `POST /api/v1/auth/verify` with the fixed code then registers (first time) or logs in, exactly like a normal sign-in. Every other number is unaffected. The normal limits still apply to the review number (60 s resend cooldown, 5 OTPs per 10 minutes, 5 wrong guesses per OTP), and an OTP must still be requested first. The app refuses to start if the account is enabled with a bad phone number or a code that is not 6 digits. The code is never logged. Set the variables only in the environments the reviewers use, and turn the account off (or rotate the code) after the review.

### Auth error codes

| Code | When |
|---|---|
| `OTP_RESEND_COOLDOWN` | New OTP requested within 60 seconds |
| `RATE_LIMITED` | Too many OTPs for this number in 10 minutes, or too many requests from this client |
| `SERVICE_UNAVAILABLE` | The SMS could not be delivered (OTP is invalidated; try again) |
| `OTP_NOT_FOUND` | No challenge, expired, or already used |
| `OTP_INVALID` | Wrong code |
| `OTP_ATTEMPTS_EXCEEDED` | 5 failed verifies |
| `NOT_FOUND` | Login verify but user missing |
| `CONFLICT` | Could not allocate a unique display name |

## HTTP API

| Method | Path | Auth | Notes |
|---|---|---|---|
| `POST` | `/api/auth/request-otp` | — | Send / resend OTP |
| `POST` | `/api/auth/verify-otp` | — | Register or log in; returns JWT + refresh token |
| `POST` | `/api/auth/refresh` | — | Rotate refresh token |
| `POST` | `/api/auth/logout` | — | Revoke session |
| `GET` | `/api/users/me` | JWT | Current user profile |
| `POST` | `/api/v1/polls` | JWT | Create poll as **active** (`question` / `image` / `video` / `audio`; media types require completed upload) |
| `GET` | `/api/v1/polls/asked` | JWT | Polls I created, newest first (`cursor` query) |
| `GET` | `/api/v1/polls/answered` | JWT | Polls I voted on, most recently voted first (`cursor` query) |
| `GET` | `/api/v1/polls/{id}` | JWT | My own poll with details and results (`404` if it is not mine). Others use the share link |
| `POST` | `/api/v1/polls/{id}/close` | JWT | Close my poll so it stops accepting votes (`409` if not active) |
| `DELETE` | `/api/v1/polls/{id}` | JWT | Delete my poll with its options, votes and media (`409` if its status does not allow it) |
| `GET` | `/api/v1/saved-cards` | JWT | Cards I saved, polls and fun cards together, most recently saved first (`cursor` query). Each item has `cardType` (`poll` or `fun_card`) and the matching `poll` or `funCard` |
| `PUT` | `/api/v1/saved-cards/{cardType}/{id}` | JWT | Save a card (`cardType` is `poll` or `fun_card`; idempotent). A poll must be someone else's; a fun card must be active |
| `DELETE` | `/api/v1/saved-cards/{cardType}/{id}` | JWT | Unsave a card (idempotent) |
| `GET` | `/api/v1/shares/{shareCode}` | anonymous, JWT or guest | **Universal share link.** Resolves a poll *or* a made check (`contentType` `POLL`/`CHECK`) to one response shape: question, options, `voting` (`canVote`, `hasVoted`, `myVote`) and `stats`. Counts and percentages appear only when `stats.resultsVisible` (see [Voting](#voting-polls-and-checks)) |
| `POST` | `/api/v1/votes` | JWT **or** guest | **Unified vote** on a poll or a check: `{ shareCode, optionId \| customAnswer, reason? }`. `201` with the same shape as the share GET; `409` on a repeat vote, `403` for the owner of a check, `404` unknown/unreadable, `400` closed/expired/invalid option. Rate-limited |
| `POST` | `/api/v1/guests` | — | Create **or reuse** a guest: a valid `yakku_guest` cookie / `X-Guest-Token` returns the same guest with `guestToken: null`. Otherwise the JSON body must include `idempotencyKey` (client UUID; treat as sensitive); retries with the same key return the same guest and the same `guestToken`. Rate-limited per IP; `409` if the caller is already signed in. On creation only, client details are stored from **headers**: `User-Agent` (raw + parsed browser/version, OS, device type), `Accept-Language`, optional `X-Cookies-Enabled: true\|false`, edge-supplied country (`CF-IPCountry` / `X-Vercel-IP-Country`) and the client IP |
| `POST` | `/api/v1/auth/verify` | — | Verify OTP; best-effort, atomic claim of the caller's valid guest, then the guest is deleted |
| `POST` | `/api/v1/devices/register` | JWT | Register / upsert the device the user is on and **link the current login session to it** (one record per installation + platform). Call it after every sign-in. `201` when created, `200` when updated. `409 DEVICE_CONFLICT` if the installation or push token belongs to another account |
| `PATCH` | `/api/v1/devices/me` | JWT | Partial update of the device linked to the current session: push-token rotation, metadata, notification permission. Omitted = unchanged, `""` = clear. `404` until the session has registered a device. Optional `X-Installation-Id` selects another of the user's own devices |
| `POST` | `/api/v1/media-upload-sessions` | JWT **or** guest | Start upload (presigned PUT); rate-limited |
| `GET` | `/api/v1/media-upload-sessions/{id}` | JWT **or** guest | Owner-only upload status |
| `GET` | `/api/v1/media-upload-sessions/{id}/access` | JWT **or** guest | Short-lived download URL (`uploaded` / `attached` only) |
| `POST` | `/api/v1/media-upload-sessions/{id}/complete` | JWT **or** guest | Verify object (size, magic bytes, duration) |
| `POST` | `/api/v1/media-upload-sessions/{id}/cancel` | JWT **or** guest | Cancel and purge unreferenced object |
| `GET` | `/api/system/health` | — | Postgres / Redis health |
| `GET` | `/api/v1/app/version` | — | Public app version gate: `platform` (`android`\|`ios`) + `version` (semver). Returns `forceUpdate` / `updateRequired`, store URL and message |

Responses use a shared `ApiResponse` envelope. Guest auth is the HttpOnly `yakku_guest` cookie (24 hours, `SameSite=Lax`) **or** header `X-Guest-Token: <guestToken>` (preferred for Flutter). JWT takes precedence when both are present.

## Voting (polls and checks)

A poll is created by a user; a check is an admin-managed template that a user *makes* into their own shareable check (`POST /api/v1/checks/make`). Both are shared with a **share code** and voted on through the same two endpoints, `GET /api/v1/shares/{shareCode}` and `POST /api/v1/votes`. The backend works out whether a code is a poll or a check (`share_codes` registry, unique across both).

- **Who votes:** a signed-in user (Bearer JWT) or a guest (`X-Guest-Token` / `yakku_guest` cookie). One vote per voter per poll or check. The owner of a check cannot vote on it (their own answer was recorded when they made it); the owner of a poll can.
- **Vote:** exactly one of `optionId` or `customAnswer` ("Other", max 120 characters), plus an optional `reason` (max 120). Questions are capped at 200 characters; options/opinions at 120. Votes are stored under a transaction that locks the poll/check row, so a vote cannot land after a close or deactivation.
- **Results rule (both types):** `stats.voteProgress` counts votes from people other than the owner. Below `stats.minVotesToReveal` (5) only the progress is returned. From 5 on, counts and percentages (`options[].voteCount` / `percentage`, `stats.totalVotes`, `customAnswerPercentage`, `whyCount`) are returned **only to the owner and to anyone who has voted**; everyone else keeps seeing the progress. A voter always sees which option they picked (`options[].isSelected`, `voting.myVote`). Percentages are of all votes including custom answers and the owner's own vote, rounded to two decimals.
- **Guest votes follow the guest:** when a guest signs in (`POST /api/v1/auth/verify`), their votes are moved to the user in the same transaction. A guest vote on something the user had already voted on is dropped, so the one-vote rule still holds.
- **Account deletion** removes the user's votes together with their polls and checks.

## Media uploads (Flutter)

Server selects the bucket from `mediaType` (`IMAGE` → images, `VIDEO` → videos, `AUDIO` → audio). Clients never send bucket names or object keys.

### Logged-in user

1. `POST /api/v1/media-upload-sessions` (Bearer JWT) with `{ "mediaType", "contentType", "fileSize", "selectionVersion", "fileName?" }`.
2. `PUT` the binary file to `upload.url` with the returned headers (do not Base64-encode).
3. `POST /api/v1/media-upload-sessions/{id}/complete` with `{ "selectionVersion" }`. Status becomes `uploaded`.
4. `POST /api/v1/polls` with `mediaUploadSessionId` — poll is created **active** immediately.

### Guest upload before login (claim on OTP)

1. `POST /api/v1/guests` with `{ "idempotencyKey": "<client-uuid>" }` — store `guestToken` from the response (returned when a token is minted or an idempotent retry re-derives it).
2. Media APIs with header `X-Guest-Token: <guestToken>` (or the `yakku_guest` cookie on web): create → PUT → complete while the user writes the poll.
3. `POST /api/v1/auth/verify` with the guest token still present — backend transfers guest upload sessions to the user, deletes the guest row, and clears the cookie. Response includes JWT + `userId`.
4. `POST /api/v1/polls` with Bearer JWT and the same `mediaUploadSessionId`.

The claim is optional and never blocks sign-in:

- It runs in **one database transaction** (sessions move to the user and the guest is deleted together, or nothing changes) and locks the guest row, so concurrent claims of one guest have exactly one winner.
- Only a **valid, unexpired** guest is claimed. A missing, unknown or expired token still signs the user in; nothing is transferred.
- If the claim fails, the request still succeeds, the failure is audited, and the guest cookie is kept so the next sign-in can retry. The response contract is unchanged.

Allowed types: JPEG/PNG/WebP; MP4/WebM; MP3/M4A/WAV/OGG. Limits default to 10 / 100 / 20 MiB and 60s / 120s for video/audio. Abandoned and failed sessions are purged by a background worker.

Uploads use a single presigned PUT (no multipart). Actual size is enforced on complete, not by the signed URL. Do not log guest tokens or signed URLs.

### Guest expiry and cleanup

Guests expire 15 days after creation (`Guest.Lifetime`). The `yakku_guest` cookie lasts 24 hours (`GuestCookieService.CookieLifetime`), so browsers drop it sooner; clients that send `X-Guest-Token` keep working until the guest expires. A daily background job (`GuestCleanupWorker`) purges guests that have been expired for 7 days: it invalidates their upload sessions, deletes the stored objects, then removes the session rows and the guest. A guest whose objects could not be deleted yet is kept and retried on the next run, so the `Restrict` foreign key is never violated and no object is orphaned.

## App version

Mobile clients call `GET /api/v1/app/version?platform=android|ios&version=1.2.3` on launch (anonymous). The API compares the installed semver against per-platform config:

| Condition | Flags |
| --- | --- |
| below `MinSupported` | `forceUpdate=true`, `updateRequired=true` |
| at/above `MinSupported` and below `Latest` | soft update: `forceUpdate=false`, `updateRequired=true` |
| at/above `Latest` | both false |

Shared fields (`Message`, store URLs) live in `appsettings.json`. Override only `MinSupported` / `Latest` per platform in `appsettings.Development.json`, `appsettings.Staging.json`, and `appsettings.Production.json`. Raise `Latest` for soft prompts; raise `MinSupported` only when old builds must stop. Redeploy/restart after changing those files. Device register/update still accept `appVersion` / `appBuild` as metadata only — they are not the gate.

## Devices

An installation (`installationId` + platform) has **one owner**, taken from the validated JWT and never from the request body. A push token belongs to one installation (unique index on its SHA-256; raw tokens are never returned or logged). Device routes require sign-in; guests do not register devices.

**Sessions and push.** A user can be signed in on several devices at once (up to 3 live sessions; a login over the limit ends the least recently active one and the newest login always succeeds. A login on an installation the user is already signed in on replaces that installation's session and leaves the other devices alone). Each login session is linked to the device it runs on (`POST /api/v1/devices/register` sets `user_sessions.device_id`), and a notification to a user is sent only to devices that are active, have a push token and are linked to at least one session that is neither revoked nor expired. So a device stops receiving the moment its session ends (logout, eviction by a newer login, expiry), and a device that never registered after sign-in receives nothing. This is decided from the sessions at send time (`IDeviceRepository.GetPushTargetsByUserIdAsync`), not from a flag that has to be switched off.

| Event | What happens |
| --- | --- |
| Register again / token refresh | Same record is updated; no duplicates, even under concurrent requests |
| Token already on another installation of the **same owner** | Stale copy is cleared |
| Token or installation held by **someone else** | `409 DEVICE_CONFLICT`, no takeover |
| Notification permission `denied` | Token is cleared, push stops, record is kept |
| Guest signs in (register or login) | Guest media/upload sessions and votes are claimed; devices are not guest-owned and bind on login/register only |
| Logout (single session) | Revokes that session only. That device receives no push once no live session is linked to it; the installation **stays linked to the account** (ownership never changes silently) and its token is cleared unless another live session still uses it. Other devices of the user are unaffected. The next login must register the device again |
| Logout all | Every session is revoked, so none of the user's devices receives push |
| Session evicted by a newer login (more than 5) | The evicted session's device stops receiving push, because it no longer has a live session |
| Next account on the same phone | May register the installation once the previous owner has no live session on it (i.e. after logout) |

## Audit logs and monitoring

| Table | Records |
| --- | --- |
| `authentication_audit_logs` | User / guest / admin sign-ins, OTP failures, session create / refresh / revoke, guest claims, and `SUSPICIOUS` events (exhausted OTP attempts, reuse of a revoked or rotated refresh token, failed admin password) |
| `poll_audit_logs` | Poll create / update / publish / close / delete, votes, rejected operations and permission failures. No foreign keys, so history survives poll and user deletion. Votes store a per-poll pseudonym and never the chosen option, answer or reason |
| `notification_audit_logs` | One row per push / email / SMS / WhatsApp attempt: provider, attempt number, retry flag, latency, sanitized error. `status` is **provider acceptance**; `delivery_status` stays `UNKNOWN` until a delivery report is recorded (FCM and Resend acceptance are not delivery) |
| `system_logs` | Unhandled exceptions, slow requests (over 1.5 s), 5xx responses, rate-limit rejections, and background-job runs / failures |

Credentials, tokens, OTPs, cookies and raw identifiers are never written: emails and phone numbers are masked or hashed, free text is redacted, and request paths are stored without IDs or query strings. Audit writes are best-effort and can never fail the request they describe. Retention windows are defined in code (`OperationalSettings.Retention`); there is no automatic audit-purge worker. Only the SMS and WhatsApp *schema* exists; no SMS/WhatsApp provider is wired up yet.

## Tests

```powershell
dotnet test
```

Unit tests mock storage. Schema integration tests use Testcontainers Postgres when Docker is available.
