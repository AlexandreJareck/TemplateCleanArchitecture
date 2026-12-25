# Configuration secrets

Since Phase 22, no committed file carries a secret value. The tracked `appsettings*.json` files keep only non-secret settings (for example `JwtSettings:Issuer`, `JwtSettings:Audience`, `JwtSettings:DurationInMinutes`, `RabbitMqSettings:UserName`). Every secret comes from a non-committed source, and the WebApi fails at startup when a required one is missing. Validation messages name the key, never the value.

This page names configuration keys and environment variables only. Never copy a value into source, documentation, logs, issues or chat.

## Secret keys

| Configuration key | Environment variable | Required when | Startup behavior when missing |
|---|---|---|---|
| `JwtSettings:Key` | `JwtSettings__Key` | always | `JwtSettings:Key is required.` (or the minimum-length message below 32 UTF-8 bytes) |
| `ConnectionStrings:DefaultConnection` | `ConnectionStrings__DefaultConnection` | `UseInMemoryDatabase` is false | migrations fail at startup |
| `ConnectionStrings:IdentityConnection` | `ConnectionStrings__IdentityConnection` | `UseInMemoryDatabase` is false | migrations fail at startup |
| `ConnectionStrings:RedisConnection` | `ConnectionStrings__RedisConnection` | `CacheSettings:Enabled` is true outside Test | the product cache misses (fail-soft, unchanged) |
| `RabbitMqSettings:Password` | `RabbitMqSettings__Password` | `RabbitMqSettings:Enabled` is true | `RabbitMqSettings requires ... credentials ...` |
| `ConnectionStrings:BlobStorage` | `ConnectionStrings__BlobStorage` | `FileStorageSettings:Enabled` is true outside Test (Phase 30; `true` in the Worker's `appsettings.json` and in Compose) | `ConnectionStrings:BlobStorage is required when FileStorageSettings:Enabled is true.` |
| — (Compose only) | `AZURITE_ACCOUNT_KEY` | Compose | Azurite rejects the account; report outputs fail with `report.storage-unavailable` and downloads answer 503 |
| `ApprovalWorkflowSettings:Key` | `ApprovalWorkflowSettings__Key` (Compose: `APPROVAL_WORKFLOW_KEY`) | `ApprovalWorkflowSettings:Enabled` is true in the WebApi or the Worker (Phase 31; `false` in the WebApi profiles, `true` in Compose), and always in the WorkflowFunctions host | `ApprovalWorkflowSettings:Key must be configured with at least 32 characters.` (client) or a WorkflowFunctions startup failure naming the key |
| `EmailSettings:Password` | `EmailSettings__Password` (Compose: `EMAIL_PASSWORD`) | `EmailSettings:UserName` is set in the Worker | `EmailSettings:UserName and EmailSettings:Password must be configured together.` |
| `TwoStepSettings:Key` | `TwoStepSettings__Key` (Compose: `TWO_STEP_SIGN_IN_KEY`) | somebody should be able to turn on two-step sign-in (SEC-013) | the WebApi starts, the feature is unavailable, and **accounts that already use it cannot sign in** (`503 auth.two-step-unavailable`); a key below 32 UTF-8 bytes fails startup |
| `AzureWebJobsStorage` | `AzureWebJobsStorage` | always in the WorkflowFunctions host | the Functions host does not start; Compose builds it from `AZURITE_ACCOUNT_NAME`/`AZURITE_ACCOUNT_KEY` against the separate `workflow-storage` Azurite |

`InitialAdministrator:Password` (`InitialAdministrator__Password`; Compose: `INITIAL_ADMIN_PASSWORD`) is needed only together with `InitialAdministrator:UserName` (`INITIAL_ADMIN_USER_NAME`), to create the first administrator while no user has the `Administrator` role (USR-002). It is a temporary password that must be changed at the first sign-in; remove both values afterwards.

Phase 30 adds `ConnectionStrings:BlobStorage` (an Azure Blob-compatible connection string with an account key) and, for Compose, the Azurite account name `AZURITE_ACCOUNT_NAME` (not secret) and key `AZURITE_ACCOUNT_KEY` (Base64, for example 32 hexadecimal characters). Compose builds the connection string from them; the published Azurite development account is never used. Disabled storage (`FileStorageSettings:Enabled` false) needs no key: report attempts then retry with `report.storage-unavailable` and downloads answer 503.

Phase 31 adds `ApprovalWorkflowSettings:Key`, the shared key of the internal HTTP boundary between the WebApi/Worker and the WorkflowFunctions host (header `X-Workflow-Key`, compared in constant time over SHA-256 digests). It is at least 32 characters from a secure generator, is never sent to the browser and is never logged; Compose renders it from `APPROVAL_WORKFLOW_KEY` into the `webapi`, `worker` and `workflow-functions` services. `AzureWebJobsStorage` is the Durable task-hub connection string (Azure Storage provider, SP-3): locally it points at the dedicated `workflow-storage` Azurite with the same synthetic account as the report storage; `local.settings.example.json` holds empty values only and the real `local.settings.json` is git-ignored. A wrong or missing key answers 401 from the Functions boundary, which the client reports as `approval.workflow-unavailable` (503) without changing any decision. Rotate it by replacing the value and restarting the three services together; running orchestrations are unaffected because Durable history never holds the key.

Phase 24 adds no new secret key. The CSRF HMAC key of the browser session is derived with HKDF-SHA256 from `JwtSettings:Key` (decision D24-3), so rotating the signing key also invalidates every CSRF binding and every access token, and every refresh then fails CSRF validation: users sign in again. Refresh tokens are never configuration; only their SHA-256 hashes are stored in the application database.

`TwoStepSettings:Key` encrypts the key of every authenticator app and signs the recovery codes, so **keep a copy of it outside the database backup and never change it casually**. There is no re-encryption: after a change, or a loss, no stored app or recovery code works, and an administrator removes the second step of each person (USR-008), who then turns it on again. When the administrators are locked out too, put the previous key back. `TwoStepSettings:Issuer` (not secret, default `Procurement Hub`) is the name that the app shows.

## Non-secret session and browser settings (Phase 24)

These keys are committed with their policy-version-1 values and may be overridden per profile like any other setting.

| Configuration key | Environment variable | Default | Meaning |
|---|---|---|---|
| `SessionSettings:AbsoluteLifetime` | `SessionSettings__AbsoluteLifetime` | `7.00:00:00` | session family absolute limit (SEC-002) |
| `SessionSettings:IdleTimeout` | `SessionSettings__IdleTimeout` | `12:00:00` | idle limit, slid by each refresh (SEC-002) |
| `SessionSettings:ReuseGraceWindow` | `SessionSettings__ReuseGraceWindow` | `00:00:10` | concurrent-refresh grace (SEC-003/004) |
| `SessionSettings:MaxActiveFamilies` | `SessionSettings__MaxActiveFamilies` | `5` | active sessions per user (SEC-010) |
| `SessionSettings:RateLimitPermitLimit` | `SessionSettings__RateLimitPermitLimit` | `10` | login/refresh requests per partition per window (SEC-007) |
| `SessionSettings:RateLimitWindow` | `SessionSettings__RateLimitWindow` | `00:01:00` | rate-limit window |
| `ReverseProxySettings:KnownNetworks` | `ReverseProxySettings__KnownNetworks__0`, ... | empty (Compose: Docker's default private ranges) | networks (CIDR) of the reverse proxies whose `X-Forwarded-For` gives the client address to the rate limits and the audit; when empty the header is ignored |
| `Cors:AllowedOrigins` | `Cors__AllowedOrigins__0`, ... | empty (Development `https://localhost:4200`, Test `https://spa.template.test`) | explicit cross-origin browser origins; also the allow-list of the session `Origin` check besides the API's own origin |
| `Cors:AllowCredentials` | `Cors__AllowCredentials` | `false` | the same-origin SPA does not need credentialed CORS |
| `Cors:RequireAllowedOrigins` | `Cors__RequireAllowedOrigins` | `false` | `true` makes an empty origin list fail startup (`Cors:AllowedOrigins is required ...`) |

Wildcard origins, origins with a path, query or user information and non-HTTP(S) schemes fail startup with a message naming the key position only. The session cookies (`__Secure-ph_refresh`, `XSRF-TOKEN`) are not configurable; they are `Secure` in every profile, so local browser use needs the HTTPS development certificate.

## Optional enrichment providers (Phase 25)

`BrasilApiSettings` (CNPJ and CEP lookups) and `BcbPtaxSettings` (Banco Central PTAX rates) carry no secret: both public services need no credential. Both are **disabled in every committed profile**, and the Test environment always uses the disabled adapter, so no build, test or Compose run calls a production provider. Enabling one is an explicit operator decision (`BrasilApiSettings__Enabled=true`) and is subject to the provider's usage terms (BrasilAPI asks for human-like request volumes; see `docs/refactoring/phase-25-report.md`).

| Configuration key (both sections) | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | `false` answers every lookup with `503 integration.provider-unavailable` (reason `disabled`) without network access |
| `BaseUrl` | `https://brasilapi.com.br/api/`, `https://olinda.bcb.gov.br/olinda/servico/PTAX/versao/v1/odata/` | absolute https URL ending with `/`, without credentials or query (http only for loopback) |
| `Timeout` | `00:00:05` | per-attempt timeout (INT-001), 0–30 s |
| `MaxRetries` | `2` | retries for timeout, network error, 408 and 5xx only; never for 429 (0–2) |
| `RetryDelay` | `00:00:00.200` | attempt n waits n × this value (0–5 s) |
| `CircuitBreakerFailureThreshold` | `5` | consecutive failed calls that open the circuit (1–100) |
| `CircuitBreakerBreakDuration` | `00:00:30` | open-circuit duration before one trial call (up to 30 min) |

Environment variables follow the usual form, for example `BrasilApiSettings__Enabled` and `BcbPtaxSettings__Timeout`. Invalid values fail startup with a message naming the section only.

## E-mail to suppliers and internal users

The Worker sends the quotation and purchase-order messages to suppliers, and the approval and report messages to internal users, through any SMTP server (`EmailSettings`). The channel is **disabled in every committed profile**; when it is off, notifications are recorded locally as before. Compose turns it on and points it to Mailpit, which captures every message and delivers none: open <http://localhost:8025> (`MAILPIT_PORT`, loopback only).

| Configuration key | Compose variable | Default | Meaning |
|---|---|---|---|
| `Enabled` | `EMAIL_ENABLED` | `false` (Compose `true`) | turns the channel on |
| `Host`, `Port` | `EMAIL_HOST`, `EMAIL_PORT` | empty, `587` (Compose `mailpit`, `1025`) | SMTP server |
| `Security` | `EMAIL_SECURITY` | `StartTls` (Compose `None`) | `Tls` (usually port 465), `StartTls` (usually 587) or `None`; never falls back to plain text, and `None` refuses credentials |
| `UserName`, `Password` | `EMAIL_USER_NAME`, `EMAIL_PASSWORD` | empty | credentials, configured together |
| `FromAddress` | `EMAIL_FROM_ADDRESS` | empty (Compose: a fictitious `.test` address) | sender; a real provider accepts only a verified domain |
| `ReplyToAddress` | `EMAIL_REPLY_TO_ADDRESS` | empty | where suppliers answer |
| `IdempotencyHeaderName` | `EMAIL_IDEMPOTENCY_HEADER` | empty | header that lets the provider discard a repeated send |
| `ApplicationUrl` | `EMAIL_APPLICATION_URL` | empty (Compose: the local web application) | address used by the links of internal messages; empty sends them without a link and turns access links off |

The WebApi reads only `Enabled` and `ApplicationUrl`, to know whether first-access and forgotten-password links can be delivered. **Give both hosts the same values** (Compose does). With either missing, those requests answer `503 auth.access-link-unavailable`, and an administrator uses temporary passwords instead.

When the channel is on, the Worker also needs `ConnectionStrings:IdentityConnection`, from which it reads the names and addresses of internal users.

To send for real through Resend: verify the domain in the provider, create an API key and set only in `.env` `EMAIL_HOST=smtp.resend.com`, `EMAIL_PORT=465`, `EMAIL_SECURITY=Tls`, `EMAIL_USER_NAME=resend`, `EMAIL_PASSWORD` (the API key), `EMAIL_FROM_ADDRESS` (the verified domain) and `EMAIL_IDEMPOTENCY_HEADER=Resend-Idempotency-Key`; then recreate the Worker. Set `EMAIL_APPLICATION_URL` to the public address of the application. **Check the supplier contacts and the user addresses first**: from that moment real addresses receive messages. Another provider needs only its own values.

`EmailDispatchSettings` (Worker, no secret) controls the queue: `PollInterval`, `BatchSize`, `MaxAttempts`, `LeaseDuration`, `FirstRetryDelay` and `MaxRetryDelay`.

## Antivirus for attachments

The WebApi can scan every uploaded file with ClamAV (`MalwareScanSettings`, no secret). It is **disabled in every committed profile**; Compose turns it on and runs ClamAV in the `antivirus` container.

| Configuration key | Compose variable | Default | Meaning |
|---|---|---|---|
| `Enabled` | `ANTIVIRUS_ENABLED` | `false` (Compose `true`) | scans uploads; when on, an upload is refused while ClamAV does not answer |
| `Host`, `Port` | — | empty, `3310` (Compose `antivirus`) | address of `clamd` |
| `Timeout` | — | `00:00:30` | connection, transfer and verdict of one file, up to 5 minutes |
| `MaxSignatureAge` | — | `7.00:00:00` | older signatures make `/health/ready` report `malware-scanner` as degraded |

`clamd` has no authentication or encryption: keep its port on a private network. The container needs about 1.3 GB of memory, and more for a moment during the daily signature update, which it downloads from `database.clamav.net`. To run without it, set `ANTIVIRUS_ENABLED=false` and start with `docker compose up -d --scale antivirus=0`.

Files accepted while the antivirus was off are not scanned later.

## Sources by profile

| Profile | Source |
|---|---|
| Development (`dotnet run`, Visual Studio) | `dotnet user-secrets` (the WebApi project already has a `UserSecretsId`); environment variables override it |
| Docker Compose | the git-ignored `.env`, rendered into the `webapi` service (`JwtSettings__Key=${JwtSettings__Key}`, connection strings and RabbitMQ credentials from `POSTGRES_*`, `REDIS_PASSWORD` and `RABBITMQ_DEFAULT_*`); `.env.example` holds placeholders only |
| Production | environment variables or the deployment's secret store; Production never reads user secrets |
| Test (functional suite) | `CustomWebApplicationFactory` generates a random signing key and a random synthetic broker password for each host, in memory only |
| Validation scripts | `compose-baseline.ps1`, the rehearsal scripts and `capture-api-baseline.ps1` generate a per-run key with `RandomNumberGenerator`; it lives only in the process environment or the run's git-ignored env file under `artifacts/validation` and is never printed |

## Development setup (one time per machine)

Run from the repository root. The first command generates a 48-byte key with a cryptographically secure generator and stores it without printing it.

```powershell
$bytes = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "JwtSettings:Key" ([Convert]::ToBase64String($bytes)) --project Src\Presentation\Template.WebApi
```

When running against local PostgreSQL, Redis and RabbitMQ, store their connection details the same way, replacing each placeholder:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Username=<user>;Password=<password>;Database=TemplateCleanArch;SearchPath=public" --project Src\Presentation\Template.WebApi
dotnet user-secrets set "ConnectionStrings:IdentityConnection" "Host=localhost;Port=5432;Username=<user>;Password=<password>;Database=TemplateCleanArchIdentity;SearchPath=public" --project Src\Presentation\Template.WebApi
dotnet user-secrets set "ConnectionStrings:RedisConnection" "localhost:6379,password=<password>" --project Src\Presentation\Template.WebApi
dotnet user-secrets set "RabbitMqSettings:Password" "<password>" --project Src\Presentation\Template.WebApi
dotnet user-secrets set "FileStorageSettings:Enabled" "true" --project Src\Presentation\Template.WebApi
dotnet user-secrets set "ConnectionStrings:BlobStorage" "DefaultEndpointsProtocol=http;AccountName=<account>;AccountKey=<base64-key>;BlobEndpoint=http://127.0.0.1:10000/<account>;" --project Src\Presentation\Template.WebApi
```

The Worker reads the same keys (`ConnectionStrings:BlobStorage`, `ConnectionStrings:DefaultConnection`, `RabbitMqSettings:Password`) from its environment or its own user secrets.

`dotnet user-secrets list --project Src\Presentation\Template.WebApi` prints values, so avoid it on shared screens or recorded sessions.

## Docker Compose setup

Copy `.env.example` to `.env` (git-ignored) and replace every `CHANGE_ME`. For `JwtSettings__Key`, generate the value with the command shown in `.env.example` and paste it into `.env`. Never commit `.env`. To check the rendering without your real `.env`, run `docker compose --env-file .env.example config -q`.

## Rotation procedure

1. Generate a new key with a cryptographically secure generator (at least 32 bytes; the commands above use 48).
2. Store it in the profile's source: `dotnet user-secrets set "JwtSettings:Key" ...` (Development), `JwtSettings__Key` in `.env` (Compose), or the deployment's secret store (Production).
3. Restart the WebApi. Every token signed with the previous key fails validation (401), and clients authenticate again. There is no dual-key window (owner decision D4, Phase 22).
4. Never reuse a previous key. The key committed before Phase 22 is compromised and must not be used anywhere. It was removed from every branch by the D6 history rewrite (2026-10-18), but old clones and GitHub pull-request refs may still hold it.

## Guard rails

- `Tests/Template.Architecture.Tests/CommittedSecretsTests.cs` fails when a committed `appsettings*.json` or `launchSettings.json` has a non-empty value under a property ending in `Key`, `Password`, `Pwd`, `Secret` or `Token`, or a connection string with a password, and when a Compose file or `.env.example` assigns `JwtSettings__Key` anything other than `${JwtSettings__Key}` or `CHANGE_ME`.
- `scripts/secret-scan.ps1` applies the same structural rule and also checks that the compromised pre-Phase 22 key value appears in no tracked or untracked, non-ignored file and in no validation evidence. `run-phase-validation.ps1` runs it as step `13-secret-scan`.
