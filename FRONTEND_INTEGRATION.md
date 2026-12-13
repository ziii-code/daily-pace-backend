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

## Expenses

The five expense routes are available in the Railway remote-development API linked above. They require a bearer access token and an active session. For local testing, open `https://localhost:7209/swagger`.

| Method | Route | Request | Success |
| --- | --- | --- | --- |
| POST | `/api/expenses` | Create body below | `201` with expense and `Location`, or `200` for an identical retry |
| GET | `/api/expenses` | Optional filters and pagination below | `200` with `items`, `page`, `pageSize`, and `totalCount` |
| GET | `/api/expenses/{id}` | Expense UUID | `200` with expense |
| PUT | `/api/expenses/{id}` | Replace editable fields | `200` with updated expense |
| DELETE | `/api/expenses/{id}` | Expense UUID | `204` with an empty body |

**Create request**

```json
{
  "clientSubmissionId": "f29e9339-f4c1-4973-be98-adf648df4320",
  "categoryId": "c47e1000-62b7-47a1-8c14-000000000003",
  "amount": 1250.50,
  "currency": "NGN",
  "expenseDate": "2026-12-11",
  "paymentMethod": "card",
  "description": "Groceries",
  "notes": "Weekly shop"
}
```

Use a positive JSON number that fits `decimal(18,2)` and has no fractional value beyond two decimal places. Choose a currency from `NGN`, `USD`, `GBP`, `EUR`, `GHS`, `CAD`, and `ZAR`. The supported payment methods are `cash`, `card`, `bank_transfer`, `mobile_money`, and `other`. These values are case-sensitive. Recording expenses requires no budget, income entry, bank connection, or starting balance.

Send `expenseDate` as a local calendar date in `YYYY-MM-DD` format. Today is determined by the account's time zone. New or changed dates may be today or earlier, starting in year 1000. Later time zone changes leave saved dates intact. An active shared or caller-owned expense category can be selected. An archived category remains visible on existing expenses and can be retained when editing them.

For a new expense, generate a fresh `clientSubmissionId` before sending the request and reuse that ID and original payload on retry. A successful retry returns the same expense ID and its current representation, even after edits. Reusing the ID with different values, or after deletion, returns `409`. IDs are scoped to the authenticated account.

For PUT, send `categoryId`, `amount`, `expenseDate`, and `paymentMethod` along with optional `description` and `notes`. Omitted, null, and blank optional text clears the field. Text is trimmed and limited to 200 and 500 characters, respectively. Currency and submission ID are assigned on creation and are excluded from PUT. Changing the account currency preference leaves existing transaction currencies intact. Both write bodies reject extra fields.

**Expense response**

```json
{
  "id": "01987654-3210-4321-8765-012345678901",
  "clientSubmissionId": "f29e9339-f4c1-4973-be98-adf648df4320",
  "amount": 1250.50,
  "currency": "NGN",
  "expenseDate": "2026-12-11",
  "paymentMethod": "card",
  "description": "Groceries",
  "notes": "Weekly shop",
  "category": {
    "id": "c47e1000-62b7-47a1-8c14-000000000003",
    "name": "Groceries",
    "isArchived": false
  },
  "createdAt": "2026-12-12T09:00:00+00:00",
  "updatedAt": "2026-12-12T09:00:00+00:00"
}
```

For GET collection requests, filter by inclusive `from` and `to` dates, `categoryId`, `currency`, and `paymentMethod`. Use `search` for a substring of description or notes (maximum 100 characters after trimming). Filters are combined. For example, `GET /api/expenses?from=2026-12-01&to=2026-12-31&currency=NGN&search=groceries&page=1&pageSize=20`. Page numbers start at 1. Page size defaults to 20 and accepts 1–100. `totalCount` is the number of matching undeleted expenses before pagination. Results sort descending by expense date, creation time, then ID.

Validation errors return `400` with field-level ProblemDetails. Missing or expired authorization returns `401`. Missing, deleted, or other accounts' expenses return `404`. Deleting an expense hides it from reads and retains its submission ID.

**Manual Swagger check**

1. Sign in with a verified local account, authorize with the access token, and find an active expense category using `GET /api/categories?type=expense`.
2. Create an expense dated today or earlier in your account's time zone. Check `201` and open the returned `Location`.
3. Repeat the original POST and check `200` with the same expense ID. Change the amount while keeping the submission ID and check `409`.
4. Edit the amount and description using PUT. Check that the original currency is still present. Call the list endpoint with date, category, currency, and pagination filters.
5. If you used a custom category, archive it and check that the expense still returns its category with `isArchived: true`.
6. Delete the expense, then check that GET returns `404` and an original POST retry returns `409`. Repeat a protected call without the bearer token and check `401`.

## Dashboard summary

Phase 4.2.1 adds a read-only snapshot for the signed-in account. Send `GET /api/dashboard/summary` with `Authorization: Bearer <accessToken>`. The request has no body or account ID. A successful response returns `200 OK`, JSON, and `Cache-Control: private, no-store`. Continue using `GET /api/auth/me` for the user's name. [Live dashboard endpoint](https://daily-pace-backend-production.up.railway.app/api/dashboard/summary) · [Swagger](https://daily-pace-backend-production.up.railway.app/swagger) · [OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json)

**Example with spending**

```json
{
  "asOf": "2026-12-12T11:00:00Z",
  "localDate": "2026-12-12",
  "timezone": "Africa/Lagos",
  "summaryCurrency": "NGN",
  "today": {
    "spent": "3500.00",
    "otherCurrenciesPresent": true,
    "dailyLimit": null,
    "remaining": null,
    "pace": null
  },
  "streak": null,
  "paceScore": null,
  "week": [
    { "date": "2026-12-06", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-07", "spent": "1200.00", "dailyLimit": null },
    { "date": "2026-12-08", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-09", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-10", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-11", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-12", "spent": "3500.00", "dailyLimit": null }
  ],
  "recentExpenses": [
    {
      "id": "d60a2ef7-c523-4ff0-b12c-22e36cc1f97d",
      "amount": "3500.00",
      "currency": "NGN",
      "expenseDate": "2026-12-12",
      "createdAt": "2026-12-12T10:30:00Z",
      "description": "Lunch at work",
      "category": {
        "id": "c47e1000-62b7-47a1-8c14-000000000001",
        "name": "Food & Dining",
        "icon": "utensils",
        "color": "#9A3412",
        "isArchived": false
      }
    },
    {
      "id": "3a65291b-d39d-4ffd-854b-dafedd28b07c",
      "amount": "12.50",
      "currency": "USD",
      "expenseDate": "2026-12-12",
      "createdAt": "2026-12-12T09:00:00Z",
      "description": null,
      "category": {
        "id": "c47e1000-62b7-47a1-8c14-000000000003",
        "name": "Groceries",
        "icon": "shopping-basket",
        "color": "#166534",
        "isArchived": false
      }
    },
    {
      "id": "781de5b3-e1be-49e2-ab38-ea3c34dc91f8",
      "amount": "1200.00",
      "currency": "NGN",
      "expenseDate": "2026-12-07",
      "createdAt": "2026-12-07T14:30:00Z",
      "description": null,
      "category": {
        "id": "c47e1000-62b7-47a1-8c14-000000000001",
        "name": "Food & Dining",
        "icon": "utensils",
        "color": "#9A3412",
        "isArchived": false
      }
    }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `asOf` | UTC timestamp used for the snapshot. |
| `localDate`, `timezone` | Current local date and the account's saved IANA timezone. All calendar dates use `YYYY-MM-DD`. |
| `summaryCurrency` | The saved currency preference. Today and week total only expenses in this currency. Daily Pace performs no currency conversion. |
| `today.spent` | Sum of visible expenses with today's saved expense date in the summary currency. `otherCurrenciesPresent` flags any visible expense in a different currency on that date. |
| `week` | Seven local dates, oldest first. The final date and amount match `localDate` and `today.spent`. Empty days return `"0.00"`. |
| `recentExpenses` | Up to four visible expenses sorted by saved expense date, creation timestamp, and ID, all descending. Each keeps its original currency and category. `createdAt` represents when the expense was logged. When `description` is null, the UI can show the category name. Archived categories still appear on historical expenses. |
| `today.dailyLimit`, `today.remaining`, `today.pace`, `streak`, `paceScore`, `week[].dailyLimit` | Present and explicitly `null` in Phase 4.2.1. |

Money is returned as decimal strings with exactly two fractional digits. Use decimal-safe arithmetic for comparisons. Changing the timezone can change the current date and seven-day window. Each expense keeps its original saved date. Soft-deleted expenses are excluded from every field.

The nullable future shapes are `today.pace = {status, usedPercent, targetPercent}`, `streak = {days, throughDate}`, and `paceScore = {value, max}`. The approved pace statuses are `on_pace`, `slightly_ahead`, and `over_pace`. When a future budget module provides a remaining allowance, affordability checks compare against that allowance in the same currency. Until then, use the missing-allowance state.

**Empty dashboard**

```json
{
  "asOf": "2026-12-12T11:00:00Z",
  "localDate": "2026-12-12",
  "timezone": "Africa/Lagos",
  "summaryCurrency": "NGN",
  "today": { "spent": "0.00", "otherCurrenciesPresent": false, "dailyLimit": null, "remaining": null, "pace": null },
  "streak": null,
  "paceScore": null,
  "week": [
    { "date": "2026-12-06", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-07", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-08", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-09", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-10", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-11", "spent": "0.00", "dailyLimit": null },
    { "date": "2026-12-12", "spent": "0.00", "dailyLimit": null }
  ],
  "recentExpenses": []
}
```

**Refresh and errors**

- Refresh after a successful expense create, edit, or delete, a currency or timezone preference change, a future budget or allowance change, a return to a stale dashboard, or a local date rollover.
- Clear account-scoped data on logout or account switch. Distinguish loading, empty history, zero spending, missing allowance, unavailable pace metrics, and retryable errors.
- For `401`, use the existing coordinated session refresh. For `429`, respect `Retry-After` when supplied. Network errors and transient `5xx` should allow retry.
- Keep using the expense API for edits and full history. Quick-add requires an active expense category ID.

**Manual Swagger check**

1. Open Railway Swagger using the link above. For local testing, run `dotnet run --project Pace.Api --launch-profile https` and open `https://localhost:7209/swagger`.
2. Call `GET /api/dashboard/summary` without authorization and check `401`. Sign in as a verified fictional test account and authorize with the returned access token.
3. Call the summary and inspect `Cache-Control`, the seven dates, the saved time zone and currency, and the explicit null values.
4. Record expenses in two currencies using active expense categories. Refresh and confirm that only the preferred currency contributes to the totals, while recent expenses preserve both currencies.
5. Edit and delete an expense, change currency and timezone, and refresh after each action. Check the totals, date window, and recent records. Archive a custom category used by an expense and confirm the historical expense still shows that category.

## Income

Phase 4.3 is available on Railway. All five routes require `Authorization: Bearer <accessToken>` and an active session. The API resolves ownership from the session. Recording income is optional. An income record tracks money received and has no effect on the dashboard spending totals, allowance, or any bank balance. [Live income API](https://daily-pace-backend-production.up.railway.app/api/incomes) · [Swagger](https://daily-pace-backend-production.up.railway.app/swagger)

| Method | Route | Request | Success |
| --- | --- | --- | --- |
| POST | `/api/incomes` | Create body below | `201` with the record and `Location`, or `200` for an identical retry |
| GET | `/api/incomes` | Optional filters and pagination | `200` with `items`, `page`, `pageSize`, and `totalCount` |
| GET | `/api/incomes/{id}` | Income UUID | `200` with the record |
| PUT | `/api/incomes/{id}` | Replace editable fields | `200` with the updated record |
| DELETE | `/api/incomes/{id}` | Income UUID | `204` with an empty body |

**Create request**

```json
{
  "clientSubmissionId": "b9c0466b-2ad7-4c19-a37b-a89ed1873204",
  "categoryId": "c47e1000-62b7-47a1-8c14-000000000101",
  "amount": 250000.00,
  "currency": "NGN",
  "incomeDate": "2026-12-12",
  "paymentMethod": "bank_transfer",
  "description": "December salary",
  "notes": "Monthly salary payment"
}
```

**Income response**

```json
{
  "id": "01987654-3210-4321-8765-012345678901",
  "clientSubmissionId": "b9c0466b-2ad7-4c19-a37b-a89ed1873204",
  "amount": 250000.00,
  "currency": "NGN",
  "incomeDate": "2026-12-12",
  "paymentMethod": "bank_transfer",
  "description": "December salary",
  "notes": "Monthly salary payment",
  "category": { "id": "c47e1000-62b7-47a1-8c14-000000000101", "name": "Salary", "isArchived": false },
  "createdAt": "2026-12-12T11:00:00+00:00",
  "updatedAt": "2026-12-12T11:00:00+00:00"
}
```

- Send `amount` as a positive JSON number that fits `DECIMAL(18,2)`. The response uses a JSON number, matching the expense API. Supported currencies are `NGN`, `USD`, `GBP`, `EUR`, `GHS`, `CAD`, and `ZAR`. Supported payment methods are `cash`, `card`, `bank_transfer`, `mobile_money`, and `other`. Both lists are case-sensitive.
- Use a visible, active shared or caller-owned income category for each new record. Historical records retain archived categories. Updates can retain an existing archived category or move to another active income category.
- Send `incomeDate` as `YYYY-MM-DD`, starting in year 1000. The server checks new or changed dates against today in the user's saved time zone. Preference changes leave existing dates and currencies intact.
- PUT accepts `categoryId`, `amount`, `incomeDate`, `paymentMethod`, and optional `description` and `notes`. It excludes `currency` and `clientSubmissionId`. Both requests reject extra JSON fields. Optional text is trimmed and capped at 200 and 500 characters. Blank, omitted, or null optional text is saved as null.
- Reuse the original submission UUID and payload when retrying the same POST. An identical retry returns the current record and the same ID. Changed input or a submission UUID tied to a deleted record returns `409`. Concurrent identical submissions create one record. Submission IDs are scoped to the account and to income.

List filters are inclusive `from` and `to`, `categoryId`, `currency`, `paymentMethod`, and `search`. Search matches a substring in description or notes, up to 100 characters after trimming. Filters combine. The default page is 1 with 20 items, and `pageSize` accepts 1–100. `totalCount` is the filtered count before pagination. Results sort descending by income date, creation time, then ID. For example, `GET /api/incomes?from=2026-12-01&currency=NGN&search=salary&page=1&pageSize=20`.

Validation errors return `400` with field-level ProblemDetails. Missing, invalid, expired, or revoked authentication returns `401`. Missing, deleted, or other accounts' records return `404`. Deletion hides the record and retains its submission UUID.

**Manual Swagger check**

1. Open local Swagger at `https://localhost:7209/swagger`. Sign in with a verified fictional test account, then authorize with its bearer token.
2. Find an active income category with `GET /api/categories?type=income`. Submit the example with a fresh submission UUID and a date no later than today in the account's time zone.
3. Follow the `Location` from the `201` response. Repeat the original POST for `200`, then change the amount with the same submission UUID and confirm `409`.
4. Update the record, list with filters, and confirm the original currency remains. If using a custom category, archive it and confirm the existing record still shows the archived category.
5. Delete the record and confirm that GET returns `404`, an original POST retry returns `409`, and a protected request without the token returns `401`.

## Financial Management Batch 2

These contracts are available in the Railway remote-development API. Each route requires `Authorization: Bearer <accessToken>` and an active session. [Live Swagger](https://daily-pace-backend-production.up.railway.app/swagger) · [OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json) · [Official Daily Pace Figma design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF)

### Income sources and allocations

- Income POST and PUT accept an optional `sourceName`, such as `"Daniel"`. The server trims it, treats blank values as null, and limits it to 100 characters. Omitting it on PUT keeps the stored value. Explicit null clears it.
- Income responses include `sourceName` and `label`. The label uses `"<category> from <sourceName>"` when a payer is present, otherwise the description or category name.
- Expense POST and PUT accept `incomeSourceId` as a UUID or null. Expense detail, history, and dashboard recent expenses return the same field. Omitting it on PUT keeps an existing allocation. Explicit null removes it. Allocation is optional. A selected source must be active, belong to the same account, use the same currency, and be dated on or before the expense.
- Source balances use active allocated expenses. A tracked balance can be negative. Deleting a source with active allocations or moving its date after an allocated expense returns `409`. A soft-deleted expense no longer affects the balance.
- Submission UUIDs still support identical retries by old clients. A non-null new field becomes part of the create payload comparison. Changing that original input returns `409`, even if the record was edited later.

`GET /api/incomes/sources?currency=NGN&page=1&pageSize=20` lists active sources using `{items,page,pageSize,totalCount}`. Currency is optional. Page defaults to 1 and page size to 20, with a maximum of 100. Results sort by income date, creation time, and ID descending. `GET /api/incomes/{id}/summary` returns a single source. Missing, deleted, or foreign source IDs return `404`. Amounts are exact two-decimal strings.

```json
{
  "incomeId": "b9c0466b-2ad7-4c19-a37b-a89ed1873204",
  "label": "Gift from Daniel",
  "sourceName": "Daniel",
  "incomeAmount": "10000.00",
  "allocatedSpent": "3500.00",
  "remaining": "6500.00",
  "currency": "NGN",
  "incomeDate": "2026-12-12",
  "expenseCount": 1
}
```

`GET /api/dashboard/summary?incomeSourceId=<uuid>` adds `selectedIncomeSource` in that same shape. With no selection it is null, and an unavailable selection returns `404`. Source spending stays separate from `today.spent` and `week[].spent`. The original allowance and pace fields remain null.

### Transactions

`GET /api/transactions` returns `{items,page,pageSize,totalCount}`. Optional query parameters are `type` (`income` or `expense`), inclusive `from` and `to`, `categoryId`, `currency`, `paymentMethod`, `incomeSourceId`, `search`, `page`, and `pageSize`. Date format is `YYYY-MM-DD`. A source filter selects allocated expenses. Search matches description, notes, and payer name where available, with a limit of 100 trimmed characters. Page defaults to 1, and the default size of 20 can be increased to 100.

```json
{
  "items": [{
    "id": "7fd83229-62fb-4640-8ca0-18afa3d09f39",
    "type": "expense",
    "amount": 3500.00,
    "currency": "NGN",
    "transactionDate": "2026-12-12",
    "paymentMethod": "cash",
    "description": "Lunch",
    "notes": null,
    "category": {
      "id": "c47e1000-62b7-47a1-8c14-000000000001",
      "name": "Food & Dining",
      "icon": "utensils",
      "color": "#9A3412",
      "isArchived": false
    },
    "incomeSourceId": "b9c0466b-2ad7-4c19-a37b-a89ed1873204",
    "incomeSourceLabel": "Gift from Daniel",
    "sourceName": null,
    "createdAt": "2026-12-12T11:00:00Z",
    "updatedAt": "2026-12-12T11:00:00Z"
  }],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

Amounts are positive JSON numbers. Use `type` for the display sign and the pair `(type,id)` for identity and edit navigation. Income rows expose their optional `sourceName` and return null allocation fields. Results sort by date and creation time descending, type ascending, then ID descending. Archived categories remain visible on historical entries. Mutations still go through the income and expense APIs.

### Insights

All three endpoints take optional `from`, `to`, and `currency`. Each missing date bound defaults independently to the first day of the current local month or today. Missing currency uses the saved preference. Ranges are inclusive. Daily trends allow at most 366 days and 366 buckets. Monthly trends, summary, and category summary allow at most 731 days. Monthly trends return at most 25 buckets. Daily and monthly trends include zero-activity periods, ordered oldest first. Partial months are clipped to the requested bounds.

- `GET /api/finances/summary` returns `{from,to,currency,timezone,totalIncome,totalExpenses,netRecordedAmount,incomeCount,expenseCount,otherCurrenciesPresent}`. Counts and totals use only the selected currency. The mixed-currency flag covers both transaction types across the requested dates. A negative net is valid.
- `GET /api/finances/categories/summary` also accepts `type` (defaults to `expense`). It returns `{currency,type,total,items}`, with items `{categoryId,name,icon,color,isArchived,amount,percentage,transactionCount}` sorted by amount descending then category ID ascending. Percentages are numeric, rounded to two places away from zero. Rounded percentages can sum to a value other than 100. With no activity the total is `"0.00"` and items is empty.
- `GET /api/finances/trends` also accepts `interval=day` or `month` (defaults to `day`). It returns `{from,to,currency,timezone,interval,items}`, with items `{periodStart,periodEnd,totalIncome,totalExpenses,netRecordedAmount}`.

Analytics amounts are strings with exactly two fractional digits. For example, income `"10000.00"` and expenses `"3500.00"` yield net `"6500.00"`. Amounts and dates come from recorded transactions, so changing the display preferences never changes historical amounts or dates. These are tracked figures and do not represent a bank balance.

### Frontend behavior and acceptance

- **Dashboard:** Show the selected source's original amount, allocated spend, and tracked remainder separately from daily spending and future budget widgets. Keep the no-selection state until the user picks a source.
- **Add income and expense:** Show an optional sender field for income. For expenses, the optional source selector should display currency and tracked remainder. Filter it by the expense currency and indicate if a selected source conflicts with the expense date. Keep unallocated spending available.
- **Transactions and insights:** Keep filters and pagination usable on narrow screens. Make row edit controls and source selection accessible on mobile. Use textual totals alongside charts and retain category names when icons cannot be shown.
- Refresh sources, transactions, dashboard, and insights after relevant creates, edits, deletes, allocation changes, and currency or timezone changes. Refresh when local dates roll over. Clear cached account data on logout or switch.
- Distinguish loading, empty history, zero activity, no selected source, unavailable budget metrics, and retryable errors. Use existing session refresh for `401`. Respect `Retry-After` on `429` when supplied. Validation failures return `400` with problem details, absent or foreign resources return `404`, and write conflicts return `409`.

In local Swagger, authorize with a verified test account. Create a source, allocate an expense above its amount, and confirm a negative remainder. Try removing the source with the expense still allocated, then unassign it using explicit null and retry. Confirm combined history ordering and both transaction edit routes. Change the summary currency and compare daily and monthly trends, including an empty period. Confirm the dashboard's daily totals stay independent of source selection.
