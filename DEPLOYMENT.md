# Deploying Daily Pace to Railway

Use the [Batch 8 deployment checklist](BATCH_8_DEPLOYMENT_CHECKLIST.md) for coordinated migration, secrets, grants, smoke testing and rollback.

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

For Railway remote development, keep both environment names at `RemoteDevelopment`. After review, deploy the compatible build and the following settings together. Earlier builds reject the three-host list.

```dotenv
RailwayIngress__Enabled=true
AllowedHosts=api.dailypace.com.ng;daily-pace-backend-production.up.railway.app;healthcheck.railway.app
```

Railway supplies `RAILWAY_PUBLIC_DOMAIN`, `RAILWAY_SERVICE_ID`, `RAILWAY_ENVIRONMENT_ID`, and `PORT`. The public domain must be one of the two listed API hosts and present in `AllowedHosts`. The health host is mandatory. Only configured API hosts accept application traffic. Keep both domain mappings and TLS certificates active during transition. Keep the backend and MySQL free of public TCP proxies.

Verify HTTPS GET `/health/live` and `/health/ready` on both API hosts before switching the Vercel rewrite. Test login and CSRF-protected logout through each frontend. Rolling back to the previous binary requires restoring the Railway-generated primary domain and its original two-host configuration first.

This mode relies on Railway's TLS termination for public HTTP ingress and encrypted WireGuard transport to the API, including traffic on the private network. The API listener receives internal HTTP and ignores forwarding headers. Same-environment callers may be able to reach the API and set a valid Host, but cannot change abuse partitions or bypass JWT and session validation by sending headers. The healthcheck hostname can reach only the health endpoints. Each API hostname sends HSTS. This mode assumes there is no separate unencrypted route to the API. Use a private Railway MySQL address and verified runtime permissions as before.

Railway limits each replica to 120 requests/minute and 16 concurrent requests before authentication. Health probes are exempt. A validated user has 90 requests/minute across sessions. Login allows 8 attempts per normalized email and 30 admitted attempts across the shared address per minute. Password change allows 5 per user per minute.

Registration, verification, resend, forgot-password and reset-code verification share the infrastructure guard before binding. Each then allows 8/minute per normalized email and 30 admitted requests/minute per endpoint. These admission limits do not change OTP lifetime, cooldown or database attempt counters. Refresh, logout and reset completion have separate 30/minute endpoint limits. Rejected requests return 429 with `Retry-After`. Full recovery or resend queues return 503 with `Retry-After` before checking account existence.

Railway provides no verified anonymous client identity in this mode. Shared admission and infrastructure limits can still be exhausted. Never partition on caller-supplied forwarding headers. Credential windows retain only keyed email digests and have fixed capacities. Railway uses exact validated user IDs with idle partition eviction. Outside Railway only address buckets use bounded hashes, so IP collisions can share quota. General API and email admission limits are local to one replica and reset on restart. Login and password-change windows persist in MySQL. Review edge protection before scaling. Monitor the `Pace.Security` meter's `pace.security.rejections` counter by fixed category. Public production requires a separate ingress and abuse-control review.

Outside this mode, keep the existing explicit proxy allowlist and HTTPS enforcement. Leave framework-wide forwarded header switches unset in every environment.

Sources [Railway public networking](https://docs.railway.com/networking/public-networking/specs-and-limits), [Railway private transport](https://docs.railway.com/networking/private-networking/how-it-works), and [ASP.NET Core forwarded-header trust](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/8/forwarded-headers-unknown-proxies?view=aspnetcore-10.0).

CORS allows `https://dailypace.com.ng` and `https://daily-pace.vercel.app` to make API requests with bearer authorization and content-type headers. Preview URLs require an explicit policy change.

In the Vercel frontend project, add `www.dailypace.com.ng` as a redirect domain. Configure the DNS record Vercel specifies and verify TLS issuance. Set a permanent 308 redirect to `https://dailypace.com.ng`, preserving the path and query string. Check both HTTP and HTTPS with a nested URL before rollout. Keep `www` out of CORS, browser session origins and API hosts.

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

## Batch 7 notification workers and Web Push

Run the controlled migration job above before starting the updated API. Check the following history entries in order.

| Migration | Operational effect |
| --- | --- |
| `20261226160000_ScheduleFinancialChecks` | Adds and indexes the next UTC evaluation on user preferences. |
| `20261226170000_AddScheduledNotifications` | Adds schedule settings, summary snapshots and savings plan references. Resets enabled accounts for a fresh check. |
| `20261226180000_PersonalRemindersAndWebPush` | Adds personal reminders, inbox reminder references, devices and durable delivery jobs. |

Allow time for the initial backlog. Keep the API running continuously with database connectivity. The scheduler cannot run while the process sleeps. An overdue check evaluates current conditions and can skip elapsed windows. Back up before rollback. Downgrading can discard reminder, device, queue and schedule data.

### Worker configuration

Both workers run inside the API through `AddHostedService`. There is no separate cron command, worker port, interval variable or enable flag. Keep the single replica recommended above. Do not start a second copy of the API for the workers.

| Worker | Startup and scheduling |
| --- | --- |
| `FinancialNotificationWorker` | Always starts. Checks up to 64 accounts every minute, or after one second for a full batch. Failed account checks defer five minutes. The account lock serializes scheduling, manual sync and writes. |
| `PushWorker` | Starts polling only with valid VAPID settings. Processes up to 32 jobs per pass and waits ten seconds, or one second after a full batch. An HTTP request has a 15-second timeout. |

The inbox and device jobs are saved together. The delivery key is the notification and device pair. A worker claims a two-minute lease before sending. After a crash, another pass can reclaim the job. Delivery is at least once at the attempt level. A crash after provider acceptance can repeat a send. Use the notification ID as the browser tag. The worker rechecks account status, ownership, read state and preferences. Terminal jobs leave the queue. A removed job alone does not establish successful delivery.

Transient failures have up to six attempts with delays of 1, 2, 4, 8 and 16 minutes. A longer provider `Retry-After` takes precedence within the 24-hour job lifetime. Provider TTL is one hour. HTTP 404/410 removes the subscription and cascades its queued jobs. Failed delivery leaves the inbox intact.

### VAPID secrets

Supply the following to the API runtime through protected environment configuration. Keep the private key out of source, images, browser bundles, logs and migration jobs. Generate a separate P-256 signing pair per environment with a trusted VAPID key generator. Preserve the pair across restarts.

| Variable | Expected value |
| --- | --- |
| `WebPush__PublicKey` | Uncompressed 65-byte P-256 public point, unpadded base64url (87 characters). This is the public application server key. |
| `WebPush__PrivateKey` | Matching 32-byte private scalar, unpadded base64url (43 characters). Server secret. |
| `WebPush__Subject` | Monitored `mailto:` address or HTTPS contact URI. Replace any development placeholder before real use. |

The API validates the pair and contact format. Missing or invalid settings disable dispatch and return 503 for public-key and subscription creation requests. In-app notifications and unsubscribe still work. Restart after configuration changes. Key rotation requires existing browsers to unsubscribe and subscribe with the new public key. Plan that transition before replacing a key. See [VAPID authentication](https://www.rfc-editor.org/rfc/rfc8292.html).

Allow DNS and direct outbound HTTPS over public IPv4 on port 443 to `fcm.googleapis.com`, `updates.push.services.mozilla.com` and `web.push.apple.com`. Only supported provider path patterns pass validation. Redirects and proxy use are disabled. Protect database backups and connection access because device rows contain endpoint capabilities and subscription secrets. Do not log subscription payloads.

### Verification and rollout

1. Verify applied migrations and watch for poll failures, accumulating overdue checks and overdue delivery leases. Inspect aggregate counts only.
2. With authentication, check `GET /api/push/public-key` returns the intended public key. Confirm that the frontend serves the service worker over HTTPS and has the routes in [the frontend handoff](BATCH_7_FE_HANDOFF.md).
3. Local tests used a mock HTTP handler for encrypted, VAPID-signed requests, retries, preference changes and expired-device removal. No external provider or phone was contacted.
4. A separate authorized device acceptance test is required. With a consenting test account, verify a real notification with the app closed, click routing after authentication, multiple devices, opt-out and continued inbox access. Verify both Android and an installed iOS Home Screen app. Provider acceptance alone does not prove display.

## Batch 8.2 durable account email

The API writes registration, verification, password recovery and password-change mail to MySQL. Intake returns 202 after committing an encrypted request, even for an unknown account. A full intake returns a generic 503 with Retry-After. Outbox saturation rolls back registration or the credential change and returns 503. Mailgun acceptance does not confirm inbox delivery.

### Railway settings

Keep the current `EmailVerification__Provider=Mailgun`, `EmailVerification__Mailgun__ApiKey`, `EmailVerification__Mailgun__Domain`, `EmailVerification__Mailgun__Region`, `EmailVerification__Mailgun__From` and `EmailVerification__HmacKey`. The HTTP timeout remains 10 seconds. Set these service variables together on rollout. Replace the key placeholder with a sealed secret.

```dotenv
EmailOutbox__Enabled=true
EmailOutbox__ActiveKeyId=v1
EmailOutbox__Keys__v1=<base64-of-32-independent-random-bytes>
EmailOutbox__PollSeconds=5
EmailOutbox__BatchSize=20
EmailOutbox__MaxConcurrency=4
EmailOutbox__LeaseSeconds=60
EmailOutbox__MaxAttempts=5
EmailOutbox__MaxPendingPerPurpose=128
EmailOutbox__MaxActiveDeliveries=1000
EmailOutbox__RetentionDays=7
```

Generate 32 random bytes with a cryptographically secure password manager or secret manager and encode as standard Base64. Provision the secret separately for each environment. Keep a recoverable copy in the secret manager. Never print, commit, share with the frontend or reuse JWT, VAPID, provider or OTP keys. Each worker must have the same key ring. For rotation, provision `EmailOutbox__Keys__v2` on every instance first, then change `EmailOutbox__ActiveKeyId` to `v2`. Keep v1 until no nonterminal row uses it, old writers are gone and the backup recovery policy allows removal. Never replace a version in place. Restore a missing version before retry limits or expiry. Setting Enabled to false pauses processing. Do this only with email-producing traffic quiesced. There is no synchronous fallback.

### Controlled rollout

1. Back up MySQL. For the initial Batch 8.2 upgrade, verify the migration history ends at `20261226180000_PersonalRemindersAndWebPush`. Review the additive migration script using the migration procedure above. Avoid mixed versions by quiescing authentication writes and allowing both old in-memory queues and in-flight sends to drain.
2. Run `dotnet /app/Pace.Api.dll --migrate` from the reviewed image with the separate migration connection. Verify `20261231125026_DurableEmailDelivery` and three seeded counters (1 verification, 2 recovery, 3 outbound). Coordinate the runtime grants before starting the new API. Do not give the application DDL rights.
3. With a DBA connection, verify the actual database and the exact runtime account host. Substitute both placeholders below for the verified values. Preserve existing grants.

```sql
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`EmailDeliveryRequests` TO 'pace_runtime'@'<host>';
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`EmailOutbox` TO 'pace_runtime'@'<host>';
GRANT SELECT, UPDATE ON `<database>`.`EmailCapacityCounters` TO 'pace_runtime'@'<host>';
SHOW GRANTS FOR 'pace_runtime'@'<host>';
```

4. Start the new API with dispatch enabled, verify live and ready endpoints, and check the worker depth and oldest age. Check registration, resend, recovery and password-change notices with controlled accounts before reopening traffic. Confirm that provider acceptance clears ciphertext and attempts stop. Leave domains, cookie policy and ingress unchanged.

### Operations and rollback

Monitor backlog, oldest age, retries, provider credential pauses, missing keys, ambiguous results and counter drift. Alert on sustained backlog, polling errors, failed work and any ambiguous send. Look up the opaque outbox Id (32 hexadecimal digits without hyphens) in Mailgun Events using the `delivery_id` user variable. A lost response or expired sending lease becomes terminal Ambiguous. Compare available provider evidence with that ID and record the outcome in the incident log. Never requeue it, even when evidence is absent. A user can request a fresh OTP under the normal limits. A provider can still deliver a previously accepted message after the code becomes invalid.

Pending intake expires in two minutes. OTP mail keeps its original ten-minute deadline and is suppressed below 30 seconds remaining. Password-change notices expire after 24 hours. Retries use 15, 30, 60 and 120 seconds plus up to 20 percent jitter, respecting longer Retry-After within the deadline. Terminal processing erases encrypted content and key metadata. Cleanup removes terminal rows in batches after seven days. Database backups and binlogs follow their own retention schedules.

For rollback, stop new authentication writes and drain active work first. Resolve any uncertain sends as above. Stop every new worker before bringing back older API instances. Preserve the additive tables, key versions, counters and migration history. If draining is impossible, keep writes paused and recover the new worker first. Never replay old rows through the legacy queues. Do not run a down migration against pending work.

## Batch 8.3 persistent credential limits

Before startup, provision `SecurityCounters__HmacKey` as a sealed, independent standard Base64 encoding of 32 random bytes. Use the same secret across replicas and restarts, including development restarts. Never reuse the OTP, outbox, VAPID or JWT key. Changing the counter key creates new partitions. For planned rotation quiesce sign-ins and password changes for a full minute, then switch all writers together.

Review the additive migration `20261231130309_PersistentCredentialCounters`. The separate migration job (`dotnet /app/Pace.Api.dll --migrate`) applies all pending migrations, including Batch 8.2 if necessary. Verify the two seeded policy rows with Bucket zero. Grant only the following additional runtime access after substituting the verified database and account host.

```sql
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`CredentialCounters` TO 'pace_runtime'@'<host>';
```

Coordinate cutover across replicas. The first deployment starts empty windows. Verify sign-in, 429 with Retry-After and password change in an isolated environment. Rollback to 8.2 restores in-memory credential counters. Keep the additive table and secret intact.

Each policy locks its own guard row for the two-budget check and charge. The lock is released before password hashing or account mutation. Storage is capped per policy at 16,384 account keys and 8,192 address keys, plus the guard. Expiry uses MySQL UTC time. Each admission removes up to 64 expired rows and the scheduled sweep removes up to 512 per policy per minute. Monitor counter storage errors, cleanup warnings and lock waits. Missing guard rows or database failures cause generic HTTP 503 without local fallback. OTP challenges, retry counts and general API limits are unchanged.
