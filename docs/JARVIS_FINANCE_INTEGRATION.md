# PHEW! – Jarvis & Home Assistant Finance Integration

This document specifies the HTTP JSON API for registering household expenses from **Jarvis** (via Home Assistant or direct LAN server-to-server integration).

## Guiding Principle

Jarvis **never** creates merchants, aliases, or expense categories. It can only register expenses against **existing active merchants** in PHEW!. Humans teach PHEW! new merchants through normal manual registration or under **Ekonomi → Butiker & mottagare**.

---

## Endpoints

Both the voice-namespaced routes (consistent with `/api/voice/shopping-list/add`) and `/api/v1/finance/*` routes are supported and share the exact same handlers:

| Purpose | Primary Voice Route | Equivalent Finance Route |
|---|---|---|
| Discover active merchants | `GET /api/voice/finance/merchants` | `GET /api/v1/finance/merchants` |
| Quick-register an expense | `POST /api/voice/finance/add` | `POST /api/v1/finance/expenses/quick` |

---

## 1. Merchant Discovery (`GET /api/voice/finance/merchants`)

Returns all active merchants that have a valid active default category. Archived merchants are excluded.

### Response (`200 OK`)

```json
[
  {
    "id": 12,
    "name": "Willys",
    "defaultCategoryId": 2,
    "defaultCategoryName": "Mat & livsmedel",
    "aliases": ["Willys Hemma"],
    "usageCount": 14
  }
]
```

Jarvis should periodically refresh this vocabulary to map spoken store/payee names to canonical names or `merchantId`s.

---

## 2. Quick Expense Registration (`POST /api/voice/finance/add`)

### Request Body (`application/json`)

| Field | Type | Required | Notes |
|---|---|---|---|
| `amount` | `decimal` | Yes | Positive decimal, max 2 decimal places (`0.01` – `99999999.99`). |
| `merchant` | `string` | Conditional | Required unless `merchantId` is provided. Matched strictly by exact normalized canonical name or exact normalized alias (case-insensitive, whitespace-collapsed, Swedish `Å/Ä/Ö`-aware). |
| `merchantId` | `int` | Conditional | Required unless `merchant` is provided. If both `merchantId` and `merchant` are sent, `merchant` must match the merchant's canonical name or one of its aliases. |
| `date` | `string` (`YYYY-MM-DD`) | No | Defaults to today's local household date (`Europe/Stockholm` via `ILocalDateProvider`). |
| `idempotencyKey` | `string` | No | Max 128 chars. Generate one unique key per intended expense and reuse it on network retries. |

- **Currency:** Always `SEK`.
- **Category:** Resolved exclusively from the merchant's current `DefaultCategoryId` (arbitrary category overrides are not accepted).
- **Source:** Persisted as `"Jarvis"`.

### Successful Response (`201 Created`)

```json
{
  "expenseId": 123,
  "amount": 649.50,
  "currencyCode": "SEK",
  "merchantId": 12,
  "merchant": "Willys",
  "category": {
    "id": 2,
    "name": "Mat & livsmedel"
  },
  "date": "2026-12-18",
  "source": "Jarvis"
}
```

---

## 3. Strict Matching & Unknown Merchant Workflow

PHEW! **never** registers an expense based on fuzzy matching. If `"Willis"` is sent instead of `"Willys"`, PHEW! rejects the request with `HTTP 422` and returns up to 3 deterministic advisory suggestions:

```json
{
  "error": "merchant_not_found",
  "merchant": "Willis",
  "suggestions": [
    {
      "id": 12,
      "name": "Willys"
    }
  ]
}
```

**Recommended Jarvis flow:**
1. Ask the user to confirm (e.g., *"Menade du Willys?"*).
2. Once confirmed, submit a new request using `"merchantId": 12` (or `"merchant": "Willys"`).

---

## 4. Machine-Readable Error Codes

| HTTP Status | `error` | Meaning |
|---|---|---|
| `400` | `invalid_request` | Missing or malformed JSON body. |
| `400` | `invalid_amount` | Missing, `<= 0`, too large, or more than 2 decimal places. |
| `400` | `invalid_date` | Date outside supported range (`2000-01-01` – `2100-12-31`) or invalid format. |
| `400` | `missing_merchant` | Neither `merchant` nor `merchantId` was provided. |
| `400` | `invalid_idempotency_key` | `idempotencyKey` exceeds 128 characters. |
| `409` | `idempotency_conflict` | `idempotencyKey` was already used with a different payload (different amount, merchant, or date). |
| `422` | `merchant_not_found` | Unknown merchant name/alias; includes advisory `suggestions` array. |
| `422` | `invalid_merchant_id` | `merchantId` is `<= 0` or does not exist. |
| `422` | `conflicting_merchant` | Both `merchantId` and `merchant` were provided, and they refer to different merchants. |
| `422` | `merchant_archived` | Merchant exists but is archived. |
| `422` | `invalid_default_category` | Merchant's default category is missing or archived. |

---

## 5. Idempotency Rules

- Generate one unique `idempotencyKey` (e.g. a UUID) per intended expense and reuse that exact key on retries.
- **Same key + same payload:** Returns `201 Created` with the original persisted response without creating a duplicate expense (survives server restarts and concurrent duplicate requests).
- **Same key + different payload:** Returns `409 Conflict` (`idempotency_conflict`).
- **Failed validation (`400` / `422`):** Does **not** consume the key.
- Two identical purchases without the same `idempotencyKey` are both registered normally.

---

## 6. Network & Access Requirements

- PHEW! has no built-in user accounts or API tokens and is designed to run on a trusted LAN/VLAN or behind an authenticating reverse proxy.
- Server-to-server requests (from Home Assistant / Jarvis / `curl` without browser `Origin` or `Sec-Fetch-Site: cross-site` headers) are permitted, while cross-site browser requests are blocked (`403 Forbidden`).
- **Backup note:** Expenses, merchants, aliases, and idempotency receipts are stored in SQLite (`phew.db`) and are included in volume backups and Disaster Recovery backups (`BackupCoordinator`). They are not yet included in the portable application-level JSON ZIP export (`ZipBackupService`).

---

## 7. Home Assistant `rest_command` Example

```yaml
rest_command:
  phew_finance_add:
    url: "http://phew.ollhage.home:8081/api/voice/finance/add"
    method: POST
    content_type: "application/json"
    payload: >-
      {{
        {
          'amount': amount,
          'merchant': merchant | default(none),
          'merchantId': merchant_id | default(none),
          'date': date | default(none),
          'idempotencyKey': idempotency_key | default(none)
        } | reject('none') | to_json
      }}
    timeout: 10
```

---

## 8. `curl` Examples

### List active merchants

```bash
curl -s http://phew.ollhage.home:8081/api/voice/finance/merchants
```

### Register an expense by merchant name

```bash
curl -i -X POST http://phew.ollhage.home:8081/api/voice/finance/add \
  -H "Content-Type: application/json" \
  -d '{
    "amount": 649.50,
    "merchant": "Willys",
    "idempotencyKey": "jarvis-20261218-9f2c1a"
  }'
```

### Register an expense by confirmed `merchantId`

```bash
curl -i -X POST http://phew.ollhage.home:8081/api/voice/finance/add \
  -H "Content-Type: application/json" \
  -d '{
    "amount": 649.50,
    "merchantId": 12,
    "date": "2026-12-18",
    "idempotencyKey": "jarvis-20261218-9f2c1b"
  }'
```
