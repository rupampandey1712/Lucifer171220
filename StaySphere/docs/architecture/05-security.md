# 14. Security Architecture & Threat Model

## Authentication flow

```mermaid
sequenceDiagram
    participant SPA
    participant API
    participant SQL
    SPA->>API: POST /auth/login {email, password}
    API->>SQL: find user, verify hash (Identity PBKDF2-SHA512, 600k iter), lockout check
    API->>SQL: INSERT RefreshToken(hash(token), familyId, exp 14d)
    API-->>SPA: 200 {accessToken (JWT, 10 min), user}<br/>Set-Cookie ss_rt (HttpOnly, Secure, SameSite=Strict, Path=/api/v1/auth)
    Note over SPA: access token kept in memory only
    SPA->>API: GET /api/v1/... Authorization: Bearer
    API-->>SPA: 401 (expired)
    SPA->>API: POST /auth/refresh (cookie + X-CSRF header)
    API->>SQL: lookup hash, check not revoked, then rotate: revoke old, issue new (same family)
    alt token already rotated (reuse detected)
        API->>SQL: revoke entire family (possible theft), audit
        API-->>SPA: 401, forced re-login
    else ok
        API-->>SPA: new access token + new cookie
    end
```

- JWTs are signed with HMAC-SHA256 using a key of at least 256 bits from configuration (Key Vault in Azure). Only
  that algorithm is accepted, so `alg: none` and re-signed tokens fail. Tokens are validated for issuer, audience,
  lifetime and a 30-second clock skew. Claims are `sub`, `role` and `sstamp` (security stamp).
- **The security stamp is checked on every request** (`SecurityStampValidator`, cached for 15 s per user and stamp).
  A password change, logout-everywhere, suspension or deletion changes the stamp or deactivates the account. Every
  access token issued before that stops working within 15 seconds instead of living out its 10 minutes.
- Email verification and password reset use single-use, hashed, time-limited tokens.
  Forgot-password always returns 202, so there is no account enumeration.
- Lockout is 5 failures, then 15 minutes. It is per-account plus per-IP throttling.

## Signing in with Google, Microsoft or GitHub

```mermaid
sequenceDiagram
    participant SPA
    participant API
    participant IdP as Google / Microsoft / GitHub
    SPA->>API: POST /auth/external/{p}/start (X-Requested-With)
    API-->>SPA: {url} + Set-Cookie ss_ext (AES-GCM: state, PKCE verifier, nonce, returnTo; 10 min, SameSite=Lax)
    SPA->>IdP: navigate to url (state, nonce, code_challenge S256)
    IdP->>API: GET /auth/external/{p}/callback?code&state (browser redirect, carries ss_ext)
    API->>API: state == cookie state, not expired, same provider
    API->>IdP: code + code_verifier + client secret
    IdP-->>API: ID token (Google/Microsoft) or access token (GitHub)
    API->>API: verify signature (JWKS), issuer, audience, expiry, nonce
    API-->>SPA: 302 /auth/callback + Set-Cookie ss_rt (same refresh cookie as password login)
```

- **Login CSRF:** the callback only completes a sign-in that this browser started. The state must match the encrypted
  cookie, so a callback link from someone else's sign-in fails. Starting requires the `X-Requested-With` header.
- **Code interception:** PKCE (S256), and the code is redeemed server-side with the client secret.
- **Token substitution:** the ID token is validated in full, and its nonce must be the one in the cookie.
  Microsoft's multi-tenant issuer is checked against the token's tenant.
- **Account takeover by email:** identities are matched by the provider's stable subject id, never by email alone. An
  email joins an existing account only if the provider vouches for it (Google `email_verified`, a verified GitHub
  address). Microsoft's email claim isn't verified (the "nOAuth" issue), so it never joins. If the matched account had not
  confirmed its email, its password is removed and its sessions end (pre-account-takeover).
- **Redirects:** `returnTo` is reduced to an in-app path on the server and again in the SPA; the redirect URI is built
  from `App:PublicWebUrl`, never from the request's Host header.
- **Lock-out:** the last sign-in method can't be disconnected.

## Bot protection

Sign-up, log-in and password reset accept a Cloudflare Turnstile token in `X-Turnstile-Token` when Turnstile is
configured. The API verifies it with Cloudflare's siteverify (single-use, 5 minutes) and checks that it was issued for the
same form (`action`). If Cloudflare is unreachable, the request goes through and a warning is logged. Rate limits and
account lockout still apply, so an outage doesn't lock everyone out.

## Authorization

Policy-based with resource handlers:

| Policy | Requirement |
|---|---|
| CanCreateProperty | role Host, user not suspended |
| CanManageProperty | **resource**: `property.HostId == currentHost` OR Admin |
| CanViewReservation | **resource**: guest OR property's host OR Support OR Admin |
| CanManageReservation | **resource**: guest (cancel) / host (accept/decline) / Admin |
| CanProcessRefund | Admin (Support can *request*) |
| CanModerateReview, CanModerateProperty, CanManageUsers, CanViewAdminDashboard, CanViewAudit, CanManagePromotions | Admin (some granted to Support read-only) |

IDOR defence: every query for a user-owned resource includes the ownership predicate *in the
query*, for example `WHERE GuestId = @me`. A missing resource and someone else's resource both
return **404**, so existence isn't leaked. Admin endpoints return 403. API tests cover every
policy with a cross-tenant case.

## Controls checklist
| Area | Control |
|---|---|
| Transport | HTTPS only, HSTS (prod), TLS at Front Door |
| Headers | CSP (`default-src 'self'`; tiles and images from allow-listed hosts; `base-uri`, `form-action` and `frame-ancestors` locked), `X-Content-Type-Options`, `Referrer-Policy`, `Permissions-Policy`, `X-Frame-Options`. nginx sets them from one snippet (`security-headers.conf`) included in every `location` that adds its own headers, because nginx otherwise drops server-level headers there. `server_tokens off`. ZAP fails the build if any go missing |
| CORS | explicit SPA origins per environment, credentials only for `/auth/*` |
| CSRF | Bearer tokens aren't sent automatically. The refresh cookie is `SameSite=Strict`, path-scoped, and needs a custom header. |
| XSS | React escaping; no `dangerouslySetInnerHTML`; user-generated text is stored raw and rendered as text; Markdown is not supported in messages |
| Open redirect | `returnTo` after login/sign-up must be a same-site path: `//host`, `/\host`, schemes and control characters are refused (`safeReturnTo`) |
| Error disclosure | ProblemDetails only; no stack traces; JSON parser messages are suppressed (`AllowInputFormatterExceptionMessages=false`), so a malformed body doesn't reveal type names or offsets |
| SQLi | EF Core LINQ everywhere; the few raw statements (outbox claim, stats upsert) use `SqlParameter`s or `ExecuteSqlInterpolated`, which parameterises; no `FromSqlRaw`/`ExecuteSqlRaw` in the code base |
| Uploads | allow-list JPEG/PNG/WebP by **magic bytes**, 10 MB maximum, at most 40 megapixels, re-encode (strips EXIF/GPS), quarantine container, `IMalwareScanner` (Defender in Azure, no-op/ClamAV locally), random blob names |
| Rate limiting | ASP.NET Core rate limiter, per user (or IP when anonymous): `anon` 120/min, `auth` 30/min, `auth-strict` 10/min plus account lockout, `payment` 10/min, `ai` 20/min plus daily token budgets, `messaging` 40/min, `upload` 30/min, 600/min overall. 429 responses are ProblemDetails. |
| Secrets | none in git (gitleaks in CI); User Secrets/.env locally; Key Vault + Managed Identity in Azure |
| Logging | Serilog destructuring policies redact `password`, `token`, `authorization`, `cardNumber`, email (hashed). Query strings for hubs are dropped. |
| Payments | no PAN storage; tokens only; webhook HMAC + timestamp; idempotency |
| Audit | login/logout/failed login, property create/update/publish, reservation lifecycle, payments/refunds, admin actions, suspensions, data export/delete. Records actor, IP, user agent hash and correlation ID. Insert-only. |
| Privacy | `/me/export` (JSON bundle), account deletion anonymises PII (reviews and messages kept as "Former user"), append-only consent records (`identity.ConsentRecords`, policy version + IP, toggles on the profile page, included in the export), data minimisation in DTOs (host never sees guest email/phone) |
| Supply chain | Dependabot, `dotnet list package --vulnerable`, `npm audit`, CodeQL, Trivy image scan, SBOM (CycloneDX), pinned base image digests |

## Threat model (STRIDE summary)

| Threat | Impact | Mitigation |
|---|---|---|
| Credential stuffing / brute force | Account takeover | strict rate limits, lockout, breached-password check (k-anon HIBP behind a flag), generic errors |
| JWT theft or forgery | Session hijack | 10-minute access tokens in memory only; refresh in HttpOnly cookie; rotation with reuse detection; security stamp checked per request; single accepted algorithm |
| CSRF | Unwanted actions | bearer auth for APIs; SameSite=Strict + custom header on the refresh endpoint |
| XSS | Token or data theft | CSP, React escaping, sanitised rendering, no tokens in storage |
| SQL injection | Data breach | EF parameterisation, analyzers, least-privilege DB user (no DDL at runtime) |
| Broken access control / IDOR | Data leak, tampering | resource-based policies, ownership predicates, 404-on-foreign, exhaustive authz tests |
| Price tampering | Revenue loss | server-side quote, HMAC-signed `quoteId`, re-quote at hold, totals never accepted from the client |
| Payment replay / double charge | Financial loss | Idempotency-Key records, provider idempotency key, unique `ProviderPaymentId` |
| Webhook spoofing / replay | Fake confirmations | HMAC signature, 5-minute timestamp window, unique `(provider, eventId)`, state-machine guards |
| Double booking race | Customer harm | unique filtered index on nights + transaction; concurrency test |
| Prompt injection (in listings, reviews or user text) | Agent misuse, data exfiltration | tools act with the *user's* identity; tool results spotlighted as `untrusted_data`; financial and destructive tools need UI confirmation; output guard strips links, images, unknown ids and prompt leaks; tool and token budgets; see the [AI doc](06-ai-agents.md#safety-controls) |
| Rate abuse / scraping | Cost, DoS | rate limits, Front Door WAF bot rules, pagination caps, search result caps |
| Malicious image upload | RCE, XSS, malware | magic-byte check, re-encode, quarantine + scan, served from separate domain/CDN with `Content-Disposition` and correct content type |
| DoS | Outage | WAF, rate limiting, request size limits, timeouts, autoscale, bulkheads on outbound calls |
| Insider misuse (admin) | Data abuse | audited admin actions, least privilege, Entra SSO + MFA for staff |
| PII leakage in logs | Compliance | redaction policy, log reviews in tests (assert no `password` in captured logs) |


## Message attachments
Attachments are stored in a `private-` storage container: on Azure Blob with no public access, and locally in a folder
that the `/media` static-file middleware never serves. They are downloaded only through
`GET /conversations/{id}/messages/{messageId}/attachment`, which checks that the caller is a participant (404 otherwise) and
returns `Cache-Control: private, no-store` with a sandboxing CSP. Images are decoded and re-encoded (metadata stripped);
PDFs must start with `%PDF-` and may not contain scripts, auto-actions, launch actions or embedded files. File names are
reduced to safe characters, and both kinds go through the malware-scanner port.

## Push notifications and offline data
- **Push endpoints (SSRF).** The API POSTs to the URL in each browser's push subscription. Subscriptions are only
  accepted for `https` URLs on the default port, without credentials, at a known push service (`Push:AllowedHosts`,
  where `*.` means subdomains only). The host is checked again at send time, and the HTTP client never follows redirects.
- **Payloads** are encrypted to the browser's keys (RFC 8291 aes128gcm), so the push service can't read them. They are
  capped at 120 title and 600 body characters. The service worker opens only in-app links (`/…`) from a notification.
- **Renewal without a token.** `POST /push/renew` is anonymous because the service worker has no access token.
  Knowing the old endpoint (an unguessable capability URL) is the proof of ownership, and the call is rate limited.
- **Shared devices.** Logging out deletes the subscription on the server and unsubscribes the browser. A session that
  ends unsubscribes the browser, so the next push gets 410 and the server deletes the row. Re-subscribing on a device
  moves it to the account now signed in. Suspended and deleted users' devices are dropped.
- **Offline cache.** The service worker saves only an allow-listed set of signed-in GETs (trips, trip plans,
  conversations, saved-listing ids) and never a `no-store` response such as an arrival guide (door codes), attachment,
  private link or calendar feed. That cache, and the offline profile in `localStorage` (no token), are removed on
  logout, when the session ends (refresh 401) and when another account signs in. The access token is still memory-only.

## Attack tests
These run in CI and fail the build if a defence regresses.

| Attack | Test |
|---|---|
| SQL injection (`' OR 1=1--`, `UNION SELECT`, stacked `DROP TABLE`, `WAITFOR DELAY`) in search, suggestions and login | `IntegrationTests/WebSecurityTests.cs`: the payloads return normal empty results or 401 quickly, and the tables are intact |
| Stored XSS in messages | `WebSecurityTests` (stored verbatim, served as JSON with `nosniff` and CSP); `e2e/security.spec.ts` (rendered as text in the browser: no script runs, no dialog, no injected element) |
| CSRF on cookie endpoints | `AuthTests` (refresh without the custom header → 403); CORS from another origin gets no `Access-Control-Allow-Origin` |
| JWT `alg: none`, wrong key, tampered payload, expired, stale security stamp | `WebSecurityTests` → 401 each |
| Login CSRF, forged state cookie, tampered ID tokens (nonce, audience, key, expiry, issuer), email-based account takeover, open redirect after a provider sign-in | `IntegrationTests/ExternalSignInTests.cs` against an in-process fake Google/Microsoft/GitHub that signs real tokens |
| Bots on sign-up, log-in and password reset; a token reused across forms | `IntegrationTests/TurnstileTests.cs` |
| Mass assignment (`role: Admin` on sign-up) | `WebSecurityTests` → the account is a guest |
| Path traversal on `/media` | `WebSecurityTests` → 404/400, no file contents |
| Error disclosure on malformed JSON | `WebSecurityTests` → ProblemDetails without type names |
| Open redirect after login | `e2e/security.spec.ts` (`//evil`, `/\evil`, `https://evil`, `javascript:`) and `safeReturnTo` unit cases |
| IDOR / broken access control | `BookingTests` (other guests' reservations, other hosts' properties) and the per-feature suites: foreign resources → 404, admin endpoints → 403 |
| Prompt injection and agent misuse | `AiAgentSecurityTests` (scripted compromised model), `AgentGuardrailTests`, live evals |
| Missing headers, unsafe cookies (passive) | OWASP ZAP baseline in `staysphere-quality.yml` |
