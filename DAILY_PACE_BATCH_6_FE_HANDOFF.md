# Daily Pace Batch 6 frontend handoff

Savings is live in Railway RemoteDevelopment. It records money a user saved elsewhere. Savings amounts do not enter the financial ledger, budgets, recorded funds, streak, or Pace Score. [Live API](https://daily-pace-backend-production.up.railway.app) · [Swagger](https://daily-pace-backend-production.up.railway.app/swagger) · [OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json) · [Savings screen design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF?node-id=2-950) · [Shared Daily Pace design](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF)

The Savings frame was inaccessible during local verification. Visual comparison on mobile and desktop is pending.

## Live verification

Railway deployed implementation commit `7587d3f44bee583002de5a0f2aa8f272529a0c93` in deployment `f6b2dc71-3556-4a48-8823-e44009f62eea`. All eight Savings operations passed authenticated smoke tests, including account isolation and concurrent submission retries. A disposable target reached `34.00` after an accepted late contribution and was marked completed late. The calendar returned `missed`, `partial`, and `missed` for the tested periods. The same fixture retained `85.00` in tracked net funds and `45.00` in its funded budget after recording savings. Disposable records were removed.

The Railway API passed browser-session and bearer-token checks. The Vercel `/api/web-session` URL still serves HTML. Configure the same-origin `/api/*` rewrite and verify session restoration from the actual frontend before enabling browser Savings. Reminder metadata is live. Scheduled and push delivery remain pending.

## Authentication and routes

Use the existing same-origin web session and send `X-CSRF-Token` on browser writes. Mobile uses the existing JWT bearer flow. Requests are account-scoped and sensitive responses are non-cacheable. [Web session handoff](DAILY_PACE_WEB_SESSION_FE_HANDOFF.md)

| Method and path | Successful response |
| --- | --- |
| `POST /api/savings/plans` | `201` with the plan and its detail URL in Location. An identical retry returns `200` with the same plan. |
| `GET /api/savings/plans` | `200` with `{items,page,pageSize,totalCount}`. Filters are `type`, `status`, and `currency`. |
| `GET /api/savings/plans/{id}` | `200` with the plan. |
| `POST /api/savings/plans/{id}/contributions` | `201` with the contribution and the owning plan URL in Location. An identical retry returns `200`. |
| `GET /api/savings/plans/{id}/contributions` | `200` with paginated contributions. Use inclusive `from` and `to` filters. |
| `GET /api/savings/plans/{id}/calendar` | `200` with days and recurring periods intersecting the selected inclusive range. |
| `PUT /api/savings/plans/{id}/reminder-time` | `200` with reminder metadata. Body is `{"reminderTime":"19:00"}`. |
| `GET /api/savings/summary?currency=NGN` | `200` with a currency-scoped overview. Omit currency to use the current account preference. |
| `GET /api/dashboard/summary` | Existing dashboard plus optional `savings` in `summaryCurrency`. Omitted when the account has no savings plans. |

Both paginated routes default to page 1 and page size 20, with a maximum size of 100. Plans sort by creation timestamp descending, then ID descending. Contributions sort by saved date, creation timestamp, then ID, all descending. `400` covers invalid values or query ranges, `401` expired or revoked authentication, `403` browser origin or CSRF rejection, `404` missing or foreign plans, and `409` a changed submission retry, a completed target, or a contribution that exceeds the tracked amount limit. Keep existing session refresh and retry behavior.

## Create and show a plan

```json
{
  "clientSubmissionId": "8ce65212-a269-4461-808f-96c8aaedfabf",
  "type": "target_based",
  "name": "New Laptop",
  "currency": "NGN",
  "targetAmount": 500000,
  "targetDate": "2027-05-31",
  "expectedContributionAmount": null,
  "startDate": "2026-12-16",
  "frequency": "daily",
  "initialSavedAmount": 0,
  "reminderTime": "19:00"
}
```

Types are `target_based` and `general`. Only target-based plans require a target amount. Frequencies are `daily`, `weekly`, `monthly`, and `flexible`. Trim names to at most 100 characters. New plans can start in the future. Use local ISO calendar dates, from year 1000 through 9998. A deadline must be on or after the start. Use uppercase NGN, USD, GBP, EUR, GHS, CAD, or ZAR. Send JSON decimal numbers with up to two fractional digits. The maximum amount per plan is `9999999999999999.99`. Opening savings can be zero. Request fields are strict. Plan fields are immutable except reminder time.

```json
{
  "id": "d60a2ef7-c523-4ff0-b12c-22e36cc1f97d",
  "clientSubmissionId": "8ce65212-a269-4461-808f-96c8aaedfabf",
  "type": "target_based",
  "name": "New Laptop",
  "currency": "NGN",
  "startDate": "2026-12-16",
  "frequency": "daily",
  "targetAmount": "500000.00",
  "targetDate": "2027-05-31",
  "expectedContributionAmount": null,
  "initialSavedAmount": "0.00",
  "totalSaved": "0.00",
  "contributionCount": 0,
  "status": "active",
  "remainingToTarget": "500000.00",
  "progressPercent": 0,
  "completedOn": null,
  "daysRemaining": 166,
  "deadlinePassed": false,
  "completedLate": false,
  "suggestedContribution": "2994.02",
  "remainingScheduledPeriods": 167,
  "reminder": {
    "enabled": true,
    "allowedByPreferences": true,
    "localTime": "19:00",
    "timezone": "Africa/Lagos",
    "state": "pending",
    "dueDate": "2026-12-16",
    "dueAt": "2026-12-16T18:00:00+00:00",
    "eligibleNow": false,
    "currentPeriod": {"start":"2026-12-16","end":"2026-12-16","saved":"0.00","outcome":"pending"},
    "lastClosedPeriod": null
  },
  "createdAt": "2026-12-16T12:30:00Z"
}
```

- Status is `upcoming`, `active`, `overdue`, `completed`, or `completed_late`. An unfinished target with a passed deadline accepts contributions and keeps its original deadline. Completion uses the latest saved contribution date in the total at the moment the target is reached. It is then fixed. An opening amount that reaches the target completes it at the start date.
- `totalSaved` includes opening savings once. Opening savings satisfy no period and add no contribution-history row. `remainingToTarget` bottoms out at zero. The actual total and percentage can exceed the target. Cap the width of a progress bar at 100% and preserve the actual figure.
- A targetless plan has null target progress, remaining, and suggestions. An optional deadline on such a plan ends its recurring calendar schedule without closing the plan or marking a monetary goal overdue.
- `daysRemaining` measures local calendar days until the inclusive deadline, with zero on and after that date. The suggestion divides remaining money across the current and future scheduled periods through the deadline, rounding upward to a minor unit. It is advisory and remains separate from the expected contribution.

## Record contributions and read the calendar

Use `{"clientSubmissionId":"00529940-8ddd-4ce1-ae89-12f47ef045d7","amount":1000,"contributionDate":"2026-12-16","notes":null}` on the plan contribution route. The response has `id`, `planId`, `clientSubmissionId`, `amount` as a two-decimal string, `contributionDate`, `notes`, and UTC `createdAt`. Dates must be between the saved start and the user's current local date. Notes are optional and trimmed to 500 characters. Use a new submission ID per distinct contribution, even on the same date. Completion allows the crossing contribution in full. Subsequent new contributions to a completed target return `409`. Accidental contributions remain visible in history. Adjustment and cancellation are pending product decisions.

The calendar defaults to the current local month, with a maximum range of 93 dates. The response is `{from,to,localDate,timezone,days,periods}`. A day is `{date,saved,contributionCount,state}` with `recorded`, `neutral`, or `upcoming`. A period has `{start,end,saved,outcome}` and summarizes its full window even if the requested range clips the display.

Daily periods start on the plan start date. Weekly windows are seven local dates from that anchor. Monthly windows use the original start day and clamp to the end of short months without drifting. A deadline or completion clips the final period. Flexible plans have no recurring periods, including when an expected amount is present. A closed empty period is `missed`, a positive amount below the expectation is `partial`, equality is `completed`, and above expectation is `exceeded`. Any positive amount qualifies when no expectation exists. An empty open period is `pending`, and an empty future period is `upcoming`. Valid backdated contributions recalculate prior period outcomes. Saved dates and period keys stay fixed when timezone changes.

## Reminders and overview

Reminders start enabled and default to `19:00`. The due time is on the last local date of a scheduled period. `allowedByPreferences` reflects the account's master notification and savings reminder preferences. `eligibleNow` means the current due time has arrived, the local due date is still current, preferences allow it, and the period is unsatisfied. A satisfied period exposes the next eligible due date when available. Completed, flexible, or ended schedules have no routine reminder. A timezone change updates future UTC due times. A nonexistent local reminder time moves to the first valid instant and a repeated time uses the earlier instant.

The overview fields are `currency`, `totalSaved`, `initialSaved`, `contributions`, `planCount`, `activeCount`, `upcomingCount`, `overdueCount`, `completedCount`, and `otherCurrenciesPresent`. Completed count includes late completions. Dashboard savings follows its existing summary currency, which can differ from the account preference. No currency conversion occurs.

Actual scheduled and push delivery, device permission handling, milestones, and income and expense reminders are **Batch 7 pending**.

## Frontend acceptance

- Show exactly two savings types and conditionally require the target amount. Show opening savings separately and keep targetless progress unavailable.
- Provide record-contribution, history, calendar and reminder-time controls on mobile and desktop. Preserve dashboard-only mobile navigation and use back navigation for Savings details.
- Refresh list, details, contribution history, calendar and dashboard after a contribution. Refresh reminders after a reminder-time or timezone change. Retain submission IDs on retries and preserve form data on validation failures.
- Verify a savings-only account, a late completion, an open versus missed period, a flexible plan, expired sessions, and mobile bearer and browser CSRF behavior.
