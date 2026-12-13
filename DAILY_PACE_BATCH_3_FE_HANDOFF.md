# Daily Pace Batch 3 frontend handoff

## Environments

Batch 3 is live in Railway RemoteDevelopment. The backend rollout used commit 337dbfa6c60b6ef0386242c7fb3921e58a4bb29c and deployment 5d901059-7e0d-49c5-8548-8204919cb10b.

- [API base URL](https://daily-pace-backend-production.up.railway.app)
- [Swagger](https://daily-pace-backend-production.up.railway.app/swagger)
- [OpenAPI JSON](https://daily-pace-backend-production.up.railway.app/openapi/v1.json)
- [Dashboard summary](https://daily-pace-backend-production.up.railway.app/api/dashboard/summary)
- [Local Swagger](https://localhost:7209/swagger)

Send bearer authorization with each request and JSON content type with writes. Use saved local dates as calendar strings and handle timestamps as UTC. The dashboard summary is private and non-cacheable.

## Financial Management Batch 3

The following Batch 3 contracts are available on the live API. Send `Authorization: Bearer <accessToken>` on every request. [Budget screen design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF?node-id=2-627) · [Desktop dashboard design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF?node-id=2-2) · [Mobile dashboard design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF?node-id=2-1510)

### Monthly budgets

| Method | Route | Success |
| --- | --- | --- |
| POST | `/api/budgets` | `201` with the record and `Location`, or `200` for an identical submission retry |
| GET | `/api/budgets?month=2026-12&currency=NGN&page=1&pageSize=20` | `200` with `{items,page,pageSize,totalCount}`. All filters are optional. Page starts at 1 and page size is 1–100. |
| GET | `/api/budgets/{id}` | `200` with the record, including archived records |
| PUT | `/api/budgets/{id}` | `200` with the record and any scheduled amount change |
| DELETE | `/api/budgets/{id}` | `204`. An archive retains the record and prior allowance history. An already archived budget also returns `204`. |

**Create request**

```json
{
  "clientSubmissionId": "a7796fe0-a15c-4d83-a67c-97ec5c844fd3",
  "month": "2026-12",
  "currency": "NGN",
  "amount": 150000.00
}
```

Use a fresh UUID per budget. Retry the same original payload to retrieve the same budget. A duplicate month and currency, a changed submission, or reuse of an archived submission returns `409`. Month is fixed at creation, uses `YYYY-MM`, and must be a current or future local month in years 1000–9998. Currency is fixed at creation and must be one of `NGN`, `USD`, `GBP`, `EUR`, `GHS`, `CAD`, or `ZAR`. Send amounts as positive JSON numbers fitting `DECIMAL(18,2)`. The PUT body is `{"amount":175000.00}`. Unexpected fields return `400`.

**Response with a scheduled update**

```json
{
  "id": "453e7faa-487c-4a1e-9a73-b3ca34c5ad20",
  "month": "2026-12",
  "currency": "NGN",
  "amount": "150000.00",
  "spent": "42000.00",
  "remaining": "108000.00",
  "usedPercent": 28,
  "status": "active",
  "createdAt": "2026-12-13T11:00:00Z",
  "updatedAt": "2026-12-13T12:00:00Z",
  "effectiveOn": "2026-12-13",
  "pending": { "amount": "175000.00", "effectiveOn": "2026-12-14" },
  "archivedOn": null
}
```

Statuses are `planned` before the first effective date, `active` during the effective month, `completed` after the month, and `archived` once an archive is requested. `archivedOn` is the date the budget stops contributing to allowance evaluation. A current-month archive takes effect on the next local day. A future-month archive cancels the planned budget from its first day. Archived budgets cannot be edited, and completed budgets are read-only. `pending` is null unless an active budget has a scheduled amount change. To keep daily targets stable, a replacement for an archived current-month budget or a budget covering an already configured allowance starts the next local day. If that leaves no applicable day in the requested month, the change returns `400`.

Budget spending is all visible expenses in its saved month and currency, independent of income or selected source. `remaining` may be negative. Expense and income tracking continue without a budget. Amounts in budget responses are two-decimal strings, and percentages are numbers rounded to two places away from zero.

### Daily allowances

| Method | Route | Success |
| --- | --- | --- |
| GET | `/api/allowances/settings` | `200` with `{current,pending}` |
| PUT | `/api/allowances/settings` | `200` with `{current,pending}` |
| GET | `/api/allowances/today` | `200` with the local day's allowance and spending |
| GET | `/api/allowances/history?from=2026-12-01&to=2026-12-13&currency=NGN` | `200` with `{items:[...]}`, chronological and including empty days |

Settings accept `{"mode":"manual","currency":"NGN","dailyAmount":5000.00,"rolloverEnabled":false}`, `{"mode":"automatic","currency":"NGN","dailyAmount":null,"rolloverEnabled":true}`, or `{"mode":"none","currency":null,"dailyAmount":null,"rolloverEnabled":false}`. Rollover defaults to false. A positive amount and currency are required for manual mode. Automatic requires a currency and an applicable budget at the effective date, otherwise it returns `409`. For none, omit or send null for both amount and currency and leave rollover off.

Each configuration has `mode`, `currency`, `dailyAmount` (a two-decimal string or null), `rolloverEnabled`, and `effectiveOn` (a date or null for the default). The response has `pending:null` when there is no scheduled change. First setup can apply today. Subsequent changes normally apply tomorrow in the saved time zone. A new change replaces a pending change on the same effective date, without resetting today's allowance. An already scheduled future date is retained if a timezone change shifts the local date back.

**Today's allowance and each history item**

```json
{
  "localDate": "2026-12-13",
  "currency": "NGN",
  "mode": "manual",
  "baseAllowance": "5000.00",
  "rolloverAmount": "0.00",
  "dailyLimit": "5000.00",
  "spent": "3500.00",
  "remaining": "1500.00",
  "usedPercent": 70,
  "rolloverEnabled": false
}
```

With no applicable allowance, base, carry, limit, remaining and percentage are null, and spending is still available. An automatic plan that runs out of budget can show a zero limit and null percentage. History accepts up to 93 inclusive dates ending no later than today. The defaults are the first of the ending month and today. Without a currency filter each day's configured currency is used, or the saved preference when none is configured. A currency filter shows spending in that currency and allowance values only where that day's configuration applies.

### Allocation, rollover and corrections

- Automatic targets divide the budget into the actual number of applicable calendar dates, including February 29 in a leap year. A first-of-month plan can spread the full budget over the month. A mid-month start or change freezes the remaining amount from the expenses recorded when the change was saved. Divide integer cents by the remaining day count and give the earliest dates one extra cent until the remainder is allocated. An overspent budget produces a zero base target.
- Each day starts with its configured base and can carry the prior day's positive unused limit once. For a matching budget, the result is capped at the budget less recorded spending before that day, so spending today does not shrink today's limit. Overspending can make remaining negative. It never creates negative carry.
- Rollover resets at a local calendar month boundary, on currency or budget changes, when disabled, or when an automatic target is recalculated from a new configuration snapshot. In manual mode without a budget, there is no monthly cap, but carry still resets each month. Changing currency or timezone does not move saved expense dates or convert money.
- Late records, edits, and deletions update actual spending and can recalculate the opening cap and carry later in the affected month. The configured base and automatic allocation inputs stay fixed. Prior-month corrections cannot carry into the current month. No background reset is needed.

### Dashboard and frontend acceptance

The existing dashboard uses the effective allowance currency when a limit is present, otherwise the saved preference. `today.dailyLimit` and `today.remaining` include the applicable allowance, and the seven `week[].dailyLimit` fields contain applicable historical limits in `summaryCurrency`, or null. Source balances stay independent even when the currencies differ. Pace, streak, and Pace Score remain null.

Place Budgets in the desktop sidebar and a Set Budget shortcut on the dashboard. On mobile, show bottom navigation and the central Add menu on the dashboard only. Secondary screens use a back arrow. Keep 16–20px between headings and main content and avoid unnecessary blank space. Link Preferences and Financial Categories directly from the dashboard. Expose setup from the dashboard financial card, with concise values and a clear no-allowance state. Render pending backend metrics only when the API supplies values. Display the scheduled effective date on both layouts. Use neutral copy for negative remaining balances. Leave loading, empty history, no budget, and unavailable allowance states distinct.

Reload settings, budget totals, and the dashboard after plan mutations, expense changes, preference changes, or local day rollover. Clear account data on logout or account switch. A `401` follows the existing session refresh flow. `404` covers missing or foreign budgets. Validation uses `400` and conflicts use `409`. Respect `Retry-After` if a request is throttled.

In local Swagger, authorize a verified test account. Record an expense without a budget, create a monthly budget, and enable automatic mode. Confirm the dashboard matches today's allowance. Change the amount or mode and verify the next effective date and preserved earlier base. Record a second currency and compare source balances and daily spending separately. Archive the budget and confirm the historical allowance still appears.

### UI states

- Loading: reserve room for real totals and disable duplicate submissions while a write is in flight.
- Empty: show the appropriate setup action. A recorded zero is displayed as zero, and a null allowance or pace value is unavailable.
- Success: refresh affected data and show the exact effective date for scheduled changes. Reuse the same submission UUID when retrying the same budget creation.
- Error: keep input intact for validation and retryable failures. Show field-level validation from the problem details errors property. On a 409, refresh the current budget or settings and explain the conflict. Respect Retry-After on throttling.
- Dashboard rendering: read today.spent, today.dailyLimit, today.remaining, summaryCurrency, localDate and week[].dailyLimit from the summary. Keep income-source balances in their own currency and display negative remaining values with neutral language. Leave unavailable pace, streak and score values empty until the API provides them.