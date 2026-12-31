# Daily Pace authentication

For authenticated preference requests and Swagger examples, see [Frontend integration](FRONTEND_INTEGRATION.md).

The API requires `Jwt:Issuer`, `Jwt:Audience`, and a Base64-encoded `Jwt:SigningKey` with 32 to 128 random bytes. Startup fails if settings are missing or the signing key matches the email verification key. The API issues HS256 bearer tokens for 15 minutes, with 15 seconds of validation tolerance for clock skew.

## Local setup

Run the following once from the repository root when setting up a new local signing key. Rerunning it rotates the key and invalidates previously issued tokens. The key goes to .NET User Secrets through standard input.

```powershell
$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $rng.GetBytes($bytes)
    @{
        'Jwt:SigningKey' = [Convert]::ToBase64String($bytes)
        'Jwt:Issuer' = 'DailyPace.Local'
        'Jwt:Audience' = 'DailyPace.Local.Api'
    } | ConvertTo-Json -Compress | dotnet user-secrets set --project Pace.Api
} finally {
    $rng.Dispose()
    [Array]::Clear($bytes, 0, $bytes.Length)
}
dotnet run --project Pace.Api --launch-profile https
```

Open [Swagger](https://localhost:7209/swagger) after starting the updated API. Use a fictional account verified through the [email verification flow](EMAIL_VERIFICATION.md). Run `POST /api/auth/login` with its email and original password. Copy the `accessToken`, select **Authorize**, and paste the token without the `Bearer` prefix. Run `GET /api/auth/me` to retrieve the profile. Existing access tokens issued before session support lack a session ID. Sign in again after updating.

## Session endpoints

| Endpoint | JSON request | Result |
|---|---|---|
| `POST /api/auth/login` | `{"email":"ada@example.invalid","password":"example-test-password"}` | `200` with a new independent session and both tokens. `400` for invalid input, `401` for invalid credentials or an unavailable account, `429` when throttled. |
| `POST /api/auth/refresh` | `{"refreshToken":"<current refresh token>"}` | `200` with both replacement credentials. `400` for a missing or oversized field, `401` for an invalid, expired, revoked, or reused token, `429` when throttled. |
| `POST /api/auth/logout` | `{"refreshToken":"<current refresh token>"}` | `204` for an accepted request, including repeats and unknown tokens. `400` for a missing or oversized field, `429` when throttled. |
| `POST /api/auth/logout-all` | No body. Send a valid bearer access token. | `204` after revoking all sessions for the authenticated account, or `401` without valid authentication. |
| `GET /api/auth/me` | No body. Send a valid bearer access token. | `200` with the signed-in account profile, or `401` if authentication fails. |

Successful login and refresh responses have `Cache-Control: no-store` and this shape.

```json
{
  "accessToken": "<access token>",
  "tokenType": "Bearer",
  "expiresIn": 900,
  "refreshToken": "<opaque refresh token>",
  "refreshTokenExpiresIn": 2592000
}
```

To test rotation, call refresh with the current token and replace both stored credentials with the response. Authorize Swagger with the new access token and call `/me`. The original session deadline is fixed at 30 days from login, so the refresh lifetime in the response decreases over time. Access tokens are signed for 15 minutes and cease granting access when their session expires or is revoked.

To test device logout, log in twice. Call logout with the first session’s current refresh token twice and expect `204` both times. Its access token should fail on `/me`; the second session should still work. Authorize with the second access token and call logout-all, then verify that session also fails on `/me`. Clear Swagger authorization when finished.

Serialize refresh calls for each session and atomically replace the stored credentials when a response arrives. Under strict reuse detection, a concurrent replay or a retry after a lost refresh response can revoke the session, requiring a fresh login. The API retains consumed-token digests for reuse detection. Login and refresh update session activity. Refresh and device logout work independently of access-token expiry and share a 30-request-per-minute budget per connecting IP.

## Batch 8 authentication privacy

The API keeps the existing status codes and JSON shapes. Login uses a dummy password hash for missing accounts. Validly formed rejected login, refresh, verification and reset credentials receive a minimum 200 ms action duration (HTTP 400 or 401). This delay runs after account locks are released. It reduces differences from early returns. It cannot hide slow database operations or guarantee identical network timing. Input validation, 429 and 503 remain distinct. Registration, verification and recovery responses use no-store. Never cache auth errors or send response bodies, codes, usernames, tokens or credentials to analytics.

Resend and forgot-password commit encrypted intake before looking up the account. Render the same next step for all accepted requests. A 429 indicates budget usage and may reveal recent attempts against a supplied address, irrespective of registration. Honor Retry-After without claiming an account exists. Failed OTP verification continues to use the existing single-use and attempt rules. Reset and password change still revoke sessions and stage a notification in the same transaction.

### Frontend coordination required

Registration still exposes account existence through 201 with an account profile versus 409 for a duplicate. Hiding the text alone leaves both the status and body distinguishable. A future version should agree on one generic acceptance response, an identical verification or sign-in prompt and equivalent processing time for both cases. First remove the frontend dependency on the returned account ID and the duplicate-specific branch. Coordinate rollout across existing clients before changing this contract. Until then avoid automatic address probing and keep account-specific guidance in the mailbox.

See the [Batch 8 deployment checklist](BATCH_8_DEPLOYMENT_CHECKLIST.md).

## Password recovery

These operations are anonymous. Each endpoint has its own admission budget. Railway uses a shared address budget and applies separate normalized-email limits to forgot-password and code verification. They use the existing [email and Mailpit configuration](EMAIL_VERIFICATION.md).

| Endpoint | JSON request | Result |
|---|---|---|
| `POST /api/auth/forgot-password` | `{"email":"ada@example.invalid"}` | Generic `202` for a valid email address, `400` for invalid input, or `429` when throttled. |
| `POST /api/auth/verify-reset-code` | `{"email":"ada@example.invalid","code":"<six digits from Mailpit>"}` | `200` with `{"resetToken":"<one-time token>","expiresIn":600}` and `Cache-Control: no-store`, generic `400` for a rejected code, or `429` when throttled. |
| `POST /api/auth/reset-password` | `{"resetToken":"<one-time token>","newPassword":"new-example-password","confirmPassword":"new-example-password"}` | `204` after the password changes, `400` for invalid input or token, or `429` when throttled. |

The forgot endpoint returns `{"message":"If the account is eligible, a password reset email may be sent."}`. Encrypted MySQL intake survives restart. A full queue returns generic HTTP 503 with Retry-After. A `202` does not confirm delivery or account existence. Codes and reset grants each expire after 10 minutes. Replacements invalidate earlier challenges and grants. Each account receives at most five codes per rolling hour with a 60-second cooldown. Code verification allows five wrong guesses per challenge and 20 verification attempts per account per rolling hour. These limits apply only to recovery.

In Swagger, sign in with a verified fictional account and keep its access and refresh tokens. Call forgot-password, open the message in [Mailpit](http://127.0.0.1:8025), then submit the code as a string to preserve leading zeros. Redeem the returned reset token with matching passwords of 8–128 characters. Expect `204` and a separate password-change email containing no credentials. Retry the reset to check that it returns `400`. Check that the old access token gets `401` at `/me`, the old refresh token gets `401` at refresh, and login succeeds with the new password. Password recovery does not start a new session.

The recovery code and grant use distinct HMAC purposes derived from the existing configured HMAC key. Rotating that key invalidates outstanding email verification codes and password recovery credentials. For production, configure retention cleanup for reset challenges and attempts after their applicable security windows. See [durable email operations](DEPLOYMENT.md#batch-82-durable-account-email).

Browser and API login share eight attempts per normalized email and 30 per address in one-minute windows. Railway uses one shared address budget because forwarding headers are untrusted. Successful and unsuccessful attempts count. Login and password-change counters persist in MySQL across restarts. A 429 includes the remaining delay in Retry-After. If counter storage fails, authentication fails closed with a generic 503. Missing or malformed input returns HTTP 400. Invalid credentials and unavailable accounts return the same HTTP 401 response.

## Authenticated password change

`POST /api/auth/change-password` requires a bearer access token for an active session. Send the current password and the new password exactly as entered.

```json
{
  "currentPassword": "example-current-password",
  "newPassword": "example-replacement-password",
  "confirmPassword": "example-replacement-password"
}
```

The new password must contain 8–128 characters, differ from the current password, and match the confirmation exactly. Extra JSON fields are rejected. The endpoint returns `204 No Content` on success, `400` with field-level validation errors for invalid input or an incorrect current password, `401` for a missing or invalid session, and `429` when throttled. Password-change attempts have separate limits of five per authenticated account and 20 per address per minute. On Railway the address partition for this operation uses the verified account ID.

In Swagger, log in with a verified fictional account and authorize with its access token. Call change-password and expect `204`. Open [Mailpit](http://127.0.0.1:8025) to confirm a password-change notice arrived. The old access and refresh tokens should return `401`, and any outstanding password recovery code or grant should return `400`. Sign in with the new password to obtain a new session. The email is sent after the password change commits and contains no passwords or tokens.

## Deployment

Supply a separate signing key through a deployment secret manager using `Jwt__SigningKey`, `Jwt__Issuer`, and `Jwt__Audience`. Use environment-specific issuer and audience values. Non-Development requests must reach ASP.NET Core as HTTPS. If TLS terminates at a proxy, configure forwarded headers only for trusted proxies and strip untrusted forwarded headers at the edge.

These locally issued tokens are for this API. Anyone holding the shared HS256 signing key can issue tokens, and replacing it invalidates existing access tokens. Protected requests recheck session and account eligibility in MySQL. Use the JSON contract for Swagger and native clients. Native apps should keep refresh tokens in OS-protected storage, such as iOS Keychain or encrypted storage backed by Android Keystore. For browsers, use a Secure, HttpOnly cookie with appropriate CSRF protection or a backend-for-frontend that holds refresh tokens server-side. Keep refresh tokens out of browser localStorage.

Before production deployment, use a managed identity issuer or define signing-key rotation, share throttling across instances, and verify that gateway and application logs redact authorization headers and token request and response bodies. Add scheduled cleanup for expired sessions and their token histories after their reuse-detection window closes.
