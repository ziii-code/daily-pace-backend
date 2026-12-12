# Deploying Daily Pace to Railway

The repository root Dockerfile builds the .NET 10 API for Linux. It keeps the Oracle MySQL EF Core provider and includes the Linux SkiaSharp library used for profile pictures.

## Railway service

Create a service from the repository root and use the Dockerfile builder. Leave the Start Command unset so the image entrypoint runs. Attach the service to the same private network as MySQL and assign a public HTTPS domain for the API.

| Variable | Value |
| --- | --- |
| `DOTNET_ENVIRONMENT` | `Production` for production. For a separate remote development service, use `RemoteDevelopment`. Keep `ASPNETCORE_ENVIRONMENT` consistent if you set it. |
| `PORT` | Railway supplies this dynamically. The image uses port 8080 in local Docker when `PORT` is absent. |
| `AllowedHosts` | A semicolon-separated list of public API hostnames and `healthcheck.railway.app`. Use hostnames without schemes or ports. |
| `ReverseProxy__KnownProxies` | Comma-separated IP addresses for verified immediate ingress peers. |
| `ReverseProxy__KnownNetworks` | Comma-separated CIDR ranges for verified immediate ingress peers. This can be used alongside individual IPs. |
| `ReverseProxy__ClientIpHeader` | For an explicitly allowlisted reverse proxy outside Railway ingress mode. The default is `X-Forwarded-For`. |
| `RailwayIngress__Enabled` | Set `true` only for the Railway remote development configuration below. Normal deployments retain explicit HTTPS and proxy checks. |
| `Swagger__Enabled` | Set `true` in `RemoteDevelopment` to expose `/swagger` and `/openapi/v1.json`. Local `Development` defaults to enabled. Production always disables both. |

For Railway remote development, enable `RailwayIngress__Enabled=true`, set both environment names to `RemoteDevelopment`, and use one Railway-generated HTTPS hostname. Set `AllowedHosts` to exactly that hostname and `healthcheck.railway.app`. Railway supplies `RAILWAY_PUBLIC_DOMAIN`, `RAILWAY_SERVICE_ID`, `RAILWAY_ENVIRONMENT_ID`, and `PORT`. Keep the backend and MySQL free of public TCP proxies. Verify those settings before each rollout. Use the HTTPS API URL directly from Vercel.

This mode relies on Railway's TLS termination for public HTTP ingress and encrypted WireGuard transport to the API, including traffic on the private network. The API listener receives internal HTTP and ignores forwarding headers. Same-environment callers may be able to reach the API and set a valid Host, but cannot change abuse partitions or bypass JWT and session validation by sending headers. The healthcheck hostname can reach only the health endpoints. The public hostname sends HSTS. This mode assumes there is no separate unencrypted route to the API. Use a private Railway MySQL address and verified runtime permissions as before.

Remote development uses a shared budget of 120 requests per minute and 16 concurrent requests before JWT authentication, with health probes exempt. Existing credential limits still apply per account or normalized login email, with a shared address budget in this mode. Endpoint limits use the validated account ID when available and a shared anonymous bucket otherwise. A hostile client can exhaust the shared allowance and cause temporary 429 responses, but cannot obtain a new allowance by spoofing client IP headers. Run one replica so the in-memory limits are shared. Public production requires a separate ingress and abuse-control review.

Outside this mode, keep the existing explicit proxy allowlist and HTTPS enforcement. Leave framework-wide forwarded header switches unset in every environment.

Sources [Railway public networking](https://docs.railway.com/networking/public-networking/specs-and-limits), [Railway private transport](https://docs.railway.com/networking/private-networking/how-it-works), and [ASP.NET Core forwarded-header trust](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/8/forwarded-headers-unknown-proxies?view=aspnetcore-10.0).

CORS allows `https://daily-pace.vercel.app` to make API requests with bearer authorization and content-type headers. Preview URLs require an explicit policy change.

## Secrets and service settings

Enter secrets in Railway service variables. For local development, continue using .NET User Secrets. Keep these values out of Git, Docker build arguments, image layers and command output.

| Variable | Purpose |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | MySQL connection string for the runtime account. Use the private MySQL host and port, database name and a dedicated account with only the data permissions the API needs. Format it as a MySQL .NET connection string, including proper quoting for special characters. Use `SslMode=VerifyFull` when the MySQL deployment provides a verifiable TLS certificate and matching hostname. |
| `Jwt__Issuer`, `Jwt__Audience` | Stable identifiers for this deployment. |
| `Jwt__SigningKey` | Base64 encoding of 32–128 cryptographically random bytes. Keep it stable across restarts. |
| `EmailVerification__HmacKey` | A separate, stable Base64-encoded secret of 32–128 random bytes for email verification and recovery credentials. |
| `EmailVerification__Provider` | Set `Mailgun` or `Resend` on Railway for HTTPS email. Set `Smtp` or omit it for MailKit SMTP, including local Mailpit. |
| `EmailVerification__Resend__ApiKey` | Required for `Resend`. Enter the Resend sending key as a Railway secret. It starts with `re_`. |
| `EmailVerification__Resend__From` | Required for `Resend`. Use an authorized address on the verified domain, for example `Daily Pace <no-reply@example.invalid>` with your real domain substituted. |
| `EmailVerification__Mailgun__ApiKey` | Required for `Mailgun`. Store the sending domain's Mailgun API key as a Railway secret. Enter the key alone. |
| `EmailVerification__Mailgun__Domain` | Required for `Mailgun`. Enter the Mailgun sending domain, such as `mg.example.invalid`. Use the domain name alone. |
| `EmailVerification__Mailgun__Region` | Required for `Mailgun`. Use `US`, `EU`, or `AU` to match the sending domain's region. AU requires a Mailgun contract that supports the AU region. |
| `EmailVerification__Mailgun__From` | Required for `Mailgun`. Use a sender authorized for the configured domain, such as `Daily Pace <no-reply@mg.example.invalid>`. |
| `EmailVerification__Smtp__Host`, `EmailVerification__Smtp__Port` | TLS-capable SMTP endpoint when outbound SMTP is supported. Port 465 uses implicit TLS. Other ports use STARTTLS. |
| `EmailVerification__Smtp__From`, `EmailVerification__Smtp__Username`, `EmailVerification__Smtp__Password` | Authorized sender address and SMTP credentials. |
| `EmailVerification__Smtp__UseLocalMailpit` | Omit or set `false` in Railway. Keep Mailpit local. |

## Private profile picture storage

Create a Railway Storage Bucket in the API's environment. In the API service variables, set the following values. Replace `<bucket-service>` with the Railway name of that bucket service. Use the S3 bucket name Railway supplies in `BUCKET`.

| API variable | Railway value |
| --- | --- |
| `FileStorage__Provider` | `S3` |
| `FileStorage__S3__Endpoint` | `${{<bucket-service>.ENDPOINT}}`. Use the HTTPS base endpoint shown in Credentials. |
| `FileStorage__S3__BucketName` | `${{<bucket-service>.BUCKET}}` |
| `FileStorage__S3__Region` | `${{<bucket-service>.REGION}}`, typically `auto`. |
| `FileStorage__S3__AccessKeyId` | `${{<bucket-service>.ACCESS_KEY_ID}}` |
| `FileStorage__S3__SecretAccessKey` | `${{<bucket-service>.SECRET_ACCESS_KEY}}` |
| `FileStorage__S3__ForcePathStyle` | Omit or use `false` for virtual-hosted style. Set `true` only if the bucket's Credentials tab specifies path-style addressing. |

The API signs S3 requests over HTTPS and serves pictures through the existing authenticated endpoint. Keep the bucket private. The API issues no public or presigned URLs. The S3 configuration is validated at startup. Verify actual permissions and connectivity separately with a disposable account and upload, read, replace and delete its picture. For bucket-backed storage, leave the API volume detached and `RAILWAY_RUN_UID` unset. [Railway storage buckets](https://docs.railway.com/storage-buckets).

Before switching an environment with existing pictures, pause profile picture writes and back up the originals. Copy each active local file named `<guid-without-dashes>` to `profile-pictures/<guid-without-dashes>` in the target bucket, preserving the filename and PNG bytes. Verify the copied objects before switching providers. To roll back after accepting bucket uploads, first reconcile pictures created or replaced since the cutover. Database picture IDs stay the same and no database migration is required. Keep age-based bucket expiry rules off the live profile picture prefix.

For local development, omit `FileStorage__Provider` or set it to `Local`. The development default is `App_Data/uploads`. For a volume-backed Railway deployment instead, mount a volume at `/data`, set `FileStorage__Provider=Local`, `FileStorage__RootPath=/data/uploads` and `RAILWAY_RUN_UID=0`. The entrypoint prepares the upload folder before dropping privileges. Railway allows one volume per service and briefly interrupts volume-backed services on redeploy. The API still has in-process queues and limits, so keep it at one replica until those concerns are addressed separately. [Railway volume limits](https://docs.railway.com/volumes/reference).

## Health checks

Configure Railway's healthcheck path as `/health/ready`. It returns 200 when the API can connect to MySQL and 503 when it cannot. `/health/live` returns 200 when the process can serve requests independently of MySQL. Both accept internal HTTP requests and return status without connection information. Railway uses readiness during rollout. Use an external monitor for continuous checks if needed.

Source [Railway healthchecks](https://docs.railway.com/deployments/healthchecks).

## Controlled database migrations

1. Identify the target database and its latest applied migration. Back up the database and test recovery before schema changes.
2. Generate and review the pending SQL from the repository root. Replace `LAST_APPLIED_MIGRATION` with that database's current migration ID, or `0` for a new database. Keep generated SQL outside the repository.

   ```powershell
   dotnet tool restore
   dotnet ef migrations script LAST_APPLIED_MIGRATION --project Pace.Infrastructure --startup-project Pace.Api --context PaceDbContext --output "$env:TEMP/daily-pace-migration.sql" -- --environment Development
   ```

3. Run `dotnet /app/Pace.Api.dll --migrate` once in a controlled job with private MySQL access and the separate `ConnectionStrings__MigrationConnection` secret. Use a migration account with the privileges required by the reviewed script. Prefer keeping this credential in the migration job only. A Railway Pre-Deploy Command can run it in a separate container before startup, but it uses that service's variables. Allow at least five minutes for the command. Its nonzero exit blocks rollout.
4. Confirm the new migration history and then probe readiness. If a migration fails, inspect the history and schema before retrying. MySQL can commit DDL implicitly, so a failed migration may leave partial changes.

Normal startup never applies migrations. The explicit migration command refuses to use the runtime connection string as a fallback.

Source [Railway pre-deploy commands](https://docs.railway.com/deployments/pre-deploy-command).

## Email readiness

For Mailgun, verify the sending domain in Mailgun and publish the SPF and DKIM records it provides. Use a domain-scoped sending key. Set `EmailVerification__Provider=Mailgun` and supply all four Mailgun settings above. The application sends over the HTTPS endpoint for the selected region. Mailgun sandbox domains can send only to authorized recipients.

For Resend, set `EmailVerification__Provider=Resend` and supply the two Resend variables above. Verify the sending domain in Resend and configure its SPF and DKIM records. Use a send-only API key restricted to the sending domain where available.

Both HTTPS providers validate their required settings at startup and handle registration verification, resend verification, password recovery, and password-change emails. Keep the existing HMAC secret when switching providers. Verify actual delivery separately from the deployment health check.

Keep `Smtp` for local Mailpit. On Railway, SMTP is available on Pro and above. Free, Trial and Hobby require HTTPS email delivery.

See [Railway outbound networking](https://docs.railway.com/networking/outbound-networking), [Resend Send Email API](https://resend.com/docs/api-reference/emails/send-email), and [Mailgun HTTP sending](https://documentation.mailgun.com/docs/mailgun/user-manual/sending-messages/send-http).

## Local verification

```powershell
dotnet build Pace.slnx
dotnet test Pace.slnx
docker build -t daily-pace-api:railway-local .
```

Use the existing isolated MySQL test configuration for DB-writing integration tests. For a local container smoke test, supply the runtime variables from a private environment, attach a disposable uploads volume and publish the chosen `PORT` on loopback. Probe `/health/live` and `/health/ready`. In a remote development environment with trusted HTTPS and Swagger enabled, open `https://<api-host>/swagger`.

For a custom local upload path, place it outside the repository or under the ignored repository-root `.local/` directory. Keep the tracked base and Development appsettings free of secrets. Use .NET User Secrets or an ignored `appsettings.Local.json` loaded explicitly by the local environment, and keep any `.env.example` limited to placeholders.
