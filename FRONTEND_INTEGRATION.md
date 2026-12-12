# Daily Pace frontend integration

Use the [Railway remote-development API](https://daily-pace-backend-production.up.railway.app) for frontend integration. The deployed contract is available in [Swagger](https://daily-pace-backend-production.up.railway.app/swagger) and the [OpenAPI document](https://daily-pace-backend-production.up.railway.app/openapi/v1.json).

Send `Authorization: Bearer <access-token>` with preference calls. The API uses the authenticated account and active session. Reload the full preferences after login with `GET /api/users/me/preferences`.

| Endpoint | Request | Success response |
| --- | --- | --- |
| `GET /api/users/me/preferences` | No body | Full preferences |
| `PUT /api/users/me/preferences/theme` | `{"theme":"dark"}` | `{"theme":"dark"}` |
| `PUT /api/users/me/preferences/notifications` | All twelve existing notification booleans | Full preferences |
| `PUT /api/users/me/preferences/currency` | `{"currency":"USD"}` | Full preferences |
| `PUT /api/users/me/preferences/timezone` | `{"timezone":"America/New_York"}` | Full preferences |

Full preferences include `theme`, `currency`, `timezone` and the existing `notifications` object. Every success in the table returns HTTP 200. A validation failure returns HTTP 400 with field errors in ProblemDetails. An invalid bearer token or inactive session returns HTTP 401. Send only the field listed for each single-preference update.

Currency defaults to `NGN`. The supported codes are `NGN`, `USD`, `GBP`, `EUR`, `GHS`, `CAD`, and `ZAR`. Send the uppercase code. This is a display preference. Future records will retain their original currency when the preference changes.

Time zone defaults to `Africa/Lagos`. Send case-sensitive IANA names such as `Europe/London` or `America/New_York`. Use a time zone identifier when displaying or grouping UTC timestamps. Offsets change with daylight saving and historical rules.

## Manual Swagger check

1. Run `dotnet run --project Pace.Api --launch-profile https` and open `https://localhost:7209/swagger`.
2. Sign in with a verified local test account and paste its access token into **Authorize**.
3. Call **GET** to inspect the current preferences. A fresh account starts with `NGN` and `Africa/Lagos`.
4. Update currency to `USD` and time zone to `America/New_York`. Confirm that both appear in **GET** and that theme and notifications retain their prior values.
5. Try `{"currency":"usd"}`, `{"timezone":"+01:00"}`, or a body with an extra field. Confirm HTTP 400. Clear authorization or revoke the session and confirm HTTP 401.

For a remote check, use the Railway Swagger URL and a dedicated test account. Local and Railway sessions are separate.

## Financial categories

Use the Railway remote-development API and Swagger links above for the Phase 4.1 financial category routes.

Send a bearer access token on all six routes. The API uses the signed-in account to resolve ownership.

| Method | Route | Request | Success |
| --- | --- | --- | --- |
| GET | `/api/categories` | Optional `type=income` or `type=expense` and `includeArchived=true` | `200` with an array of categories |
| GET | `/api/categories/{id}` | Category UUID | `200` with the category |
| POST | `/api/categories` | `{"name":"Cinema","type":"expense","icon":"film","color":"#5B21B6"}` | `201` with the category and its `Location` header |
| PUT | `/api/categories/{id}` | `{"name":"Movie Night","icon":"film","color":"#1E40AF"}` | `200` with the updated category |
| PATCH | `/api/categories/{id}/archive` | No body | `200` with `isArchived: true` |
| PATCH | `/api/categories/{id}/restore` | No body | `200` with `isArchived: false` |

```json
{
  "id": "01987654-3210-4321-8765-012345678901",
  "name": "Cinema",
  "type": "expense",
  "icon": "film",
  "color": "#5B21B6",
  "isSystem": false,
  "isArchived": false,
  "createdAt": "2026-12-12T12:00:00+00:00",
  "updatedAt": "2026-12-12T12:00:00+00:00"
}
```

Lists contain system categories and the current account's categories, ordered by type, normalized name and ID. Archived categories are hidden by default. An owner can fetch their archived category directly. Archive and restore are idempotent and preserve the category ID. Archived names remain reserved.

Names are trimmed and must contain 1–60 characters after trimming. Name matching is case-insensitive within an account and type. A shared name is reserved for the same type. Send `income` or `expense` exactly and a `#RRGGBB` color. The API returns uppercase hexadecimal digits. The update body accepts only `name`, `icon`, and `color`. Ownership and category type cannot be changed.

- `400` returns validation problem details for invalid fields, unknown JSON properties, or invalid filters.
- `401` means a missing or invalid bearer token or an inactive session.
- `403` means a system category cannot be modified.
- `404` means the category does not exist or is private to someone else.
- `409` means another category of that type already uses the name.

**Supported icons**

`utensils`, `bus`, `shopping-basket`, `fuel`, `smartphone`, `house`, `zap`, `heart-pulse`, `graduation-cap`, `shopping-bag`, `film`, `heart-handshake`, `users`, `repeat`, `plane`, `credit-card`, `sparkles`, `ellipsis`, `briefcase`, `store`, `laptop`, `wallet`, `gift`, `trending-up`, `star`, `undo-2`, `coins`, `tag`.

**Default expense categories**

Food & Dining, Transportation, Groceries, Fuel, Airtime & Data, Housing & Rent, Utilities, Healthcare, Education, Shopping, Entertainment, Giving & Donations, Family & Support, Subscriptions, Travel, Debt Repayment, Personal Care, Other Expenses.

**Default income categories**

Salary, Business Income, Freelance, Allowance, Gifts, Investment Returns, Bonus, Refunds, Other Income.

**Manual Swagger check**

1. Open Railway Swagger using the link above. For local testing, start the HTTPS launch profile and open `https://localhost:7209/swagger`. Sign in as a verified test user and authorize with the access token.
2. List categories and check the `expense` and `income` filters. Create a private expense category, open its `Location`, and rename it.
3. Attempt a case-only duplicate for the same type and confirm `409`. Attempt to archive a system category and confirm `403`.
4. Archive the private category twice, then list with and without `includeArchived=true`. Restore it twice and confirm that its ID stays the same.
5. Sign in as another account and confirm its attempts to read or change the private category return `404`. Revoke the original session and confirm requests with that token return `401`.
