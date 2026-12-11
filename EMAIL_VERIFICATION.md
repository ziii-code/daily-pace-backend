# Daily Pace email verification

Run Mailpit locally with `docker compose -f compose.mailpit.yml up -d`. SMTP listens on loopback port 1025. Open [the Mailpit inbox](http://127.0.0.1:8025) to inspect mail sent to fictional addresses. Swagger is available at [the local HTTPS Swagger URL](https://localhost:7209/swagger) under the Development HTTPS launch profile.

Use ASP.NET Core User Secrets for local development or inject environment variables from a secret manager. In a PowerShell window, the following settings apply to API processes launched from that window. Keep the same HMAC key across restarts for codes to stay valid. Use a persistent secret store when you need to retain it.

```powershell
$key = New-Object byte[] 32
$random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $random.GetBytes($key) } finally { $random.Dispose() }
$env:EmailVerification__HmacKey = [Convert]::ToBase64String($key)
[Array]::Clear($key, 0, $key.Length)
$env:EmailVerification__Smtp__UseLocalMailpit = 'true'
$env:EmailVerification__Smtp__Host = '127.0.0.1'
$env:EmailVerification__Smtp__Port = '1025'
$env:EmailVerification__Smtp__From = 'Daily Pace <no-reply@example.invalid>'
dotnet run --project Pace.Api --launch-profile https
```

For a deployed environment, supply a securely generated Base64 key of at least 32 bytes. Supply the SMTP host, port, sender, username, and password through deployment configuration. Leave `UseLocalMailpit` disabled. The authenticated SMTP path requires TLS on connect for port 465 and STARTTLS on other supported ports. Mailpit mode requires Development and a loopback SMTP endpoint.

Resend returns HTTP 202 when a request enters the in-memory queue. This applies to unknown addresses and accounts that cannot receive another code. SMTP failure leaves the account available for resend after cooldown. Pending resend requests can be lost on restart. The account limits are stored in MySQL. The IP limiter is per application instance and uses the connection's IP address.

For automated verification with database writes, apply the migrations to the dedicated local `pace_registration_test` database and explicitly set `PACE_REGISTRATION_TEST_MYSQL_CONNECTION_STRING` to its loopback connection. The automated verification tests use a fake sender. The separate Phase 1 connectivity test uses `PACE_TEST_MYSQL_CONNECTION_STRING`.
