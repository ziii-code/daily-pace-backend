# Daily Pace funded budgets frontend handoff

Batch 5 is live on Railway. Backend commit `1e07f19f141807fa87e89c5cc307ae4c5ef98cce` rolled out as deployment `91fb237d-f580-4105-bcf8-4cd3d7870b1a`. [Railway API](https://daily-pace-backend-production.up.railway.app) · [OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json)

Use the web client’s same-origin `/api` route and send `X-CSRF-Token` on cookie-authenticated writes. Mobile continues to use `Authorization: Bearer <accessToken>`. Cookie authentication passed directly against Railway. The deployed Vercel session path still returned HTML with HTTP 200 during verification. The same-origin rewrite and browser acceptance checks remain pending. [Web session handoff](DAILY_PACE_WEB_SESSION_FE_HANDOFF.md) · [Official Daily Pace designs](https://www.figma.com/design/d1ZgoaP7apLKQQfkyayiOF)

## Pick a funding source

Use `GET /api/incomes/sources` for income records, and `GET /api/opening-funds?page=1&pageSize=20` for money the user already had. Page responses contain `items`, `page`, `pageSize`, and `totalCount`. Exclude archived opening funds from the selector and show the effective date, currency, and unallocated amount. Income source list and detail responses add `reserved` and `unallocated` while preserving their existing source labels and fields.

| Method | Route | Result |
| --- | --- | --- |
| GET | `/api/funding-sources/{kind}/{id}` | Typed balance for an owned income or opening-funds record |
| GET | `/api/opening-funds/{id}` | Opening-funds balance, including archived records |
| POST | `/api/opening-funds` | `201` with the balance and Location, or `200` on identical submission retry |
| PUT | `/api/opening-funds/{id}` | `200` with corrected label, amount and effective date |
| DELETE | `/api/opening-funds/{id}` | `204` after archive, including a repeat |

```json
{
  "clientSubmissionId": "1b9d6ae3-3bee-49b0-82f7-442ecd163aa1",
  "label": "Cash already on hand",
  "currency": "NGN",
  "amount": 20000.00,
  "effectiveOn": "2026-12-16"
}
```

The update body contains `label`, `amount`, and `effectiveOn`. Currency is fixed. Labels are trimmed and limited to 100 characters. Effective dates run from the API’s earliest transaction date through today in the saved timezone. Amounts are positive JSON decimals with up to two fractional digits in a supported currency. Existing dependencies can block date changes and archive. An amount correction cannot increase an unfunded reservation. Changing an original create payload with the same submission ID returns `409`.

```json
{
  "source": {"kind":"openingFunds","id":"ca873395-ca7c-4632-a39e-a5d63e6b6a5b"},
  "label":"Cash already on hand",
  "currency":"NGN",
  "effectiveOn":"2026-12-16",
  "amount":"20000.00",
  "spent":"0.00",
  "remaining":"20000.00",
  "reserved":"0.00",
  "unallocated":"20000.00",
  "archived":false
}
```

Kinds are exactly `income` and `openingFunds`. Opening funds are separate from received income and excluded from income analytics and transactions. Show an explanation before users record opening funds so they can distinguish them from money already recorded as income.

## Create and manage funded budgets

```http
POST /api/budgets/funded
```

```json
{
  "clientSubmissionId": "59e8952b-8841-4383-8b9a-c35fe95e118e",
  "name": "December Living Expenses",
  "month": "2026-12",
  "currency": "NGN",
  "amount": 150000.00,
  "fundingSource": {"kind":"income","id":"128e976c-1504-44e7-8bc2-64ee653fa6b2"}
}
```

Success is `201`, or `200` for an exact retry. Existing budget list, detail, amount update and archive routes use the same response. New fields are `name`, `fundingMode` (`funded` or `legacy`), `funding` (the typed balance above), and `reserved` (the budget’s unused commitment). Existing `amount`, `spent`, `remaining`, `usedPercent`, `status`, `effectiveOn`, `pending` and `archivedOn` retain their types. Pending revisions have `amount` and `effectiveOn`. Use `PUT /api/budgets/{id}` with `{"amount":160000.00}` and `DELETE /api/budgets/{id}` to archive.

The source must belong to the account, match the currency, and be effective by the budget start. Its identity is fixed. One unarchived budget is allowed per month and currency. The existing local effective-date rules still apply. A pending increase reserves extra funds immediately. A decrease releases funds on its effective date. Closing releases unused reservation immediately, preserves expense attribution, and rejects new charges. A date-valid edit can retain an existing historical charge. A completed month accepts historical edits to existing charges only. Legacy clients retain `POST /api/budgets` for tracking plans, and their existing records and revisions retain legacy spending rules. New clients use the funded route.

Funds are reservations, and they do not create an expense. Use the source's `unallocated` as the capacity available to reserve. A `409` on create or update means the source or requested amount is unavailable, or the month or submission already conflicts. Reload source and budget details before asking the user to retry.

## Add or edit an expense

Existing `/api/expenses` create and update bodies accept one non-null target from `budgetId`, `incomeSourceId`, or `openingFundsId`. Currency, date, category, amount and other existing expense fields retain their contracts. For example, a create can send:

```json
{
  "clientSubmissionId":"5a8136e7-66f8-4f7c-abae-e85ac2eb7e3e",
  "categoryId":"9654efdd-92ae-497d-b643-0393e420c7fd",
  "amount":5000.00,
  "currency":"NGN",
  "expenseDate":"2026-12-16",
  "paymentMethod":"cash",
  "budgetId":"4431ce02-082e-47be-b921-34b4230de7af"
}
```

On create, omit all three to record an unassigned expense. On update, omit all three to keep the existing target, send any target field as null to clear when all supplied targets are null, or send a single non-null target to reassign. A budget determines its underlying source on the server. Income-backed budget expense responses preserve the resolved `incomeSourceId`. The optional `funding` object on expense detail/list, recent expenses and unified history contains `mode` (`budget` or `direct`), `budgetId`, `budgetName`, `source`, and `sourceLabel`. Its absence means unassigned. The existing unified history `incomeSourceId` filter includes income-backed budget charges.

Expense edits and deletions recalculate source and budget totals. Real spending can exceed a budget or source. Show negative remaining and negative unallocated amounts as warnings and keep the recorded transaction. Selecting incompatible or multiple targets returns `400`. A changed create retry with the same submission ID returns `409`. Archived, missing, and foreign targets cannot be selected.

## Dashboard and allowance scope

`GET /api/dashboard/summary` adds `today.incomeReceived`, `today.budgetSpent`, `today.outsideBudgetSpent`, `today.spentTowardLimit`, `today.spendingScope`, `today.scopedPace`, `activeBudget`, and `fundsSummary`. Existing `today.spent` remains all same-currency spending. Budget spending is null without an applicable funded budget. Outside-budget spending is then all spending. The active budget can be a legacy plan and exposes `fundingMode`.

`fundsSummary` contains `openingFunds`, `recordedIncome`, `expenses`, `recordedNet`, `sourceRemaining`, `reserved`, `unallocated`, `unassignedSpending`, and boolean `hasRecordedFunds`. Values are scoped to the dashboard currency and saved dates through today. Recorded net subtracts all expenses. Source remaining subtracts only sourced expenses, and unallocated subtracts remaining reservations from source remaining. Never add budget remaining to recorded net. These are bookkeeping balances. Negative results are valid. Use the data flag to distinguish missing funding records from a recorded zero.

Example after salary-funded groceries and transport plus direct gift and salary expenses. Today spent is `20000.00`, budget spent is `7000.00`, outside-budget spent is `13000.00`, and recorded net is `380000.00`. Salary remaining is `240000.00`, reserved is `143000.00`, and unallocated is `97000.00`. Closing the budget releases `143000.00` into unallocated salary.

Automatic funded allowances use explicitly charged budget spending. Show `spentTowardLimit` alongside `scopedPace`. The legacy `pace` field is null for that budget scope. For account-wide manual or legacy automatic limits use `pace`. Allowance today and history responses add `spendingScope` and nullable `budgetId`, and their `spent` uses the applicable scope. The same scope drives adherence, Pace Score inputs and alerts. Existing streak and no-spend controls continue to use all visible expenses.

## Frontend screen behavior

- **Income.** Separate opening funds from income received and show remaining, reserved, and unallocated balances by currency.
- **Budget.** Pick the source before entering the amount. Show pending dates, available funds, and how closing releases the unused reserve.
- **Add and edit expense.** Offer budget, direct source, and unassigned choices. Preserve the explicit selection on edit. Display source labels and warnings near the selection.
- **Dashboard.** Show today's income and all expenses separately from scoped pace and active-budget progress. Preserve recent category icons, the flame streak counter, Pace Score, Preferences and Financial Categories shortcuts, and dashboard-only mobile bottom navigation.

Refresh balances, related details, dashboard and transaction views after a financial write or currency/timezone change. Keep existing coordinated session handling on `401`. Use a missing state for `404`, field or problem details for `400`, refreshed balances for `409`, and existing retry behavior for network failures. Read dates as local calendar dates and money as decimal strings except where the existing transaction DTO uses JSON numbers.

## Concurrent changes

The API serializes financial writes for the same account in MySQL, including requests handled by different API instances. A pending increase and a second budget cannot both reserve the same funds. Refresh the affected budget and source after a reservation conflict. Concurrent retries with the same expense submission ID return the same expense. Keep the submission ID attached to that original payload.

If another request deletes an expense before an edit gets the lock, the edit returns `404`. If a budget closes before a new charge gets the lock, the charge returns `400` and a budget revision returns `409`. A charge accepted before closure stays in the closed budget's history. The unused reservation is released once. A correction to source funds can conflict with a new commitment, and real expenses can still produce a negative balance. Refresh the dashboard, budget and source views after these outcomes.

The isolated MySQL regression exercises these cases through two independently started API hosts and checks that dashboard reads during closure reconcile spending, recorded net, reserved funds and unallocated funds.

## Live verification

With `100.00` of opening funds, the live test raced a pending budget increase against a second budget allocation. The increase won and the competing allocation returned `409`. Two identical expense submissions returned the same expense ID. After editing that expense to `20.00`, the dashboard returned `80.00` recorded net, `70.00` reserved and `10.00` unallocated.

Closing the budget returned `80.00` unallocated and `0.00` reserved. A new charge to the closed budget returned `400`. Deleting the test expense restored `100.00` remaining. The test also verified transaction history, account isolation, legacy budget creation, browser CSRF, and mobile JWT. Both disposable accounts and their fixtures were removed.
