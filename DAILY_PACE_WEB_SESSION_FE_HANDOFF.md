# Daily Pace browser-session handoff

The backend contract is live on Railway. Backend commit `4511b5a00cbd6776721d24788b3591b55fbc3228` rolled out as deployment `7a9dbfae-d43c-40cd-a749-345df8549748`. Railway passed authenticated cookie, CSRF, restoration, logout, and mobile JWT checks. The browser and mobile clients use separate credentials and share the same server-side account eligibility, expiry, and revocation rules. [Railway API](https://daily-pace-backend-production.up.railway.app) · [OpenAPI](https://daily-pace-backend-production.up.railway.app/openapi/v1.json)

The frontend still needs the same-origin API rewrite and web-session client wiring. During rollout verification, the Vercel session URL returned HTML with HTTP 200. An anonymous request through the completed rewrite should return the API's HTTP 401. Browser acceptance checks through Vercel are pending.

## Browser API

Use relative paths and `credentials: "same-origin"`. Send no `Authorization` header on browser-session requests. The browser handles the cookie. Login and restore return the profile, a session-bound CSRF token, and the absolute expiry in UTC.

| Method and path | Request | Success |
| --- | --- | --- |
| `POST /api/web-session` | JSON `{"email":"rowan@example.invalid","password":"your password"}` sent from the approved HTTPS origin | `200`, response below, and a host-only `__Host-daily-pace-session` cookie |
| `GET /api/web-session` | No body. The browser sends the cookie. | `200`, same response shape and expiry. Restore does not rotate or extend the cookie. |
| `DELETE /api/web-session` | No body. Approved origin plus `X-CSRF-Token` when the cookie identifies a live session. | `204` after revocation and cookie clearing. An already expired, revoked or missing session also returns `204` from the approved origin. |

```json
{
  "profile": {
    "id": "d60a2ef7-c523-4ff0-b12c-22e36cc1f97d",
    "firstName": "Rowan",
    "lastName": "Fable",
    "nickname": null,
    "displayName": "Rowan",
    "email": "rowan@example.invalid",
    "isEmailVerified": true,
    "profilePictureUrl": null
  },
  "csrfToken": "<opaque session-bound token>",
  "expiresAt": "2027-01-13T15:00:00+00:00"
}
```

Browser responses use `Cache-Control: private, no-store`. The cookie is `Secure; HttpOnly; SameSite=Lax; Path=/`, with no Domain attribute. It has the existing fixed 30-day session lifetime. Keep the CSRF token in memory. For cookie-authenticated POST, PUT, PATCH, and DELETE requests, send `X-CSRF-Token`. Browser login requires the exact approved origin and uses the existing credential limits. Public registration, verification, and password recovery keep their existing contracts.

Use the existing relative product API paths for financial, profile, and picture requests. Cookie authentication derives ownership on the server. Mobile continues using `POST /api/auth/login`, `POST /api/auth/refresh`, and bearer tokens. Where an Authorization header is supplied on a shared product route, the API evaluates the bearer scheme without falling back to the cookie. Web session routes expect the cookie flow alone.

## Vercel routing

After the compatible API rollout, serve the web app on `https://dailypace.com.ng` and retain `https://daily-pace.vercel.app`. Each origin requires its own login because session cookies are host-only. Keep the existing Railway upstream until both API domains pass health checks. Configure an external HTTPS rewrite to a fixed upstream, before the SPA fallback. A rewrite retains the frontend origin in the browser URL.

```json
{
  "rewrites": [
    {
      "source": "/api/:path*",
      "destination": "https://api.dailypace.com.ng/api/:path*"
    }
  ]
}
```

Merge this rule into the existing framework routing. Scope it to the API namespace. Preserve upstream status and headers, including `Set-Cookie`, and forward browser `Cookie`, `Origin`, and `X-CSRF-Token`. Keep CDN and service-worker caching disabled for authenticated responses. Do not expand the existing cross-origin policy to enable browser credentials. Use a fixed target and avoid logging cookie, CSRF, or authorization headers.

For local frontend development, run Vite with trusted HTTPS at `https://localhost:5173` and proxy relative `/api` to the local HTTPS backend at `https://localhost:7209`. Keep upstream certificate validation enabled. The API also allows writes from its own HTTPS Swagger origin in Development. Vercel previews and localhost against Railway are outside the approved browser write origins.

Verify the deployed routing before switching web traffic. If the rewrite loses required headers or request bodies, use a stateless relay on the Vercel origin that preserves the same contract. Check file upload behavior through the chosen route.

## Frontend responsibilities and errors

1. Restore with `GET /api/web-session` before redirecting from a protected route. Show loading while pending. On `401`, return to sign-in and retain only a safe relative return path.
2. On success, store profile and CSRF token in memory. Send the token on authenticated writes. The browser sends the cookie automatically. Keep mobile tokens out of browser responses and storage.
3. Distinguish `400` validation errors and `401` invalid credentials or expired/revoked sessions from `403` origin or CSRF failures. If the app suspects a stale CSRF token, restore first and ask the user to retry the write. Do not blindly replay a mutation. Respect `Retry-After` on `429`. For network failures and 5xx, show Retry and avoid treating an unknown session as signed out.
4. On confirmed logout, clear all account data and broadcast sign-out to other tabs. Recheck on focus or after a protected call returns `401`. If logout fails in transit, offer retry. The database revocation remains authoritative for every tab.
5. Password change, password reset, and logout-all invalidate browser and mobile sessions. Sign in again after any of these operations.

## Acceptance tests before rollout

- Sign in, reload Dashboard, open a protected URL directly in a second tab, and verify both restore the same account.
- Wait beyond 15 minutes, load both tabs, and send simultaneous protected requests. Confirm there is no browser token rotation and the absolute expiry has not moved.
- Inspect storage, responses, and headers. The cookie is HttpOnly and host-only, the response contains no bearer or refresh token, and authenticated responses are never cached.
- Verify a valid financial write with CSRF succeeds. Test missing, incorrect, and other-session CSRF tokens and a different origin. Confirm other users' resources do not become visible.
- Log out in one tab and verify both tabs lose access. Repeat for logout-all, password change, password reset, and absolute expiry. Distinguish server or network failures from `401`.
- Repeat through the deployed Vercel HTTPS route in Chromium, Firefox, and Safari. Test multipart pictures and deduplicated financial writes. Confirm existing mobile login, refresh, and device logout still work.
