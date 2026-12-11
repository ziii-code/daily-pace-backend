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
| `ReverseProxy__ClientIpHeader` | `X-Real-IP` for Railway ingress. The default for other proxies is `X-Forwarded-For`. |
| `Swagger__Enabled` | Set `true` in `RemoteDevelopment` to expose `/swagger` and `/openapi/v1.json`. Local `Development` defaults to enabled. Production always disables both. |

Railway terminates public TLS and adds `X-Forwarded-Proto: https` and `X-Real-IP`. Verify the actual immediate ingress addresses or precise ingress ranges for this service before configuring trust. Public DNS addresses and point-of-presence identifiers do not identify the backend peer. If stable peers cannot be verified, use an ingress you control with explicit peer addresses and header replacement. The app processes one trusted hop. Leave the framework-wide forwarded headers switch unset. Outside local Development, ordinary requests without a trusted HTTPS scheme are rejected. Use the HTTPS API URL directly from Vercel.

Sources [Railway public networking](https://docs.railway.com/networking/public-networking/specs-and-limits) and [ASP.NET Core forwarded-header trust](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/8/forwarded-headers-unknown-proxies?view=aspnetcore-10.0).

CORS allows `https://daily-pace.vercel.app` to make API requests with bearer authorization and content-type headers. Preview URLs require an explicit policy change.

## Secrets and service settings

Enter secrets in Railway service variables. For local development, continue using .NET User Secrets. Keep these values out of Git, Docker build arguments, image layers and command output.

| Variable | Purpose |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | MySQL connection string for the runtime account. Use the private MySQL host and port, database name and a dedicated account with only the data permissions the API needs. Format it as a MySQL .NET connection string, including proper quoting for special characters. Use `SslMode=VerifyFull` when the MySQL deployment provides a verifiable TLS certificate and matching hostname. |
| `Jwt__Issuer`, `Jwt__Audience` | Stable identifiers for this deployment. |
| `Jwt__SigningKey` | Base64 encoding of 32–128 cryptographically random bytes. Keep it stable across restarts. |
| `EmailVerification__HmacKey` | A separate, stable Base64-encoded secret of 32–128 random bytes for email verification and recovery credentials. |
| `EmailVerification__Smtp__Host`, `EmailVerification__Smtp__Port` | TLS-capable SMTP endpoint when outbound SMTP is supported. Port 465 uses implicit TLS. Other ports use STARTTLS. |
| `EmailVerification__Smtp__From`, `EmailVerification__Smtp__Username`, `EmailVerification__Smtp__Password` | Authorized sender address and SMTP credentials. |
| `EmailVerification__Smtp__UseLocalMailpit` | Omit or set `false` in Railway. Keep Mailpit local. |
| `FileStorage__RootPath` | `/data/uploads` for the Railway-mounted volume. |
| `RAILWAY_RUN_UID` | Set to `0` for the Railway-mounted volume. The entrypoint prepares its private uploads directory and drops to the unprivileged `app` user before starting .NET. |

Mount a Railway volume at `/data`. Keep the API at one instance while it uses local file storage and in-process background queues and limits. Coordinate volume and database backups because the database tracks uploaded pictures. The default image runs as a non-root user. Custom storage mounts must be pre-provisioned for that user.

Source [Railway volumes](https://docs.railway.com/volumes).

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

The current MailKit sender handles verification, recovery and password-change messages. Railway Free, Trial and Hobby plans require an HTTPS email provider. On plans with outbound SMTP, verify delivery separately from the deployment health check.

For HTTPS delivery, use Resend's email API with a verified sending domain, SPF/DKIM and a dedicated send-only key. Implement the existing `IEmailSender` and `IPasswordRecoveryEmailSender` interfaces through a typed `HttpClient`, preserving the current templates and Mailpit for local development. Send to `POST https://api.resend.com/emails` over TLS and keep its bearer key and message bodies out of logs. The HTTPS sender is a separate integration and is required before verification and recovery can work on an SMTP-restricted Railway plan.

Sources [Railway outbound networking](https://docs.railway.com/networking/outbound-networking) and [Resend Send Email API](https://resend.com/docs/api-reference/emails/send-email).

## Local verification

```powershell
dotnet build Pace.slnx
dotnet test Pace.slnx
docker build -t daily-pace-api:railway-local .
```

Use the existing isolated MySQL test configuration for DB-writing integration tests. For a local container smoke test, supply the runtime variables from a private environment, attach a disposable uploads volume and publish the chosen `PORT` on loopback. Probe `/health/live` and `/health/ready`. In a remote development environment with trusted HTTPS and Swagger enabled, open `https://<api-host>/swagger`.

For a custom local upload path, place it outside the repository or under the ignored repository-root `.local/` directory. Keep the tracked base and Development appsettings free of secrets. Use .NET User Secrets or an ignored `appsettings.Local.json` loaded explicitly by the local environment, and keep any `.env.example` limited to placeholders.
