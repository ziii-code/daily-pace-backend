# Daily Pace preferences API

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
