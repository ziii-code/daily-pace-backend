# Daily Pace Batch 8 deployment checklist

Use this checklist for the reviewed 8.1–8.4 backend release. Keep production writes and smoke tests behind release approval. Record only timestamps, revision IDs, status codes, counts and outcomes.

## Prepare

- [ ] Confirm the approved Git revision, previous working image and available rollback operator. Verify isolated tests, reviewed migration SQL, a recent encrypted MySQL backup and a tested restore procedure.
- [ ] Check `__EFMigrationsHistory`. The pre-Batch 8 baseline ends with `20261226180000_PersonalRemindersAndWebPush`. If upgrading a partial deployment, confirm the history is a prefix of the reviewed release. Stop on unexpected drift.
- [ ] Keep the existing HTTPS mappings, `RailwayIngress__Enabled`, exact `AllowedHosts`, CORS and CSRF origins, JWT settings, cookie policy and VAPID settings. Keep one replica for in-memory API limits. Railway anonymous requests still share infrastructure capacity.
- [ ] Keep `EmailVerification__Provider=Mailgun` and the existing `EmailVerification__Mailgun__ApiKey`, `EmailVerification__Mailgun__Region`, `EmailVerification__Mailgun__Domain` and `EmailVerification__Mailgun__From`. Preserve `EmailVerification__HmacKey` so outstanding OTPs and reset grants remain valid.
- [ ] Generate **two different** cryptographically random 32-byte secrets in the secret manager. Encode each as standard Base64. Seal `EmailOutbox__Keys__v1` and `SecurityCounters__HmacKey` separately. Never reuse existing keys. For existing installations preserve the active key ID, all needed key versions and the counter key across every restart. Recover missing keys before proceeding. Store backup keys separately from database backups.
- [ ] Set `EmailOutbox__Enabled=true` and `EmailOutbox__ActiveKeyId=v1` on first deployment. Verify defaults against [Railway settings](DEPLOYMENT.md#railway-settings). Keep old key versions until pending rows and backup recovery no longer require them. Avoid counter key rotation during rollout.
- [ ] Keep `ConnectionStrings__DefaultConnection` restricted to runtime privileges. Provide `ConnectionStrings__MigrationConnection` only to the controlled migration job. Verify actual schema and MySQL account host. Disable request body, credential header and query value capture in upstream logs and tracing.

## Cutover

- [ ] Quiesce authentication writes. Drain existing queues and in-flight sends. Stop old writers before introducing durable workers. Allow a full minute for old in-memory credential windows to expire when crossing the 8.3 boundary.
- [ ] Using the reviewed image and migration connection, run `dotnet /app/Pace.Api.dll --migrate` once. Check both additive migrations in order. MySQL DDL can partially commit. Inspect history and tables before retrying a failed migration.
  1. `20261231125026_DurableEmailDelivery` creates EmailDeliveryRequests, EmailOutbox and EmailCapacityCounters. Verify counter IDs 1, 2 and 3.
  2. `20261231130309_PersistentCredentialCounters` creates CredentialCounters. Verify the permanent Bucket 0 rows for policies 1 and 2.
- [ ] Have a DBA substitute the verified database and host below, retain existing grants and check the effective grants before starting the API. Never grant schema changes or global access to the runtime identity.

```sql
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`EmailDeliveryRequests` TO 'pace_runtime'@'<host>';
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`EmailOutbox` TO 'pace_runtime'@'<host>';
GRANT SELECT, UPDATE ON `<database>`.`EmailCapacityCounters` TO 'pace_runtime'@'<host>';
GRANT SELECT, INSERT, UPDATE, DELETE ON `<database>`.`CredentialCounters` TO 'pace_runtime'@'<host>';
SHOW GRANTS FOR 'pace_runtime'@'<host>';
```

- [ ] Start the approved revision with keys and grants in place. Verify no competing legacy worker. Confirm no migration, key, counter, provider or cleanup errors. Check queue depth, oldest age and leases.

## Production smoke tests

Use only authorized, controlled test accounts and mailboxes. Keep concurrency, saturation, provider failure injection and deliberate lockout tests in isolated MySQL.

- [ ] Verify the active revision and HTTPS 200 from `/health/live` and `/health/ready` on both `api.dailypace.com.ng` and `daily-pace-backend-production.up.railway.app`.
- [ ] Verify registration 201, the existing duplicate 409, generic resend and forgot-password 202 responses, a single Mailgun message per eligible challenge and actual mailbox receipt. Inspect aggregate terminal cleanup without retrieving payloads.
- [ ] Confirm invalid and reused OTPs return generic 400, valid verification succeeds and failed login returns generic 401. Verify browser login and CSRF-protected writes through both approved frontend origins. Confirm refresh rotation, password-change notice and revocation of old JWT, refresh and cookie sessions after reset.
- [ ] Verify logs contain no addresses, codes, reset grants, passwords, session IDs, cookie values or bearer tokens. Inspect aggregate 429 counts and Retry-After if observed. Resume traffic gradually and watch for sustained 503s, lock waits, stale work or ambiguous sends.

## Rollback

- [ ] Stop authentication writes on failed smoke checks. Preserve backups, history, key versions and all four tables. Drain outstanding work or recover the current worker first. For ambiguous sends reconcile opaque delivery IDs against Mailgun events. Never replay uncertain mail.
- [ ] Stop the new worker before restoring an image using legacy queues. Restore the previous reviewed image and matching settings. Crossing back before 8.3 loses shared counter enforcement. Allow a full window before reopening authentication. Never run destructive down migrations against pending work.
- [ ] Repeat health, sign-in and mail checks before restoring traffic. If schema or key recovery is uncertain, keep authentication writes paused and escalate to the release operator.
