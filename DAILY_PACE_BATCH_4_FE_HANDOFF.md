# Daily Pace Batch 4 frontend handoff

Batch 4 is live in Railway RemoteDevelopment. Backend commit `6e0bd61bac44e0793e74071b395ad9367577da3b` rolled out as deployment `8c5f4165-96fa-48f6-b89d-65e2658b74ce`.

- [Live API](https://daily-pace-backend-production.up.railway.app)
- [Live Swagger](https://daily-pace-backend-production.up.railway.app/swagger)
- [Live OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json)

- Local API: `https://localhost:7209`
- Local Swagger: `https://localhost:7209/swagger`
- Official design: [Daily Pace on Figma](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF/)

## Requests and responses

Send `Authorization: Bearer <accessToken>` on every request. All Batch 4 write routes have no request body. Account and session come from the bearer token. Dates are local calendar dates in `YYYY-MM-DD`. Timestamps are UTC ISO 8601. The dashboard uses `Cache-Control: private, no-store`.

| Method and route | Success | Errors |
| --- | --- | --- |
| `GET /api/dashboard/summary?incomeSourceId=<uuid>` | `200` with the existing dashboard contract and metrics below. The query parameter is optional. | `400` invalid ID, `401`, `404` missing or foreign source, `429` |
| `POST /api/dashboard/no-spend-days/today` | `200` with `{date,streak}`. Retrying the same local day does not add another confirmation. | `401`, `409` when visible expenses exist for today in any currency |
| `POST /api/notifications/sync` | `200` with `{"created":2}`. Checks current conditions and saves eligible in-app notifications. | `401` |
| `GET /api/notifications?page=1&pageSize=20&unreadOnly=false` | `200` with `{items,page,pageSize,hasMore}`, sorted newest first by timestamp then ID. | `400` invalid query, `401` |
| `PUT /api/notifications/{id}/read` | `204`, empty body. Repeated requests preserve the first read timestamp. | `401`, `404` missing or foreign notification |

All notification query parameters are optional. Page starts at 1, page size is 1–100, and unreadOnly is a boolean. On `400`, display field errors from validation ProblemDetails. On `401`, coordinate a single session refresh or return to sign-in. Honor `Retry-After` on `429` when supplied. Keep existing visible content on retryable network or server errors.

### Dashboard response and confirmation

The following fragments were captured from disposable accounts during live verification. The complete existing response still includes `asOf`, `localDate`, `timezone`, `summaryCurrency`, seven `week` entries, `recentExpenses` and nullable `selectedIncomeSource`. Money remains an exact two-decimal string in the applicable currency. Results below are from different requests.

```json
{
  "today": {
    "spent": "80.00",
    "otherCurrenciesPresent": false,
    "dailyLimit": "100.00",
    "remaining": "20.00",
    "pace": {"status":"approaching_limit","usedPercent":80,"targetPercent":100}
  }
}
```

```json
{"date":"2026-12-13","streak":{"days":6,"throughDate":"2026-12-13","longestDays":6,"todayQualified":true}}
```

The zero-limit account and the tracking-only score produced these dashboard fragments, respectively.

```json
{"today":{"spent":"0.00","otherCurrenciesPresent":false,"dailyLimit":"0.00","remaining":"0.00","pace":{"status":"limit_reached","usedPercent":null,"targetPercent":100}}}
```

```json
{"streak":{"days":5,"throughDate":"2026-12-12","longestDays":5,"todayQualified":false},"paceScore":{"value":71,"max":100}}
```

- Pace uses the effective daily allowance including rollover and the allowance currency. Below 80% is `on_track`, 80% to below 100% is `approaching_limit`, exactly 100% is `limit_reached`, and above 100% is `over_limit`. Classification uses exact decimal comparisons before displayed percent rounding. A zero limit gives `limit_reached` with zero spend or `over_limit` with positive spend, with a null percentage in both cases. The entire pace object is null without a limit.
- A visible expense in any currency or an explicit no-spend confirmation qualifies the saved date once. Income does not qualify a spending day. Only today can be confirmed through the API. Later entries may correct a confirmed day. A recorded confirmation remains a qualification after expenses are removed, while removing an expense-only day recomputes both streaks. A timezone change changes which date is today without moving saved dates. Previously saved dates temporarily ahead of today are excluded until the calendar catches up.
- `streak.days` is the run through today or yesterday. A missed completed day resets it. `throughDate` is the last qualifying date even when the current run is zero. `longestDays` covers the saved history and `todayQualified` tells the frontend whether today's requirement has been met. `streak` is null until a day qualifies. There is no separate adherence streak in this release.

### Pace Score

Use the most recent 28 completed local dates, starting no earlier than the account's local creation date. The score is null until there are at least seven eligible completed dates and five tracked dates in that window. Today's activity enters the score after local midnight.

| Component | Weight | Value from 0 to 1 |
| --- | ---: | --- |
| Tracking consistency | 55 | Tracked dates divided by eligible dates |
| Sustained tracking | 15 | Longest tracking run in the window divided by seven, capped at one |
| Daily adherence | 20 | Share of tracked dates with an applicable allowance whose matching-currency spending was at or below the limit. Omit if there were none. |
| Monthly adherence | 10 | Share of currencies with a budget effective at the close of the previous local month whose month spending was within that currency's budget. Omit if there was no such budget or no tracking during that month. |

The exact formula is `roundAwayFromZero(100 × sum(weight × component) / sum(applicable weights))`. For the live tracking-only example, five eligible tracked dates and a five-day run across a seven-day account window give `roundAwayFromZero(100 × (55 × 5/7 + 15 × 5/7) / 70) = 71`. Expense corrections can change the result. Income size never enters the calculation.

### Notification payload and delivery

```json
{
  "items": [{
    "id":"2867843d-0e43-483e-936f-d3fbd1d10993",
    "kind":"daily_approaching",
    "periodDate":"2026-12-13",
    "currency":"NGN",
    "milestone":null,
    "createdAt":"2026-12-13T10:00:00Z",
    "readAt":null
  }],
  "page":1,
  "pageSize":20,
  "hasMore":false
}
```

Kinds are `daily_approaching`, `daily_reached`, `daily_exceeded`, `monthly_approaching`, `monthly_reached`, `monthly_exceeded`, `remaining_balance`, and `streak_milestone`. Monthly periodDate is the first of the month. A milestone has null currency and a count of 3, 7, 14, 30, 60 or 90. Other kinds have null milestone. Read status is determined by readAt.

The master switch controls new notification creation. Approaching events use Approaching Limit Alert, reached/exceeded events use Overspending Alert, remaining reminders use Remaining Balance Reminder, and milestones use Spending Streak Reminder. A reminder is eligible after positive spending while below 80%. Each period and currency can generate at most one approaching event and one combined reached/exceeded event per scope. Remaining reminders are limited to one per local day and currency. A streak milestone is emitted once per account at the qualifying count. Existing notifications remain readable when preferences change. Past notifications record the observed event even after a correction. Sync only checks current conditions, so an event that appears and disappears between sync requests may never generate an alert. Delivery is in-app. Push, scheduled background delivery, and financial email are outside this batch.

## UI and refresh

- On desktop, place spending status and allowance beside the financial summary, show the streak with a flame and count, and render the Pace Score with an explanation of its inputs. Keep source balances separate from the allowance.
- On mobile, show the flame and count, available score, spending status, remaining allowance, and recent expenses with category icons. Use bottom navigation on the dashboard only, back arrows on secondary screens, and 16–20 px spacing between headings and main content. Link Preferences and Financial Categories directly from the dashboard.
- Show placeholders while loading, an action for empty tracking, an unavailable state for a null allowance or score, and actual zero only when returned. Use neutral overspending language and retain the negative sign. Use a retryable error state when network or server requests fail.
- After expense creation, editing or deletion, no-spend confirmation, budget or allowance changes, currency/timezone changes, preference changes, local midnight, and dashboard return after inactivity, refresh the dashboard and call notification sync. Then reload the inbox. Refresh unread state after marking an item read. Clear all account data on logout or account switch.
- In Swagger, sign in with a verified local test account, confirm a no-spend day, and inspect the streak. On a day with an allowance, record expenses at the pace thresholds, sync twice, and compare the inbox. Then mark an event read and query unread items.
