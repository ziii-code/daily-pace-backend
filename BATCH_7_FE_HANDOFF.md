# Daily Pace Batch 7 frontend handoff

**Verification boundary.** The API and MySQL tests ran locally. An in-memory HTTP handler received signed, encrypted Web Push requests. No provider, deployed app or phone was tested. The browser examples below are integration guidance for the frontend. They do not install a service worker in this backend.

## Authentication and transport

Use same-origin HTTPS and route `/api/*` to the API before the SPA fallback. Keep `/sw.js` and the manifest on the frontend origin. All routes below require an eligible signed-in account. The API derives ownership from the session.

- Browser clients restore `GET /api/web-session`, keep its `csrfToken` in memory, use `credentials: "same-origin"` and send `X-CSRF-Token` on POST, PUT and DELETE, including empty bodies. Do not add an Authorization header to cookie requests. See [browser session setup](DAILY_PACE_WEB_SESSION_FE_HANDOFF.md).
- Bearer clients use `Authorization: Bearer <access-token>`. A supplied Authorization header takes precedence over cookies. Use JSON bodies and `Content-Type: application/json`. Do not cache account responses in the service worker.
- Keep local dates as ISO date strings. Do not round-trip them through UTC midnight in JavaScript. Times are 24-hour `HH:mm`. Use IANA identifiers. When a time falls in a DST gap the server uses the first valid instant. During a repeated hour it uses the earlier occurrence.

## Preferences

`GET /api/users/me/preferences` returns 200. A sample full response follows.

```json
{
  "theme": "system",
  "currency": "NGN",
  "timezone": "Africa/Lagos",
  "notifications": {
    "notificationsEnabled": true,
    "dailySpendingReminder": true,
    "approachingLimitAlert": true,
    "overspendingAlert": true,
    "remainingBalanceReminder": false,
    "endOfDaySummary": true,
    "weeklySpendingReport": true,
    "savingsGoalReminder": true,
    "spendingStreakReminder": true,
    "personalRemindersEnabled": true,
    "upcomingReminderAlerts": true,
    "overdueReminderAlerts": true
  },
  "schedule": {
    "incomeReminder": true,
    "expenseReminder": true,
    "financialCheckIn": true,
    "savingsContributionReminder": true,
    "missedContributionAlert": true,
    "partialContributionAlert": true,
    "savingsMilestones": true,
    "savingsCompletion": true,
    "incomeTime": "12:00",
    "expenseTime": "16:00",
    "checkInTime": "20:00",
    "endOfDayTime": "21:00",
    "weeklyTime": "21:00",
    "contributionAlertTime": "09:00"
  }
}
```

| PUT path | Request body | Success |
| --- | --- | --- |
| `/api/users/me/preferences/notifications` | Send the inner `notifications` object above, all 12 booleans, no wrapper. | 200 full preferences |
| `/api/users/me/preferences/notifications/schedule` | Send the inner `schedule` object above. Omitted values reset to defaults. Merge edits into the latest schedule before saving. | 200 full preferences |
| `/api/users/me/preferences/timezone` | `{"timezone":"America/New_York"}` | 200 full preferences |
| `/api/users/me/preferences/currency` | `{"currency":"USD"}` | 200 full preferences |
| `/api/savings/plans/{id}/reminder-time` | `{"reminderTime":"18:30"}` | 200 reminder metadata including `localTime`, `timezone`, `allowedByPreferences`, `dueAt` and `eligibleNow`. See [savings contract](DAILY_PACE_BATCH_6_FE_HANDOFF.md). |

Financial alerts require `notificationsEnabled`. Expenses also require both `dailySpendingReminder` and `expenseReminder`. Income and expense prompts remain eligible after recording transactions. The personal master switch is independent. It gates upcoming and overdue alerts even when financial notifications are off. Settings affect future generation and pending push eligibility. Existing inbox entries remain readable.

Account times govern financial and savings schedules. Sunday reports cover Monday through Sunday. Both summaries capture the preferred currency through the scheduled evaluation, without conversion. A daily reminder or summary may appear after a delayed check later that day. Do not depend on a historical replay after downtime.

Savings notifications require `savingsGoalReminder` plus the relevant schedule switch. The default plan time is 19:00 on the last day of its period. Satisfied periods suppress reminders. The next day, a period with no deposit can produce a missed alert. A deposit below the expected amount can produce a partial alert. Flexible plans have no routine or missed-period notifications. Target crossings are 25%, 50%, 75% and completion at 100%. There are no savings streaks.

## Inbox

| Method and path | Response |
| --- | --- |
| `GET /api/notifications?page=1&pageSize=20&unreadOnly=false` | 200 newest first. Defaults shown. Page starts at 1, size 1–100. |
| `PUT /api/notifications/{id}/read` | Empty body, 204. Repeating preserves the first read timestamp. |
| `POST /api/notifications/sync` | Empty body, 200 `{"created":0}`. Rechecks current financial rules. Automatic writes can already have created the event. Timed prompts and personal reminders are handled by the worker. |
| `POST /api/dashboard/no-spend-days/today` | Empty body, 200 with date and streak, or 409 if an expense exists. |

Example inbox response with one summary follows.

```json
{
  "items": [{
    "id": "c437d9c9-261d-4af6-9674-7456ceb1e62d",
    "kind": "end_of_day_summary",
    "periodDate": "2026-12-13",
    "currency": "NGN",
    "milestone": null,
    "createdAt": "2026-12-13T20:00:00Z",
    "readAt": null,
    "savingsPlanId": null,
    "summary": {
      "from": "2026-12-13", "through": "2026-12-13",
      "income": "100.00", "expenses": "30.00", "net": "70.00", "savingsContributions": "10.00"
    },
    "reminderId": null,
    "deepLink": "/notifications/c437d9c9-261d-4af6-9674-7456ceb1e62d"
  }],
  "page": 1, "pageSize": 20, "hasMore": false
}
```

Amounts are decimal strings. Net is income minus expenses. Show contributions separately. Use the notification ID to merge pages and deduplicate UI updates. A null `readAt` means unread. Refetch on app focus and notification clicks. Do not infer the full unread count from one page.

| Kinds | Frontend destination |
| --- | --- |
| `income_reminder`, `expense_reminder`, `financial_check_in`, `end_of_day_summary`, `weekly_summary` | `/notifications/{notificationId}` |
| `daily_approaching`, `daily_reached`, `daily_exceeded`, `monthly_approaching`, `monthly_reached`, `monthly_exceeded`, `remaining_balance`, `streak_milestone` | `/notifications/{notificationId}` |
| `savings_reminder`, `savings_missed`, `savings_partial`, `savings_milestone`, `savings_completed` | `/savings/plans/{savingsPlanId}` |
| `personal_upcoming`, `personal_overdue` | `/reminders/{reminderId}` |

These are frontend routes. There is no single-notification GET. Resolve the ID from the signed-in inbox or fall back to the inbox list. Load savings and reminder details from the corresponding authenticated `/api` GET. Handle absent fields from older responses, unknown kinds and deleted targets gracefully. Do not mark a push as read merely because the device displayed it.

## Personal reminders

| Method and path | Request and success |
| --- | --- |
| `POST /api/reminders` | Create with the request below. 201 with Location and the reminder. |
| `GET /api/reminders?page=1&pageSize=20` | 200 `{"items":[],"page":1,"pageSize":20,"hasMore":false}` for an empty page. Page 1–1,000,000, size 1–100. Active entries first, then occurrence date, local time and ID. |
| `GET /api/reminders/{id}` | 200 reminder. |
| `PUT /api/reminders/{id}` | Full replacement using the creation body. 200 reminder. |
| `PUT /api/reminders/{id}/complete?occurrenceId={occurrenceId}` | Empty body. 200 updated reminder. Use the current occurrence ID, required for recurring reminders. |
| `DELETE /api/reminders/{id}` | Empty body, 204. |

Example creation or update request follows.

```json
{"title":"Pay rent","date":"2027-01-31","time":"09:00","timezone":"Africa/Lagos","recurrence":"monthly","leadMinutes":30}
```

Example 201 response follows.

```json
{
  "id":"ab2342cd-e2be-4aba-8da5-92bf103ae741",
  "title":"Pay rent","date":"2027-01-31","time":"09:00","timezone":"Africa/Lagos",
  "recurrence":"monthly","leadMinutes":30,"occurrence":"2027-01-31",
  "occurrenceId":"2fac735d-b934-4930-8224-a61c3a80282e",
  "dueAt":"2027-01-31T08:00:00+00:00","completedAt":null
}
```

Title is required, at most 160 characters. Years range from 1000 through 9998. Recurrence is `once` (default), `daily`, `weekly` or `monthly`. Lead time is 1–720 minutes, default 30. Do not include server-generated fields in writes. Use `date` as the original anchor and `occurrence` for display. Monthly reminders anchored on the 31st use the last available day in shorter months. Each reminder keeps its own timezone.

Upcoming alerts start at due time minus lead. An open reminder becomes overdue at the due instant. The scheduler advances recurring reminders as the next alert window opens. Completing a recurring reminder advances it and changes its occurrence ID. Completing a one-time reminder sets `completedAt`. Refresh after edits and completion. Prevent duplicate submits and reconcile ambiguous POST results by listing reminders before retrying.

## Web Push and PWA integration

Browser permission, an active device subscription and the account's notification switches are separate. Keep the in-app inbox available when any push prerequisite is missing.

| Method and path | Contract |
| --- | --- |
| `GET /api/push/public-key` | 200 `{"publicKey":"<base64url VAPID public key>"}`. Fetch before enabling the opt-in button. Never ship the private key. |
| `POST /api/push/subscriptions` | Use the browser subscription JSON below. 201 for a new endpoint or 200 for the same account, endpoint and keys. Both return `{"id":"ae64a089-849b-4bf3-9244-8713f2cab94b"}`. Store this device ID per signed-in account and browser. |
| `DELETE /api/push/subscriptions/{id}` | Send the device ID, no body. 204 even for a missing or foreign device. Only the caller's matching device can be removed. |

Illustrative subscription body with placeholders follows. Send `subscription.toJSON()` with real browser values. The VAPID public key is distinct from the per-device encryption key.

```json
{
  "endpoint":"https://fcm.googleapis.com/fcm/send/EXAMPLE",
  "expirationTime":null,
  "keys":{"p256dh":"<87 base64url characters>","auth":"<22 base64url characters>"}
}
```

Expiry is null or a future Unix timestamp in **milliseconds**. The server accepts canonical HTTPS provider URLs for FCM, Mozilla and Apple, with restricted paths. Custom destinations, query strings, explicit ports, credentials and redirects are unsupported. Treat endpoints and subscription keys as sensitive. Do not log them. Each device subscribes separately.

### Installation and opt-in

1. Serve HTTPS, link the manifest from the document head and supply app icons at the declared paths. Use a standalone display mode. On supported iOS and iPadOS versions, install to the Home Screen and open the installed app before requesting permission. See [WebKit's Home Screen guidance](https://webkit.org/blog/13878/web-push-for-web-apps-on-ios-and-ipados/).
2. Serve `/sw.js` as JavaScript at the frontend origin, outside API rewrites and SPA fallback. Merge these listeners into the existing root worker if present. Never cache authenticated API calls.
3. After login, prepare the worker and public key. Request permission only on a direct user gesture. Use [PushManager.subscribe](https://developer.mozilla.org/en-US/docs/Web/API/PushManager/subscribe) with `userVisibleOnly`. Do not repeatedly prompt after denial.

Example `/manifest.webmanifest` follows.

```json
{
  "name":"Daily Pace","short_name":"Daily Pace","id":"/","start_url":"/","scope":"/","display":"standalone",
  "icons":[
    {"src":"/icons/192.png","sizes":"192x192","type":"image/png"},
    {"src":"/icons/512.png","sizes":"512x512","type":"image/png"}
  ]
}
```

The following browser-session example expects the app to supply its current in-memory CSRF token. Call `preparePush()` after restoring the session, then call `enablePush(prepared, csrfToken)` directly from the button handler. Store the returned ID only after the POST succeeds.

```js
async function pushApi(path, method = "GET", csrfToken, body) {
  const headers = { Accept: "application/json" }
  if (method !== "GET") headers["X-CSRF-Token"] = csrfToken
  if (body !== undefined) headers["Content-Type"] = "application/json"
  const response = await fetch("/api/push/" + path, {
    method, credentials: "same-origin", headers, cache: "no-store",
    body: body === undefined ? undefined : JSON.stringify(body)
  })
  if (!response.ok) throw Object.assign(new Error("Push request failed"), { status: response.status })
  if (response.status === 204) return
  return response.json()
}

async function preparePush() {
  if (!isSecureContext || !("serviceWorker" in navigator) ||
      !("PushManager" in window) || !("Notification" in window)) return null
  await navigator.serviceWorker.register("/sw.js", { scope: "/" })
  const registration = await navigator.serviceWorker.ready
  const { publicKey } = await pushApi("public-key")
  const normalized = publicKey.replace(/-/g, "+").replace(/_/g, "/")
  const bytes = atob(normalized.padEnd(Math.ceil(normalized.length / 4) * 4, "="))
  return { registration, applicationServerKey: Uint8Array.from(bytes, c => c.charCodeAt(0)) }
}

async function enablePush(prepared, csrfToken) {
  if (!prepared || Notification.permission === "denied") return null
  if (Notification.permission !== "granted" &&
      await Notification.requestPermission() !== "granted") return null
  const manager = prepared.registration.pushManager
  const subscription = await manager.getSubscription() ??
    await manager.subscribe({ userVisibleOnly: true, applicationServerKey: prepared.applicationServerKey })
  const { id } = await pushApi("subscriptions", "POST", csrfToken, subscription.toJSON())
  return id
}

async function disablePush(registration, deviceId, csrfToken) {
  await pushApi("subscriptions/" + encodeURIComponent(deviceId), "DELETE", csrfToken)
  const subscription = await registration.pushManager.getSubscription()
  if (subscription) await subscription.unsubscribe()
}
```

Reconcile the browser subscription and server ID on return for opted-in accounts. Reposting unchanged credentials recovers the ID. If the browser replaced the endpoint, remove the old stored ID and register the new endpoint. A VAPID key change requires a new subscription. On shared browsers, disable push **before** ending the old session or switching accounts. Remove the stored ID and clear displayed notifications. If server removal fails, still unsubscribe locally, allow logout, and reconcile the old ID only under the original account. Never silently transfer a subscription between users.

### Service worker and deep links

Payload example after browser decryption follows. The generic lock-screen text omits private details.

```json
{
  "id":"c437d9c9-261d-4af6-9674-7456ceb1e62d","kind":"personal_upcoming",
  "title":"Daily Pace","body":"You have a new notification.",
  "deepLink":"/reminders/ab2342cd-e2be-4aba-8da5-92bf103ae741",
  "tag":"c437d9c9261d4af696747456ceb1e62d"
}
```

Example `/sw.js` follows. Use an allowlist of internal destinations. The app must restore authentication and check ownership when the route opens. Preserve the safe relative destination through sign-in. Handle an unavailable resource by returning to the inbox. See [service worker notification clicks](https://developer.mozilla.org/en-US/docs/Web/API/ServiceWorkerGlobalScope/notificationclick_event).

```js
function destination(value) {
  const allowed = /^\/(notifications|reminders|savings\/plans)\/[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i
  return typeof value === "string" && allowed.test(value) ? value : "/notifications"
}

self.addEventListener("push", event => {
  let payload
  try { payload = event.data?.json() } catch { payload = null }
  event.waitUntil(self.registration.showNotification("Daily Pace", {
    body: "You have a new notification.",
    tag: payload?.tag,
    data: { path: destination(payload?.deepLink) }
  }))
})

self.addEventListener("notificationclick", event => {
  event.notification.close()
  const path = destination(event.notification.data?.path)
  const url = new URL(path, self.location.origin).href
  event.waitUntil((async () => {
    const tabs = await self.clients.matchAll({ type: "window", includeUncontrolled: true })
    const same = tabs.find(tab => tab.url === url)
    if (same) return same.focus()
    return self.clients.openWindow(url)
  })())
})
```

## Errors and acceptance checks

| Result | Frontend action |
| --- | --- |
| 400 | Show field errors from validation ProblemDetails or the returned message. Check unknown fields, time format, recurrence, subscription keys, expiration and occurrence ID. |
| 401 / 403 | Restore the session or sign in. For 403 verify HTTPS, exact browser origin and current CSRF token. Avoid automatic write replay after an ambiguous result. |
| 404 | Reload the list and discard stale detail state. A foreign resource may return the same status as a missing one. |
| 409 | Reload the current reminder before another completion. For a device conflict, unsubscribe the stale browser subscription and obtain fresh credentials with consent. |
| 429 / network / 5xx | Preserve existing data. Honor Retry-After and back off. A 503 on public-key or subscribe means push configuration is unavailable. Keep inbox and reminder management accessible. |
| Browser permission denied or unsupported | Explain how to use browser settings or the installed app. Keep the rest of the experience usable. |
| HTTP 200 with HTML | Check the same-origin API rewrite and service worker caching before parsing JSON. |

**Locally verified** — account isolation, reminder lifecycle, occurrence conflicts, duplicate suppression, multiple devices, signed/encrypted requests to a mock, provider retries, expiry cleanup and preservation of inbox entries.

**Still requires devices** — confirm installation, consent, delivery while backgrounded and closed, click routing after session expiry, two-device opt-out and shared-device logout on supported browsers. Check the OS notification settings and Focus mode. A successful subscription or provider response alone does not establish phone delivery.
