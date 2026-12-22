# Security Audit Report (`decisao.net`)

- **Date:** 2026-11-21
- **Scope:** `api/` (Go), `frontend/` (React/Vite), `admin/` (React/MUI), `website/` (Hugo), and `.github/workflows/`
- **Status:** In remediation. The API findings fixed so far are ticked; the e2e tests for them are in `api/internal/e2e/security_fixes_test.go` (2026-12-12: API-14, API-15, API-17, API-18, API-19, API-24, API-25, API-26). Partial on 2026-12-12: API-18 serves every private file as a download, but support images are still stored as sent (GIF is accepted, which `ProcessImage` does not take); API-25 warns at startup and keeps opening what the derived key sealed, but does not refuse to start without `PLATFORM_TOTP_KEY`; API-26 limits the read to 1 MB, without a per-IP limit or `singleflight` on `/utils/*`.

> **Positive Security Controls Verified:**
> - **SQL Injection:** No SQL injection found across the Go API's dynamic CRUD/filter engine (`api/internal/core/filters.go`, `resource.go`) or hand-written queries; columns/operators are whitelisted and all user values are parameterized.
> - **Multi-Tenant SQL Filtering:** Every query and join on company tables across business modules consistently scopes by `tenant_id` (and global `support` tables scope by `company_id`).
> - **PDF Generation:** `api/internal/reports/pdf.go` properly escapes PDF strings and encodes metadata as UTF-16BE hex.
> - **Client-Side DOM XSS:** Zero active DOM XSS sinks (`innerHTML`, `eval`, `new Function`, `document.write`, `postMessage`) were found in `frontend/src/` or `admin/src/`; print pages render safely via React JSX.
> - **Production Builds:** Both `frontend/` and `admin/` disable production sourcemaps, and `website/` applies SHA-256 SRI to all local JS/CSS bundles.

---

## Executive Summary

| Component | Critical | High | Medium | Low | Primary Risks |
| --- | :---: | :---: | :---: | :---: | --- |
| **API (`api/`)** | 1 | 9 | 10 | 7 | Billing underpayment bypass, cross-tenant MFA wipe, role/owner privilege escalation, Mercado Pago webhook bypass/path traversal, cross-tenant user name leak, cost-price filter oracle, unenforced `StoreIDs`, cash session auth gap |
| **Frontend (`frontend/`)** | 0 | 2 | 3 | 5 | Uncleared TanStack Query cache across tenants/users, `localStorage` refresh tokens, CSPT via unencoded IDs, missing CSP/clickjacking headers, reset/invite tokens in URLs |
| **Admin (`admin/`)** | 0 | 1 | 2 | 4 | Platform operator JWT/refresh tokens in `localStorage`, CSPT via `?open=` & route params, missing CSP/clickjacking headers |
| **Website (`website/`)** | 0 | 0 | 3 | 3 | Unprotected `GET` form collecting payment details in URL query strings, missing CSP/security headers, `unsafe = true` Markdown + unescaped `safeHTML` |
| **CI/CD (`.github/workflows/`)** | 0 | 2 | 3 | 1 | Untrusted `pull_request` code executed on shared persistent `self-hosted` runner with Docker daemon access; unpinned mutable third-party Actions |

---

## 1. Go API (`api/`)

### Critical

#### [ ] `API-01` — Billing Underpayment / Free Plan Upgrade via Missing Amount Validation in `SyncPayment`
- **Severity:** Critical
- **CWE:** CWE-840 (Business Logic Errors)
- **Locations:**
  - [`api/internal/billing/payments.go#L51-L66`](../archive/api/internal/billing/payments.go#L51-L66)
  - [`api/internal/billing/invoices.go#L169-L172`](../archive/api/internal/billing/invoices.go#L169-L172)
  - [`api/internal/billing/routes.go#L149-L171`](../archive/api/internal/billing/routes.go#L149-L171)
- **Root Cause:** `SyncPayment` marks an open invoice as `paid` and settles the subscription whenever `p.Status == "approved"` and `p.ExternalReference == inv.ID`, **without checking `p.TransactionAmount >= inv.Total`**. Meanwhile, `PUT /v1/billing/subscription/plan` upgrades a tenant immediately and calls `Reprice`, updating `invoice.total` and clearing `pending_payment_id` in PostgreSQL without cancelling the previously generated lower-amount Pix payment at Mercado Pago.
- **Impact:** A tenant owner on a lower-cost plan can generate a Pix payment for an open invoice, upgrade to the highest-tier plan (repricing the invoice upward), pay the old lower-value Pix, and have the expensive invoice settled as `paid` in full.
- **Remediation:**
  1. In `SyncPayment`, verify `p.TransactionAmount.GreaterThanOrEqual(inv.Total)` (or exact equality) before calling `MarkPaid`; flag underpaid approved payments for manual reconciliation/refund instead of settling.
  2. When `Reprice` modifies `inv.Total` with a non-null `pending_payment_id`, cancel the stale pending payment at Mercado Pago before clearing `pending_payment_id`.

---

### High

#### [ ] `API-02` — Cross-Tenant MFA Downgrade & Global Session Revocation via Tenant Owner `reset-mfa`
- **Severity:** High
- **CWE:** CWE-863 (Incorrect Authorization)
- **Locations:**
  - [`api/internal/users/handlers.go#L581-L614`](../archive/api/internal/users/handlers.go#L581-L614)
  - [`api/internal/core/mfa.go#L126-L142`](../archive/api/internal/core/mfa.go#L126-L142)
- **Root Cause:** MFA credentials (`totp_secret`, `totp_enabled_at`, `totp_recovery_codes`) are stored globally on `public.custom_user`. `POST /v1/users/:id/reset-mfa` permits any owner of *any* company where a user has an active membership to call `core.ResetMFA(tx, m.UserID)`, disabling MFA globally and revoking every active row in `refresh_token` across all tenants.
- **Impact:** An owner of an unrelated or untrusted Tenant B (where a victim holds a membership, e.g., as an accountant or consultant) can strip 2FA from the victim's global account—weakening security for Tenant A—and forcibly terminate all of the victim's sessions everywhere.
- **Remediation:** Check whether `m.UserID` has any other membership in `public.user_company` (`where user_id = $1 and company_id <> $2`). If the user belongs to multiple companies, refuse tenant-level MFA reset (`403`/`409`) and require platform support (`POST /v1/platform/users/:id/reset-mfa`).

#### [ ] `API-03` — Vertical Privilege Escalation in Role Editing & Unauthorized Owner Modification in `users.update`
- **Severity:** High
- **CWE:** CWE-269 (Improper Privilege Management)
- **Locations:**
  - [`api/internal/users/roles.go#L38-L73`](../archive/api/internal/users/roles.go#L38-L73)
  - [`api/internal/users/handlers.go#L241-L270`](../archive/api/internal/users/handlers.go#L241-L270)
  - [`api/internal/auth/catalog/catalog.go#L186-L188`](../archive/api/internal/auth/catalog/catalog.go#L186-L188)
- **Root Cause:**
  1. `roleHooks.Validate` verifies that `permissionCodes` exist in `catalog.Known`, but never verifies that the caller holds those permissions. Built-in `admin` intentionally lacks `billing.manage` (reserved for `owner`), yet has `roles.create` and `roles.update`, allowing an `admin` (or any custom role with `roles.update`) to add `billing.manage`—or every permission in the catalog—to their own role.
  2. In `PUT /v1/users/:id`, the guard `before.HasRole(core.OwnerRole) != ownerAfter && !callerOwner` only triggers when adding/removing `owner`. A non-owner with `users.update` can keep `owner` in `roleIds` while setting `status: "suspended"` (when 2+ owners exist) or restricting an owner's `storeIds`, and can assign themselves or invited users any non-owner role with permissions the caller does not hold.
- **Remediation:**
  1. In `roleHooks.Validate`, unless `caller.Access().Owner` is true, reject any permission code not already in `caller.Access().Permissions` (and restrict `billing.manage` strictly to owners).
  2. In `users/handlers.go:update`, forbid non-owners from modifying any membership holding `owner`.
  3. In `update` and `invite`, require non-owner callers to possess a superset of all permissions granted by the target `roleIds`.

#### [ ] `API-04` — Optional Mercado Pago Webhook Signature Verification, Authenticated Upstream Path Traversal, & Replay/Storage DoS
- **Severity:** High
- **CWE:** CWE-345 / CWE-22 / CWE-294
- **Locations:**
  - [`api/internal/billing/payments.go#L123-L186`](../archive/api/internal/billing/payments.go#L123-L186)
  - [`api/internal/billing/mercadopago.go#L42-L45`](../archive/api/internal/billing/mercadopago.go#L42-L45)
  - [`api/internal/billing/mercadopago.go#L195-L251`](../archive/api/internal/billing/mercadopago.go#L195-L251)
- **Root Cause:**
  1. When `MERCADOPAGO_WEBHOOK_SECRET` is empty, signature verification is silently skipped even when `MERCADOPAGO_ACCESS_TOKEN` is configured.
  2. Unlike `confirm()`, `webhook()` does not validate `dataID` against `paymentID` (`^[0-9]{1,30}$`) before calling `mp.GetPayment(ctx, dataID)`, which appends `dataID` raw to `"/v1/payments/" + id` with the server's Bearer token; `providerError` echoes up to 300 bytes of non-2xx upstream response bodies back to the caller.
  3. `SignatureValid` does not enforce a freshness window on `ts`, and the deduplication key `external` (`body["id"]`) is unsigned, allowing replay of a single valid signature with arbitrary `body["id"]` values to insert unbounded JSONB rows (up to `MAX_BODY_BYTES` = 11 MiB each) into `public.payment_event` and trigger repeated outbound API calls.
- **Remediation:** Fail closed if `MERCADOPAGO_ACCESS_TOKEN` is set without `MERCADOPAGO_WEBHOOK_SECRET`; strictly validate `dataID` with `paymentID.MatchString` + `url.PathEscape`; enforce a ±5 minute replay window on `ts`; derive deduplication keys exclusively from signed headers/fields (`requestID`, `dataID`, `ts`); and log upstream error bodies server-side instead of reflecting them in HTTP responses.

#### [ ] `API-05` — Account Lockout Bypass via TOCTOU Race Condition in `POST /v1/auth/signin`
- **Severity:** High
- **CWE:** CWE-367 (Time-of-Check Time-of-Use Race Condition)
- **Locations:**
  - [`api/internal/auth/auth.go#L514-L542`](../archive/api/internal/auth/auth.go#L514-L542)
- **Root Cause:** `found.LockedUntil` is checked at line 514 outside any transaction, Argon2id runs unlocked at line 518, and after acquiring `FOR UPDATE` (`userByID(..., true)` at line 524), `u.LockedUntil` is **never re-checked**. Concurrent signin attempts all pass line 514 before lockout is recorded, and a matching guess succeeds even if earlier concurrent failures already locked the account.
- **Remediation:** Re-check `if u.LockedUntil != nil && u.LockedUntil.After(tx.Now)` immediately after acquiring the `FOR UPDATE` lock (line 527) before processing matches or issuing tokens, paired with per-IP/per-account rate limiting.

#### [ ] `API-06` — Cross-Tenant PII Disclosure (Arbitrary User Name Resolution) in Reports
- **Severity:** High
- **CWE:** CWE-200 / CWE-639
- **Locations:**
  - [`api/internal/reports/reports.go#L535-L551`](../archive/api/internal/reports/reports.go#L535-L551)
  - [`api/internal/reports/catalog.go#L977-L981`](../archive/api/internal/reports/catalog.go#L977-L981) (`salesOrders`)
  - [`api/internal/reports/catalog.go#L1078-L1082`](../archive/api/internal/reports/catalog.go#L1078-L1082) (`commissions`)
  - [`api/internal/reports/catalog.go#L1176-L1180`](../archive/api/internal/reports/catalog.go#L1176-L1180) (`serviceOrders`)
- **Root Cause:** `Context.userName` runs `select name from public.custom_user where id = $1` without verifying membership in `c.tenant`. Three reports pass user-supplied `sellerId`, `userId`, and `technicianId` query parameters directly into `c.userName`—before enforcing `view_all` overrides—and return the resolved global user's full name in the response's `filters` metadata (JSON & PDF).
- **Remediation:** Join `membership` on `m.tenant_id = $1 and m.user_id = $2` when resolving user-supplied filter UUIDs, and apply `view_all` overrides before looking up filter labels.

#### [ ] `API-07` — Cost Price & Hidden Field Exfiltration Oracle via Generic CRUD Filter & Sort Parameters
- **Severity:** High
- **CWE:** CWE-200 / CWE-863
- **Locations:**
  - [`api/internal/core/resource.go#L134-L144`](../archive/api/internal/core/resource.go#L134-L144)
  - [`api/internal/core/filters.go#L88-L110`](../archive/api/internal/core/filters.go#L88-L110)
  - [`api/internal/registers/products.go#L45-L49`](../archive/api/internal/registers/products.go#L45-L49), [`#L166-L175`](../archive/api/internal/registers/products.go#L166-L175)
  - [`api/internal/sales/sales.go#L101`](../archive/api/internal/sales/sales.go#L101), [`#L622-L627`](../archive/api/internal/sales/sales.go#L622-L627)
- **Root Cause:** `Spec.Columns()` unconditionally exposes every field in `s.Fields` to generic query filters (`:gte`, `:lt`, `:eq`, `:startswith`, etc.) and `?sort=`, including fields redacted in `Present()` (`costPrice`, `averageCost` on `Product`; `totalCost` on `SalesOrder`) and `core.Hidden` fields (`imagePath`).
- **Impact:** Users without `products.view_cost` (such as default `seller` and `technician` roles) can binary-search exact product costs, weighted average costs, and sales profit margins via range filters and sort ordering, or probe internal S3 keys.
- **Remediation:** Skip `f.Mode == Hidden` inside `Spec.Columns()` and add an optional `ViewPermission` on `core.Field` so `spec.ColumnsFor(caller)` omits restricted columns from both `ApplyFilters` and `OrderBy`.

#### [ ] `API-08` — Missing Owner-Visibility (`Hooks.Owner`) Enforcement on `/revisions`, `/trash`, `/restore`, and `/count`
- **Severity:** High
- **CWE:** CWE-639 / CWE-863
- **Locations:**
  - [`api/internal/core/resource.go#L723-L737`](../archive/api/internal/core/resource.go#L723-L737) (`count`)
  - [`api/internal/core/resource.go#L942-L1076`](../archive/api/internal/core/resource.go#L942-L1076) (`revisions`, `trashList`, `restore`)
  - [`api/internal/sales/sales.go#L629-L634`](../archive/api/internal/sales/sales.go#L629-L634)
  - [`api/internal/serviceorders/serviceorders.go#L535-L540`](../archive/api/internal/serviceorders/serviceorders.go#L535-L540)
- **Root Cause:** Generic CRUD enforces `spec.Hooks.Owner` / `RequireVisible` on `list`, `one`, `put`, and `remove`, but omits it from `count`, `revisions`, `trashList`, and `restore`.
- **Impact:** Users without `sales.view_all` or `service_orders.view_all` who hold `*.audit` or `*.trash` can read full audit history snapshots and list/restore other users' sales or service orders; any reader can retrieve company-wide record counts via `/count`.
- **Remediation:** Apply `Hooks.Owner` filtering in `count` and `trashList` (filtering JSONB snapshots on owner fields), and verify `RequireVisible` on the current/snapshot record in `revisions` and `restore`.

#### [ ] `API-09` — Store-Level Access Control (`Access.StoreIDs` / `membership_store`) Completely Unenforced
- **Severity:** High
- **CWE:** CWE-862 (Missing Authorization)
- **Locations:**
  - [`api/internal/core/access.go#L36-L44`](../archive/api/internal/core/access.go#L36-L44), [`#L147-L158`](../archive/api/internal/core/access.go#L147-L158)
  - [`api/internal/users/members.go#L17-L18`](../archive/api/internal/users/members.go#L17-L18)
- **Root Cause:** `membership_store` assignments are managed via `/v1/users` and loaded into `caller.Access().StoreIDs` on every authenticated request, but zero business handlers, hooks, or queries enforce store restrictions (`StoreIDs` is only serialized in `/v1/auth/me`).
- **Impact:** Any member restricted to Store A can read and mutate Store B's sales, cash sessions, service orders, purchases, warehouse stock, financial records, dashboards, and reports.
- **Remediation:** Add `Caller.AllowedStore(storeID)` / `Caller.RestrictedStores()` helpers (unrestricted when `Owner` or `len(StoreIDs) == 0`) and enforce them across store- and warehouse-scoped resources, dashboards, and reports.

#### [ ] `API-10` — Missing Active-Membership & Permission Checks on Cash Session Read Endpoints
- **Severity:** High
- **CWE:** CWE-862 / CWE-613
- **Locations:**
  - [`api/internal/sales/cash.go#L76-L211`](../archive/api/internal/sales/cash.go#L76-L211) (`list`, `current`, `session`, `one`)
  - [`api/internal/core/access.go#L235-L262`](../archive/api/internal/core/access.go#L235-L262)
- **Root Cause:** `Authenticate` defers the `access.Active` check to `caller.Require(...)`. `cash.list`, `cash.current`, and `cash.one` check neither `caller.Access().Active` nor any cash session permission (`cash_sessions.open` / `cash_sessions.read_all`).
- **Impact:** Suspended members, blocked users, members of blocked companies with an unexpired access token, or users whose cash permissions were revoked can continue reading cash sessions and closing totals.
- **Remediation:** Enforce `caller.Access().Active` and require `cash_sessions.open` or `cash_sessions.read_all` on `cash.list`, `cash.current`, and `cash.one`.

---

### Medium

- [ ] **`API-11` — Complete Absence of HTTP Rate Limiting & Uncapped Argon2id Queueing**
  - **Locations:** [`api/internal/server/server.go#L93-L154`](../archive/api/internal/server/server.go#L93-L154), [`api/internal/core/security.go#L170-L174`](../archive/api/internal/core/security.go#L170-L174), [`api/internal/auth/auth.go#L884-L982`](../archive/api/internal/auth/auth.go#L884-L982), [`#L1312-L1369`](../archive/api/internal/auth/auth.go#L1312-L1369), [`api/internal/platform/session.go#L391-L444`](../archive/api/internal/platform/session.go#L391-L444)
  - **Issue:** No rate limiting exists anywhere in Fiber. `/v1/auth/recover-password` allows unauthenticated email bombing; `/v1/auth/signup` allows unlimited tenant creation; `change-password`, `/platform/auth/password`, and `/invitations/:token/accept` verify passwords with zero lockout tracking; and `Passwords.limited` ignores `ctx.Done()`.
  - **Remediation:** Add per-IP and per-account rate-limiting middleware on auth, webhook, and utility routes; add lockout tracking on all password-verifying endpoints; and `select` on `ctx.Done()` / bounded timeout in `Passwords.limited`.

- [ ] **`API-12` — Blocked Users Retain Access to `/v1/auth/*` Until JWT Expiry & MFA Enrollment Without Password**
  - **Locations:** [`api/internal/core/access.go#L235-L262`](../archive/api/internal/core/access.go#L235-L262), [`api/internal/auth/auth.go#L754-L809`](../archive/api/internal/auth/auth.go#L754-L809), [`api/internal/auth/mfa.go#L191-L375`](../archive/api/internal/auth/mfa.go#L191-L375)
  - **Issue:** `Authenticate` never rejects `blocked_at != null` directly; `/v1/auth/*` handlers only call `Authenticate`, so blocked users or revoked sessions remain valid for up to 16 minutes (`900s` TTL + `60s` JWT leeway) to mutate profile, password, sessions, and MFA. `mfaSetup` / `mfaEnable` also do not require current password confirmation.
  - **Remediation:** Reject blocked/revoked users inside `Authenticate` (and track password/session revocation timestamps), and require current password confirmation to enroll MFA.

- [ ] **`API-13` — Unbounded Pagination `size`, `int32` Offset Overflow, & Unbounded Report/Statement Memory (DoS)**
  - **Locations:** [`api/internal/core/http.go#L332-L356`](../archive/api/internal/core/http.go#L332-L356), [`api/internal/users/members.go#L152`](../archive/api/internal/users/members.go#L152), [`api/internal/reports/reports.go#L968-L981`](../archive/api/internal/reports/reports.go#L968-L981), [`api/internal/finance/finance.go#L1240-L1316`](../archive/api/internal/finance/finance.go#L1240-L1316)
  - **Issue:** `core.Paging` accepts `size` up to `2,147,483,647` (OOM risk in 512 MiB containers; `int32(page*size)` overflows in `members.go:152`); `reports` enforces `ReportMaxRows` only *after* loading all rows into RAM and does not apply `ReportTimeoutSeconds` or `h.permits` to SQL/JSON/CSV; `/statement` has no date-range cap or pagination.
  - **Remediation:** Enforce `MaxPageSize` (e.g., 200) and overflow checks in `core.Paging`; apply semaphore + `context.WithTimeout` + early row-cap abort in `reports`; cap `/statement` date span or paginate.

- [x] **`API-14` — Seller Can Bypass 10% Discount Limit (`sales.discount_override`) via `unitPrice`**
  - **Locations:** [`api/internal/sales/sales.go#L126`](../archive/api/internal/sales/sales.go#L126), [`#L389-L394`](../archive/api/internal/sales/sales.go#L389-L394), [`#L452-L468`](../archive/api/internal/sales/sales.go#L452-L468)
  - **Issue:** `approveDiscount` only checks `discountAmount / subtotal` against 10%, while `unitPrice` is client-writable (`>= 0`). Lowering `unitPrice` directly sets `discountAmount = 0.00` (0% discount) and bypasses approval completely.
  - **Remediation:** Compare `unitPrice` against `p.currentPrice()` and either require `sales.discount_override` for any price below catalog or include `(p.currentPrice() - unitPrice) * quantity` in the effective discount ratio.

- [x] **`API-15` — Missing `sales.view_all` in ABC Curve Report & Misaligned Scope in Commissions Report**
  - **Locations:** [`api/internal/reports/catalog.go#L688-L727`](../archive/api/internal/reports/catalog.go#L688-L727), [`#L1072-L1136`](../archive/api/internal/reports/catalog.go#L1072-L1136)
  - **Issue:** `abcCurve` omits `completedSales(c, sql)`, allowing sellers without `sales.view_all` to view company-wide sales revenue/quantities; `commissions` gates technician service-order rows using `sales.view_all` instead of `service_orders.view_all`.
  - **Remediation:** Apply `completedSales(c, sql)` in `abcCurve`, and gate `service_order` queries in `commissions` using `service_orders.view_all`.

- [ ] **`API-16` — CSV Formula Injection in All Report CSV Exports**
  - **Locations:** [`api/internal/reports/reports.go#L643-L677`](../archive/api/internal/reports/reports.go#L643-L677)
  - **Issue:** User-controlled text fields (partner names, product names, SKUs, notes) are written directly without neutralizing leading `=`, `+`, `-`, `@`, `\t`, `\r`, and `\r` is omitted from `strings.ContainsAny(v, ";\"\n")`.
  - **Remediation:** Prefix text cells starting with `=`, `+`, `-`, `@`, `\t`, or `\r` with `'` (excluding formatted numeric columns) and include `\r` in the CSV quoting check.

- [x] **`API-17` — Image Decompression Bomb / Memory Exhaustion in `ProcessImage`**
  - **Locations:** [`api/internal/core/images.go#L27`](../archive/api/internal/core/images.go#L27), [`#L54-L72`](../archive/api/internal/core/images.go#L54-L72), [`#L190-L209`](../archive/api/internal/core/images.go#L190-L209)
  - **Issue:** `maxInputSide = 8000` (64 MP) allows tiny compressed PNGs to decompress into 256–512+ MB per upload (×4 concurrent) and OOM-kill the API; `i.permits` blocks without checking `ctx.Done()`.
  - **Remediation:** Cap total pixels (`int64(Width)*int64(Height) <= 16_000_000`, plus `> 0` check) and select on `ctx.Done()` / bounded timeout when acquiring `i.permits`.

- [x] **`API-18` — Inline Serving of Untrusted PDFs & Unsanitized Support Attachments via S3 Presigned URLs**
  - **Locations:** [`api/internal/core/storage.go#L107-L143`](../archive/api/internal/core/storage.go#L107-L143), [`api/internal/support/files.go#L131-L191`](../archive/api/internal/support/files.go#L131-L191), [`api/internal/serviceorders/attachments.go#L147-L217`](../archive/api/internal/serviceorders/attachments.go#L147-L217)
  - **Issue:** Neither `PutObject` nor `PresignedGetObject` sets `Content-Disposition: attachment`, so untrusted `%PDF-`-prefixed payloads render inline in browsers; support images are stored raw (retaining EXIF/polyglots and user extensions).
  - **Remediation:** Set `Content-Disposition: attachment` on private uploads and presigned GET URLs, process support images through `core.ProcessImage`, and derive object extensions strictly from validated MIME types.

- [x] **`API-19` — Unconditional Trust of `X-Forwarded-Host`, `X-Forwarded-Proto`, `CF-Connecting-IP`, & `X-Forwarded-For`**
  - **Locations:** [`api/internal/core/http.go#L237-L269`](../archive/api/internal/core/http.go#L237-L269), [`api/internal/core/clientip.go#L17-L31`](../archive/api/internal/core/clientip.go#L17-L31)
  - **Issue:** `OriginOf` reflects untrusted `X-Forwarded-Host`/`X-Forwarded-Proto` into `Location` and `Link` headers; `ClientIP` trusts proxy headers without checking trusted proxy CIDRs.
  - **Remediation:** Use validated `Host` / canonical `API_PUBLIC_URL` in `OriginOf`, and honor forwarding headers only from configured trusted proxy CIDRs or mTLS peers.
  - **Since 2026-12-14:** `OriginOf` reads no `X-Forwarded-*` (the scheme of the connection and the `Host`), and `ClientIP` reads only `CF-Connecting-IP` (a valid IP), without `TRUSTED_PROXIES`: in production only Cloudflare connects (Authenticated Origin Pulls), and the IP is informative only (02 §3).

- [ ] **`API-20` — Account Enumeration via Lockout Differential & Unscoped Mercado Pago `X-Idempotency-Key`**
  - **Locations:** [`api/internal/auth/auth.go#L510-L517`](../archive/api/internal/auth/auth.go#L510-L517), [`api/internal/platform/session.go#L121-L127`](../archive/api/internal/platform/session.go#L121-L127), [`api/internal/billing/routes.go#L473-L477`](../archive/api/internal/billing/routes.go#L473-L477)
  - **Issue:** (a) After 5 failures, valid customer/operator emails return instant `401 account_locked` while non-existent emails return Argon2id-delayed `invalid_credentials`. (b) Client-supplied `X-Idempotency-Key` is sent to Mercado Pago as `"payment-" + key` without scoping to `inv.ID`/`tenant`, risking cross-tenant payment object collision.
  - **Remediation:** Return generic `invalid_credentials` (with dummy hash) when locked—especially on `/v1/platform/auth/signin`—and scope idempotency keys as `"payment-" + inv.ID + "-" + key`.

### Low

- [ ] **`API-21` — `public.attachment` Missing from `core.TenantGuard`:** Add `"attachment"` to `companyTables` in [`api/internal/core/guard.go#L15-L26`](../archive/api/internal/core/guard.go#L15-L26) and assert schema parity in tests.
- [ ] **`API-22` — Always-On Public OpenAPI/Scalar Docs (Including `/v1/platform/*`), Missing SRI, & Missing API Security Headers:** Gate `/docs` and `/openapi/v1.json` in production (or strip `/v1/platform/*`), add SRI to [`api/internal/docs/docs.go#L85`](../archive/api/internal/docs/docs.go#L85), and set `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, and `Referrer-Policy: no-referrer` in [`api/internal/server/server.go#L93-L154`](../archive/api/internal/server/server.go#L93-L154).
- [ ] **`API-23` — Nil Pointer Panic in `auth/mfa.go:readCode`:** Check `e.Check()` before dereferencing `*request.Code` at [`api/internal/auth/mfa.go#L248-L260`](../archive/api/internal/auth/mfa.go#L248-L260).
- [x] **`API-24` — Out-of-Bounds Panic on Orders ≥ 1 Trillion in `sales.Integer`:** Add trillion/quadrillion scales and bounds-check `scale` in [`api/internal/sales/print.go#L119`](../archive/api/internal/sales/print.go#L119), [`#L171-L177`](../archive/api/internal/sales/print.go#L171-L177).
- [x] **`API-25` — TOTP Sealer Key Derived from JWT Private Key by Default:** Require an explicit, independent `PLATFORM_TOTP_KEY` in production ([`api/internal/core/totp.go#L98-L114`](../archive/api/internal/core/totp.go#L98-L114), [`api/docker-compose.prod.yml#L89`](../archive/api/docker-compose.prod.yml#L89)).
- [x] **`API-26` — Unthrottled `/v1/utils/cep` & `/v1/utils/cnpj` + Unbounded `io.ReadAll`:** Add per-IP rate limiting, `singleflight` deduplication, and `io.LimitReader` in [`api/internal/util/lookups.go#L82-L105`](../archive/api/internal/util/lookups.go#L82-L105).
- [ ] **`API-27` — Production Container, Auto-Update, & `pprof` Hardening:** Bind `127.0.0.1:${API_PORT:-8081}:8080` when behind a local proxy, add `read_only: true`, `cap_drop: [ALL]`, and `no-new-privileges` in [`api/docker-compose.prod.yml#L30-L86`](../archive/api/docker-compose.prod.yml#L30-L86), verify image signatures/digests in [`api/docker/update.sh#L30-L38`](../archive/api/docker/update.sh#L30-L38), and bind [`api/cmd/decisao/pprof.go#L13`](../archive/api/cmd/decisao/pprof.go#L13) to `127.0.0.1:6060`.

---

## 2. Frontend Application (`frontend/`)

### High

#### [ ] `FE-01` — Cross-Tenant & Cross-User Data Leakage via Uncleared TanStack Query Cache
- **Severity:** High
- **CWE:** CWE-200 / CWE-613
- **Locations:**
  - [`frontend/src/App.tsx#L45-L51`](../frontend/src/App.tsx#L45-L51)
  - [`frontend/src/auth/auth-context.tsx#L162-L187`](../frontend/src/auth/auth-context.tsx#L162-L187)
  - Unscoped query keys: [`billing-page.tsx#L144-L151`](../frontend/src/pages/settings/billing-page.tsx#L144-L151), [`search-dialog.tsx#L88-L97`](../frontend/src/layouts/app/components/search-dialog.tsx#L88-L97), [`two-factor-card.tsx#L26`](../frontend/src/pages/account/two-factor-card.tsx#L26), [`account-pages.tsx#L284`](../frontend/src/pages/account/account-pages.tsx#L284), [`sale-print-page.tsx#L205`](../frontend/src/pages/sales/sale-print-page.tsx#L205), [`service-order-print-page.tsx#L53`](../frontend/src/pages/service-orders/service-order-print-page.tsx#L53), [`audit-timeline.tsx#L63`](../frontend/src/components/erp/audit-timeline.tsx#L63)
- **Root Cause:** A single `QueryClient` wraps `AuthProvider` and `queryClient.clear()` is never called on `logout()`, `switchCompany()`, `acceptInvitation()`, unauthorized expiry, or cross-tab signout/tenant-switch events.
- **Impact:** Switching tenants immediately renders Tenant A's cached subscription banner, billing invoices, and global `Ctrl+K` search results under Tenant B. On shared terminals (e.g., POS stations), a cashier signing in after a manager signs out without a full reload can view cached manager queries (sessions/IPs, MFA status, product cost/margin data, store-restricted records).
- **Remediation:** Call `queryClient.clear()` on every logout, tenant switch, session expiry, cross-tab `signout`, and user/company change in `AuthProvider`, and scope all query keys by `company?.id` (and `user?.id` for user-specific endpoints).

#### [ ] `FE-02` — Long-Lived Refresh Tokens Stored in `localStorage` / `sessionStorage`
- **Severity:** High
- **CWE:** CWE-922 (Insecure Storage of Sensitive Information)
- **Locations:**
  - [`frontend/src/auth/session.ts#L14`](../frontend/src/auth/session.ts#L14), [`#L73-L102`](../frontend/src/auth/session.ts#L73-L102)
  - [`frontend/src/auth/pages/signin-page.tsx#L46`](../frontend/src/auth/pages/signin-page.tsx#L46)
- **Root Cause & Impact:** Refresh tokens are persisted in `localStorage` by default (and full token payloads are posted on `BroadcastChannel`). Any XSS or compromised script executing in the origin (note `@mercadopago/sdk-react` loads third-party scripts into the same origin on `/settings/billing`, with no CSP currently configured) can exfiltrate the refresh token for persistent takeover.
- **Remediation:** Move refresh tokens to `HttpOnly; Secure; SameSite=Lax` (or `Strict`) cookies scoped to `/v1/auth` with CSRF mitigation (`Origin`/custom-header check), keeping only short-lived access tokens in JS memory.

### Medium

- [ ] **`FE-03` — Client-Side Path Traversal (CSPT) via Unencoded Route & Query Parameters**
  - **Locations:** [`frontend/src/api/client.ts#L71-L82`](../frontend/src/api/client.ts#L71-L82), [`frontend/src/components/erp/pickers.tsx#L268-L273`](../frontend/src/components/erp/pickers.tsx#L268-L273), [`frontend/src/pages/reports/report-page.tsx#L151-L152`](../frontend/src/pages/reports/report-page.tsx#L151-L152), [`frontend/src/pages/support/support-pages.tsx#L287-L297`](../frontend/src/pages/support/support-pages.tsx#L287-L297), [`frontend/src/pages/sales/sale-page.tsx#L98-L127`](../frontend/src/pages/sales/sale-page.tsx#L98-L127) (and 12+ other detail pages).
  - **Issue:** React Router's `useParams().id` auto-decodes `%2F`, `%3F`, `%23`, and `?brandId=` is passed raw to `BrandPicker`. Interpolating unencoded IDs into `fetch(`${API_URL}${path}`)` enables path traversal and query/fragment injection on authenticated API calls.
  - **Remediation:** Wrap all dynamic path segments in `encodeURIComponent()`, validate UUID formats before calling the API, and reject `..`, `?`, `#` inside `buildUrl()`.

- [ ] **`FE-04` — Missing Content Security Policy (CSP) & HTTP Security Headers**
  - **Locations:** [`frontend/index.html#L1-L38`](../frontend/index.html#L1-L38), `frontend/public/` (missing `_headers`).
  - **Issue:** Deployed on Cloudflare Pages with no `Content-Security-Policy` (`frame-ancestors 'none'`), `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, or `Permissions-Policy`. Also contains an inline theme script at `index.html:23-32`.
  - **Remediation:** Externalize or SHA-256 hash the inline theme script and add `frontend/public/_headers` with strict CSP and anti-clickjacking headers.

- [ ] **`FE-05` — Password Reset & Invitation Bearer Tokens Retained in URLs Without Scrubbing**
  - **Locations:** [`frontend/src/auth/pages/reset-password-pages.tsx#L111-L112`](../frontend/src/auth/pages/reset-password-pages.tsx#L111-L112), [`frontend/src/auth/pages/invitation-pages.tsx#L47-L48`](../frontend/src/auth/pages/invitation-pages.tsx#L47-L48), [`frontend/src/auth/auth-context.tsx#L176-L182`](../frontend/src/auth/auth-context.tsx#L176-L182)
  - **Issue:** Secret `?token=` parameters remain in `window.location.search` (persisting in browser history on shared workstations and proxy/API logs; invitation tokens are also sent in API URL paths).
  - **Remediation:** Capture `token` into React state on mount and scrub immediately via `window.history.replaceState(null, '', window.location.pathname)`; long-term, deliver tokens via URL fragments (`#token=`) and POST bodies.

### Low

- [ ] **`FE-06` — Incomplete Cross-Tab `sessionStorage` Signout & Prior Session Leak on Invite Accept:** Clear `sessionStorage` on `signout` broadcasts in [`frontend/src/auth/session.ts#L131-L135`](../frontend/src/auth/session.ts#L131-L135), and pass an explicit `asCurrentUser` flag in [`frontend/src/auth/auth-context.tsx#L178-L187`](../frontend/src/auth/auth-context.tsx#L178-L187) so User A's Bearer token is not attached when User B accepts an invite.
- [ ] **`FE-07` — Reverse Tabnabbing & Untyped `blob:` Preview:** Null `tab.opener = null` after `window.open('', '_blank')` in [`frontend/src/pages/sales/sale-done.tsx#L51-L55`](../frontend/src/pages/sales/sale-done.tsx#L51-L55) and [`frontend/src/api/reports.ts#L145-L159`](../frontend/src/api/reports.ts#L145-L159), and validate `Content-Type` (`application/pdf`) before opening a same-origin `blob:` tab.
- [ ] **`FE-08` — `safeNext()` Control-Character Bypass:** Reject ASCII control characters/backslashes, validate with `new URL(next, 'https://app.invalid')`, and block `/auth` (without trailing slash) in [`frontend/src/auth/next.ts#L5-L9`](../frontend/src/auth/next.ts#L5-L9).
- [ ] **`FE-09` — Vite Proxy `secure: false` & `host: true`:** Enable TLS verification and default to `127.0.0.1` in [`frontend/vite.config.ts#L8-L30`](../frontend/vite.config.ts#L8-L30).
- [ ] **`FE-10` — Defense-in-Depth URL/Style Sanitization:** Validate `https:`/`http:` scheme on `file.url` in [`frontend/src/pages/support/support-pages.tsx#L243-L245`](../frontend/src/pages/support/support-pages.tsx#L243-L245), strip non-digits from `whatsapp` in [`frontend/src/pages/registry/partners/partner-page.tsx#L216`](../frontend/src/pages/registry/partners/partner-page.tsx#L216), and replace/sanitize `dangerouslySetInnerHTML` in [`frontend/src/components/ui/chart.tsx#L90-L111`](../frontend/src/components/ui/chart.tsx#L90-L111).

---

## 3. Platform Admin Panel (`admin/`)

### High

#### [ ] `ADM-01` — Privileged Platform Operator Access & Refresh Tokens Stored in `localStorage`
- **Severity:** High
- **CWE:** CWE-922 (Insecure Storage of Sensitive Information)
- **Locations:** [`admin/src/api.ts#L12-L13`](../admin/src/api.ts#L12-L13), [`#L64-L74`](../admin/src/api.ts#L64-L74)
- **Root Cause & Impact:** Both `platformAccessToken` and `platformRefreshToken` (granting cross-tenant administrative control over companies, users, MFA resets, invoices/refunds, and operators) persist in `window.localStorage` without a CSP. Any XSS, compromised dependency, or browser extension can exfiltrate full platform access.
- **Remediation:** Issue the platform refresh token as an `HttpOnly; Secure; SameSite=Strict` cookie scoped to `/v1/platform/auth`, and keep the short-lived access token exclusively in JS memory.

### Medium

- [ ] **`ADM-02` — Client-Side Path Traversal (CSPT) via Unencoded `?open=` & Route Parameters**
  - **Locations:** [`admin/src/pages/Invoices.tsx#L130`](../admin/src/pages/Invoices.tsx#L130), [`#L183-L190`](../admin/src/pages/Invoices.tsx#L183-L190), [`#L289-L309`](../admin/src/pages/Invoices.tsx#L289-L309); [`admin/src/pages/Companies.tsx#L167-L168`](../admin/src/pages/Companies.tsx#L167-L168); [`admin/src/pages/Users.tsx#L125-L126`](../admin/src/pages/Users.tsx#L125-L126); [`admin/src/pages/Support.tsx#L443-L457`](../admin/src/pages/Support.tsx#L443-L457)
  - **Issue:** Unencoded `?open=` query values and auto-decoded React Router params are interpolated directly into `fetch(`${BASE}${path}`)`.
  - **Remediation:** Wrap dynamic segments in `encodeURIComponent()` and strictly validate UUID / 14-character CNPJ formats before calling the API.

- [ ] **`ADM-03` — Missing CSP & Clickjacking Security Headers**
  - **Locations:** [`admin/index.html#L1-L32`](../admin/index.html#L1-L32), `admin/public/` (has `_redirects`, lacks `_headers`).
  - **Issue:** No `Content-Security-Policy` (`frame-ancestors 'none'`), `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, or `Permissions-Policy`. Inline theme script at `index.html:16-26`.
  - **Remediation:** Externalize/hash the theme script and add `admin/public/_headers` for Cloudflare Pages.

### Low

- [ ] **`ADM-04` — Unvalidated Support Attachment URLs:** Validate `https:`/`http:` scheme on `file.url` and use `rel="noopener noreferrer"` in [`admin/src/pages/Support.tsx#L387-L410`](../admin/src/pages/Support.tsx#L387-L410).
- [ ] **`ADM-05` — Incomplete Session Hygiene:** Sync logout across tabs via `window` `storage` event in [`admin/src/auth.tsx#L16-L42`](../admin/src/auth.tsx#L16-L42), coordinate multi-tab refresh with Web Locks in [`admin/src/api.ts#L82-L108`](../admin/src/api.ts#L82-L108), clear orphaned refresh tokens on boot, and clear `password` state when clicking "Voltar" from MFA in [`admin/src/pages/Login.tsx#L147`](../admin/src/pages/Login.tsx#L147).
- [ ] **`ADM-06` — Vite Proxy `secure: false` & `host: true`:** Harden [`admin/vite.config.ts#L7-L29`](../admin/vite.config.ts#L7-L29) to verify TLS and bind `127.0.0.1` by default.
- [ ] **`ADM-07` — CI Uses `npm install --force`:** Switch [`admin.yml#L34-L35`](../.github/workflows/admin.yml#L34-L35) to `npm ci`.

---

## 4. Hugo Marketing Website (`website/`)

### Medium

- [ ] **`WEB-01` — Unprotected `GET` Forms Collecting Sensitive Payment Details & PII in Query Strings**
  - **Locations:** [`website/content/pt-br/privacy-policy.md#L110-L195`](../website/content/pt-br/privacy-policy.md#L110-L195), [`website/content/en/privacy-policy.md#L122-L207`](../website/content/en/privacy-policy.md#L122-L207), [`website/content/pt-br/support.md#L195-L266`](../website/content/pt-br/support.md#L195-L266), [`website/content/en/support.md#L201-L272`](../website/content/en/support.md#L201-L272), [`website/layouts/partials/cta.html#L86-L108`](../website/layouts/partials/cta.html#L86-L108)
  - **Issue:** Leftover `<form>` elements in `privacy-policy.md` and `support.md` omit `method`/`action` (defaulting to `GET`) and request sensitive data—including `name="payment-information"` (*"Cartão de crédito, PIX ou boleto"*), billing addresses, and emails—leaking submitted values into URLs, browser history, server logs, and `Referer` headers. `cta.html` also submits email via `GET`.
  - **Remediation:** Remove the leftover payment-details template form from `privacy-policy.md`, remove or properly wire placeholder forms (`support.md`, `blog-comments.html`, `login.md`, `signup.md`), and pass CTA signup email via URL fragment (`#email=`) or `POST`.

- [ ] **`WEB-02` — Missing Security Response Headers (`CSP`, `X-Frame-Options`, `Referrer-Policy`, `HSTS`)**
  - **Locations:** `website/static/` (missing `_headers`), [`website/layouts/partials/head.html#L1-L83`](../website/layouts/partials/head.html#L1-L83)
  - **Remediation:** Add `website/static/_headers` for Cloudflare Pages setting `Content-Security-Policy`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy`, and `Strict-Transport-Security`.

- [ ] **`WEB-03` — Global `unsafe = true` Raw Markdown HTML & Unescaped Front Matter Passed to `safeHTML`**
  - **Locations:** [`website/config/_default/hugo.toml#L31-L32`](../website/config/_default/hugo.toml#L31-L32), [`website/layouts/index.html#L4`](../website/layouts/index.html#L4), [`website/layouts/_default/static.html#L4`](../website/layouts/_default/static.html#L4), [`website/layouts/partials/cta.html#L45-L73`](../website/layouts/partials/cta.html#L45-L73)
  - **Issue:** Raw HTML is enabled globally in Markdown, and `cta.html` concatenates front-matter `$cta.headline` into HTML via `printf` and outputs it with `| safeHTML`.
  - **Remediation:** Render the `<span>` directly in `cta.html` without `| safeHTML` so Go's `html/template` auto-escapes front matter, and move raw-HTML landing pages into layout templates so `unsafe = false` can be enabled.

### Low

- [ ] **`WEB-04` — External Google Fonts Without SRI / LGPD Third-Party Exposure:** Self-host `Inter Tight` in `website/assets/` and remove external `<link>` tags in [`website/layouts/partials/head.html#L76-L81`](../website/layouts/partials/head.html#L76-L81).
- [ ] **`WEB-05` — Plaintext `http://` Outbound Links & `target="_blank"` Missing `noreferrer`:** Upgrade `http://` links in `team-details.md` and `privacy-policy.md` to `https://`, and add `noreferrer` to `target="_blank"` links in `customer-details.md` and `referral-program.md`.
- [ ] **`WEB-06` — Cookie Missing `SameSite`/`Secure` & Public Template `README.md`:** Add `SameSite=Lax; Secure` (or use `localStorage`) in [`website/assets/cache/assets/main.js#L3641-L3653`](../website/assets/cache/assets/main.js#L3641-L3653) and delete [`website/static/cache/images/icons/README.md`](../website/static/cache/images/icons/README.md).

---

## 5. CI/CD Workflows (`.github/workflows/`)

### High

- [ ] **`CI-01` — Untrusted `pull_request` Code Executed on Shared, Persistent `self-hosted` Runner with Docker Daemon Access**
  - **Locations:** [`api.yml#L12-L28`](../.github/workflows/api.yml#L12-L28), [`one.yml#L13-L39`](../.github/workflows/one.yml#L13-L39), [`mobile.yml#L12-L40`](../.github/workflows/mobile.yml#L12-L40)
  - **Issue:** PR-triggered tests/builds (including root Docker containers and `npm ci` lifecycle scripts) run on the same persistent `self-hosted` runner and workspace used by production deployment jobs holding `CLOUDFLARE_API_TOKEN` and `DOCKER_TOKEN`.
  - **Remediation:** Run `pull_request` jobs on ephemeral GitHub-hosted or single-use isolated runners, segregate deployment runners behind `main`-only GitHub Environments, and pass `--ignore-scripts` to `npm ci` in `mobile.yml` where compatible.

- [ ] **`CI-02` — Third-Party GitHub Actions Pinned Only to Mutable Major Version Tags**
  - **Locations:** All 6 workflows (`admin.yml`, `api.yml`, `frontend.yml`, `mobile.yml`, `one.yml`, `website.yml`), including community actions `mathio/gha-cleanup@v1` and `peaceiris/actions-hugo@v3` executed in production deployment jobs with Cloudflare/Docker secrets.
  - **Remediation:** Pin every action to an immutable 40-character commit SHA and enable Dependabot for `github-actions`.

### Medium & Low

- [x] **`CI-03` (Medium) — Missing `permissions:` Block & Persisted `GITHUB_TOKEN`:** Add `permissions: { contents: read }` to [`admin.yml`](../.github/workflows/admin.yml), [`frontend.yml`](../.github/workflows/frontend.yml), and [`website.yml`](../.github/workflows/website.yml), and set `persist-credentials: false` on every `actions/checkout` step across all workflows.
- [ ] **`CI-04` (Medium) — Unverified `sqlc` Binary Download & Floating `alpine` Tag:** Verify SHA-256 checksums before extracting `sqlc` in [`api.yml#L58-L65`](../.github/workflows/api.yml#L58-L65), and pin `alpine@sha256:<digest>` in [`one.yml#L39`](../.github/workflows/one.yml#L39).
- [x] **`CI-05` (Medium) — `npm install` / `--force` & Direct Secret Shell Interpolation:** Replace `npm install` / `npm install --force` with `npm ci` and pass `VITE_API_URL` via step `env:` instead of `echo "VITE_API_URL=${{ secrets.VITE_API_URL }}" > .env.local` in [`admin.yml#L35-L46`](../.github/workflows/admin.yml#L35-L46) and [`frontend.yml#L35-L46`](../.github/workflows/frontend.yml#L35-L46).
- [ ] **`CI-06` (Low) — Docker Credentials Left on Disk During Smoke Tests & Cleanup:** Run `docker logout` (or defer `docker/login-action` until immediately before pushing) in [`api.yml#L141-L199`](../.github/workflows/api.yml#L141-L199) and [`one.yml#L85-L141`](../.github/workflows/one.yml#L85-L141).
