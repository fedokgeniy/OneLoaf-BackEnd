# Authentication and authorization

## Summary

| Topic | Rule |
|---|---|
| Scheme | `Authorization: Bearer <JWT>` on every non-anonymous endpoint of all three services |
| Issuer | Core API, `POST /api/v1/auth/login` |
| Algorithm | RS256 (RSA 2048); private key only in the Core API, public key in every service |
| Lifetime | 60 minutes (`Jwt__AccessTokenMinutes`), clock skew tolerance 30 s |
| Refresh | `POST /api/v1/auth/refresh` with the refresh token cookie; rotating, 30 days (`Jwt__RefreshTokenDays`) |
| Roles | `user` (default), `admin` (moderation and administration endpoints under `/admin`) |
| Anonymous endpoints | register, login, e-mail confirmation and password reset, library browsing (`GET /library…`), VAPID public key, health |

## Token contents

| Claim | Meaning |
|---|---|
| `sub` | User id (UUID) — the only identity the services trust |
| `email`, `name` | For display; never used for authorization |
| `role` | `user` or `admin` |
| `iss`, `aud` | `Jwt__Issuer` (e.g. `https://<domain>/core`) and `Jwt__Audience` (`oneloaf`) — both validated |
| `exp`, `nbf`, `iat`, `jti` | Validity window and token id |

## Request lifecycle

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant P as Caddy
    participant Core as Core API
    participant S as Assistant / Notification
    C->>P: POST /core/api/v1/auth/login {email, password}
    P->>Core: POST /api/v1/auth/login (prefix stripped)
    Core->>Core: PBKDF2 hash check (Identity PasswordHasher), rate limit 10/min/IP
    Core-->>C: 200 {accessToken, expiresAt, user}
    C->>P: GET /assistant/api/v1/conversations + Bearer
    P->>S: GET /api/v1/conversations + Bearer
    S->>S: validate signature (public key), iss, aud, exp
    S-->>C: 200 (only the caller's conversations)
```

## Per-user isolation

Every query of workspace data filters by `sub` from the token, never by an id from the body. Asking for another user's
object returns **`404 Not Found`**, not `403`, so the existence of other users' data is not disclosed. The database adds
a second net: triggers reject rows that link objects of different owners.

| Status | Meaning |
|---|---|
| `401` | No token, bad signature, wrong issuer/audience, or expired — refresh the session or log in again |
| `403` | Valid token but the role is not enough (a non-admin calling `/admin/…`); on `POST /auth/login` — the account is blocked by an administrator |
| `404` | The object does not exist **or** belongs to someone else |

## Service-to-service calls

The assistant's tools call the Core API **with the caller's own bearer token** (forwarded unchanged, plus the
`X-Correlation-ID`). There is no service account with wider rights, so the model can only read and change what the
baker could. Proposals that change data (a new batch) are saved only after the baker confirms them in the client.

Event messages over RabbitMQ carry the owner id in the body; consumers trust the broker (internal network, credentials
per environment), not the client.

## Session refresh

A sign-in returns the access token in the body and sets a **refresh token** as a cookie of the Core API:
`oneloaf_refresh`, `HttpOnly` (scripts cannot read it), `SameSite=Strict`, `Secure` over HTTPS, limited to the auth
endpoints by its path (`Jwt__RefreshCookiePath`). The token never appears in a response body.

| Call | Result |
|---|---|
| `POST /api/v1/auth/refresh` (cookie sent by the browser) | `200 {accessToken, expiresAt, user}` and the next refresh cookie |
| the same with a missing, expired or revoked token | `401`; the cookie is removed |
| the same with a token that was exchanged more than 30 seconds ago | `401`, and **every token of that sign-in is revoked** |

- **Rotation.** Every exchange replaces the refresh token; the old one is marked as used.
- **Reuse detection.** A used token that shows up again means it was copied. The whole family (all tokens of that
  sign-in) is revoked, so neither side can continue without the password.
- **Grace period.** Two tabs of one browser share the cookie and may exchange it at the same moment, and a request can
  be repeated after a lost answer. A token exchanged less than 30 seconds ago is therefore still accepted and gets its
  own successor; only a later use counts as reuse.
- **Storage.** The database keeps only the SHA-256 hash of a token (`refresh_tokens`), with the family, the expiry and
  the rotation and revocation times. Tokens are deleted with the account and when a user is anonymized.
- **Lifetime.** 30 days from the last exchange (`Jwt__RefreshTokenDays`): a baker who opens the app at least once a
  month stays signed in.
- A browser on another origin (development) must send the request with credentials; CORS allows credentials only for
  the origins of `Cors__AllowedOrigins`.

## E-mail confirmation and passwords

An account signs in only after its e-mail address is confirmed. The letters are sent by the Notification service over
SMTP; a link opens a page of the web application (`Notification__WebBaseUrl`) that passes its `token` to the API.

| Request | Result |
|---|---|
| `POST /api/v1/auth/register` | `201` with `emailConfirmed: false` and a letter with a confirmation link, valid for 24 hours; `emailConfirmed: true` and no letter while the server has no SMTP server (`Smtp__Host` empty): the account signs in at once |
| `POST /api/v1/auth/login` with the right password before the confirmation | `403`, type `email-not-confirmed` |
| `POST /api/v1/auth/confirm-email {token}` | `204`; `422` for a used, replaced or expired link |
| `POST /api/v1/auth/resend-confirmation {email}` | `202` always; a new letter when the account waits for confirmation |
| `POST /api/v1/auth/forgot-password {email}` | `202` always; a letter with a reset link, valid for one hour |
| `POST /api/v1/auth/reset-password {token, password}` | `204`; every sign-in of the account is revoked; `422` for a bad link |
| `POST /api/v1/auth/change-password {currentPassword, newPassword}` (bearer token) | `204`; other sign-ins are revoked; `403` for a wrong current password |

- A link works once; asking for a new letter makes the earlier link of the same kind invalid. Only a SHA-256 hash of
  the value is stored.
- `resend-confirmation` and `forgot-password` answer the same for a known and an unknown address, so they do not tell
  whether an account exists.
- A password reset also confirms the address: the link reached the owner of the mailbox.
- `change-password` keeps the sign-in whose refresh token cookie comes with the request, so the browser that changed
  the password stays signed in.

## Logout

`POST /api/v1/auth/logout` returns `204`, revokes the refresh tokens of this sign-in and removes the cookie. The access
token is stateless: the client drops it; it stays technically valid until `exp` (max. 60 minutes). Deleting the account
(`DELETE /api/v1/me` with the password) removes all data and sessions at once.

## Keys and rotation

Keys come from the environment (`Jwt__SigningKeyPem`, `Jwt__PublicKeyPem`), never from the repository. To rotate:
deploy the new public key to all services together with the new private key to the Core API; tokens signed with the old
key fail after the deployment and users log in again (at most one token lifetime of inconvenience).

## Browser clients

- Keep the access token in memory (or `sessionStorage`), not in `localStorage` shared with third-party scripts.
- Never handle the refresh token in script: let the browser keep the cookie and call `auth/refresh` before the access
  token ends.
- CORS is limited to `Cors__AllowedOrigins`.
- HTTPS only in production (Caddy, HSTS).
