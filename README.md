# Badminton Court Management

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)
![PostgreSQL 14+](https://img.shields.io/badge/PostgreSQL-14%2B-4169E1)
![Docker](https://img.shields.io/badge/Docker-available-2496ED)

An ASP.NET Core backend for managing badminton facilities. Players can check court availability, reserve and pay for court time, and find other players. Owners, managers, and staff use branch-scoped APIs to manage bookings, staff, sales, and inventory. The API also provides administration endpoints for users, roles, permissions, owners, and branches.

## Features

| Area | Implemented workflows |
| --- | --- |
| Accounts and access | Registration, email or phone login, JWT access and refresh tokens, logout, email password recovery, and profile management |
| Branches and courts | Branch and court administration, operating hours, amenities, availability, and court status |
| Booking | Price calculation, customer bookings, branch booking lists and details, counter payments, temporary court selections, and expiring payment holds |
| Payments | SePay QR transfers, authenticated webhooks, and transaction reconciliation. MoMo has a separate create, query, and IPN integration |
| Staff | Branch assignments, staff management, and email activation invitations with resend controls |
| Player matching | Room drafts and publishing, preference-based scoring, join requests, approvals, and room locking |
| POS and inventory | Branch product catalogs, checkout, transfer QR intents, invoices, stock adjustments, and goods receipts |
| Reporting | Branch business statistics, booking and sales detail, and operating expense entries |
| Realtime and media | Live court status, booking-confirmation inbox and read state, image uploads, and profile avatars |

## Technology stack

Versions shown are direct package references.

| Area | Technology | Purpose |
| --- | --- | --- |
| Runtime | .NET 8, C#, ASP.NET Core Web API | REST controllers, configuration, middleware, hosted services, and SignalR |
| Persistence | PostgreSQL, EF Core 8.0.15, Npgsql EF provider 8.0.4, Dapper 2.1.66 | Relational storage, tracked entities, and parameterized SQL |
| Hold coordination | StackExchange.Redis 3.4.31, RedLock.net 2.3.2 | Booking-hold caching and distributed locking |
| Application | MediatR 12.4.1, FluentValidation 11.11.0 | Command and query dispatch and validation |
| Security | JwtBearer 8.0.15, BCrypt.Net-Next 4.0.3 | JWT validation and password hashing |
| Integrations | SePay, MoMo, CloudinaryDotNet 1.29.3, MailKit 5.0.0 | Payment processing, media storage, and SMTP |
| Tooling | Serilog.AspNetCore 8.0.3, Swashbuckle.AspNetCore 6.6.2, xUnit 2.8.1, Docker | Logging, OpenAPI, testing, and packaging |

## Architecture

The solution uses a layered architecture with inward project dependencies. The API composes the layers through dependency injection. Controllers use MediatR command and query handlers or call services directly, depending on the feature. Application use cases depend on repository abstractions. Infrastructure implements those abstractions and connects to storage and providers.

```mermaid
flowchart TD
    Client["HTTP and SignalR clients"] --> API["API"]
    API --> Application["Application"]
    API --> Infrastructure["Infrastructure"]
    Infrastructure --> Application
    Application --> Domain["Domain"]
    Infrastructure --> Domain
    Infrastructure --> PostgreSQL[("PostgreSQL")]
    Infrastructure --> Redis[("Redis")]
    Infrastructure --> Providers["Payment, media, and email providers"]
```

- The API adds a correlation ID, handles exceptions centrally, and applies JWT authentication, rate limits, and authorization. Controller model binding handles malformed inputs. FluentValidation also runs in the MediatR pipeline.
- EF Core provides a pooled `ApplicationDbContext` registered as `IUnitOfWork`. Dapper repositories execute feature-specific SQL and explicitly manage transactions for operations such as court selection conversion and payment settlement.
- Domain entities can record domain events. Booking confirmation has a PostgreSQL transactional outbox. A trigger records confirmation in the same transaction as the booking change. A hosted worker processes the event into an inbox entry and publishes a SignalR notification.
- Hosted services also expire payment holds and court selections, reconcile SePay transfers, and check player-match consistency.

## Project structure

```text
CourtsBookingManagement.Backend/
├── CourtBookingManagement.sln
├── Dockerfile
├── Database/
│   └── Migrations/
├── docs/
├── src/
│   ├── CourtBookingManagement.Api/
│   ├── CourtBookingManagement.Application/
│   ├── CourtBookingManagement.Domain/
│   └── CourtBookingManagement.Infrastructure/
└── tests/
    ├── CourtBookingManagement.Api.Tests/
    └── CourtBookingManagement.CourtSelection.Tests/
```

| Location | Responsibility |
| --- | --- |
| [API](src/CourtBookingManagement.Api) | Startup, controllers, middleware, health checks, OpenAPI, and hubs |
| [Application](src/CourtBookingManagement.Application) | Use cases, request and response models, validation, service contracts, and options |
| [Domain](src/CourtBookingManagement.Domain) | Entities, value types, domain events, and shared abstractions |
| [Infrastructure](src/CourtBookingManagement.Infrastructure) | EF mappings, Dapper repositories, authorization, Redis, external clients, and workers |
| [Migrations](Database/Migrations), [contracts](docs), and [tests](tests) | PostgreSQL changes, feature integration guides, and automated tests |

## Prerequisites

- Git and the .NET 8 SDK for local development.
- PostgreSQL 14 or later with a compatible baseline schema and `btree_gist` for court selection. Obtain an approved development baseline from the project team.
- Redis for flows that use the booking-hold cache or distributed locks. SignalR on a single API instance and the PostgreSQL readiness probe can operate independently of Redis.
- The PostgreSQL client tools for applying SQL migrations and managing backups.
- Docker is optional. Cloudinary, SMTP, and payment provider credentials are needed when exercising their respective features.

```powershell
git --version
dotnet --version
psql --version
docker --version  # Docker workflow only
```

## Getting started

Commands use PowerShell from the backend repository root.

### 1. Clone and restore

```powershell
git clone https://github.com/nnphan/CourtBookingMangement.git
Set-Location CourtBookingMangement
dotnet restore CourtBookingManagement.sln
```

### 2. Configure development settings

ASP.NET Core loads `appsettings.json`, then the environment-specific JSON file. In Development, API user secrets override JSON settings. Environment variables override both and use `__` for nested keys. The API project already has a User Secrets ID. Replace the tracked credential-like values with your own local overrides before starting the API. For integrations you are leaving disabled, explicitly clear inherited values through local configuration so the API does not use them.

```powershell
$api = 'src/CourtBookingManagement.Api/CourtBookingManagement.Api.csproj'
dotnet user-secrets set 'Database:ConnectionString' 'Host=localhost;Port=5432;Database=court_booking_dev;Username=court_booking_dev;Password=<local-password>' --project $api
dotnet user-secrets set 'Jwt:SecretKey' '<replace-with-a-unique-random-signing-key-at-least-32-bytes>' --project $api
dotnet user-secrets set 'Jwt:Issuer' 'court-booking-local' --project $api
dotnet user-secrets set 'Jwt:Audience' 'court-booking-local-client' --project $api
dotnet user-secrets set 'Redis:Configuration' 'localhost:6379,abortConnect=false,connectTimeout=1000' --project $api
```

Start a local Redis instance or point `Redis:Configuration` at a development instance. For a managed service, include its required TLS and authentication options in that setting. Keep its connection string in secret storage.

### 3. Prepare PostgreSQL and apply pending migrations

Restore a compatible development baseline first. Check which changes the baseline already contains, then review and apply only pending scripts from [Database/Migrations](Database/Migrations) in dependency order. See [Database](#database) for the migration and restore procedure.

### 4. Start and verify the API

```powershell
dotnet run --project $api --launch-profile http
```

| URL | Check |
| --- | --- |
| `http://localhost:5117` | Local API base URL |
| `http://localhost:5117/health` | Liveness of the HTTP process |
| `http://localhost:5117/health/ready` | Readiness checks, including PostgreSQL when configured |
| `http://localhost:5117/swagger/index.html` | Swagger UI in Development |
| `http://localhost:5117/swagger/v1/swagger.json` | OpenAPI document in Development |

The `https` launch profile also listens on `https://localhost:7047`. Trust the local development certificate with `dotnet dev-certs https --trust` if your browser requires it.

## Configuration

The API binds these keys from the environment or equivalent JSON and user-secret paths. Values in angle brackets are placeholders.

| Variable | Description | Required | Example |
| --- | --- | --- | --- |
| `Database__ConnectionString` | Primary PostgreSQL connection for EF Core and application data access | Yes | `Host=localhost;Database=court_booking_dev;Username=app;Password=<secret>` |
| `ConnectionStrings__Database` | Optional alternate key read during infrastructure registration | Optional | Same connection string if supplied |
| `Database__MinPoolSize`, `Database__MaxPoolSize` | Npgsql pool bounds | Defaults provided | `1`, `100` |
| `Database__ConnectionTimeout`, `Database__CommandTimeout` | Timeout settings in seconds | Defaults provided | `30`, `60` |
| `Database__RetryCount`, `Database__MaxRetryDelaySeconds` | EF Core retry settings | Defaults provided | `3`, `5` |
| `Jwt__SecretKey`, `Jwt__Issuer`, `Jwt__Audience` | Signing key, trusted issuer, and audience | Yes | `<random-signing-key>`, `court-booking`, `court-booking-client` |
| `Jwt__AccessTokenExpirationMinutes`, `Jwt__RefreshTokenExpirationDays` | Access and refresh token lifetimes | Defaults provided | `15`, `30` |
| `Redis__Configuration` | StackExchange.Redis connection options including TLS, timeouts, and database selection when applicable | Booking-hold flows | `localhost:6379,abortConnect=false,connectTimeout=1000` |
| `BookingHold__DurationSeconds`, `BookingHold__ExpirationWorkerIntervalSeconds` | Payment hold lifetime and worker interval | Defaults provided | `300`, `20` |
| `BookingHolds__SelectionHoldMinutes`, `BookingHolds__CleanupIntervalSeconds` | Court selection lease and cleanup interval | Defaults provided | `5`, `10` |
| `SePay__Environment`, `SePay__ApiBaseUrl` | Provider environment and reconciliation API | API URL must match environment for reconciliation | `Sandbox`, `https://userapi-sandbox.sepay.vn/v2` |
| `SePay__BankCode`, `SePay__BankAccountNumber`, `SePay__AccountHolderName` | Receiving account used for payment setup | SePay payments | `<bank-code>`, `<account-number>`, `<account-name>` |
| `SePay__WebhookAuthenticationMode`, `SePay__WebhookApiKey`, `SePay__WebhookHmacSecret` | Webhook authentication mode and matching secret | SePay payments | `ApiKey` or `Hmac`, `<webhook-secret>` |
| `SePay__ApiToken`, `SePay__ApiBankAccountId` | Reconciliation API token and optional linked account UUID | Token required for reconciliation | `<sepay-api-token>`, `<bank-account-uuid>` |
| `SePay__ReconciliationIntervalSeconds`, `SePay__ReconciliationLookbackHours` | Polling interval and transaction search window | Defaults provided | `30`, `24` |
| `SePay__FrontendReturnUrl` | Frontend payment return page | Set for deployed frontend | `https://app.example.com/payment/sepay/return` |
| `Momo__Environment`, `Momo__PartnerCode`, `Momo__AccessKey`, `Momo__SecretKey` | MoMo environment and credentials | MoMo payments | `Sandbox`, `<partner-code>`, `<access-key>`, `<secret-key>` |
| `Momo__CreateEndpoint`, `Momo__QueryEndpoint`, `Momo__IpnUrl`, `Momo__RedirectUrl` | MoMo provider endpoints and callbacks | MoMo payments | `https://api.example.com/api/payments/momo/ipn` for IPN |
| `Cloudinary__CloudName`, `Cloudinary__ApiKey`, `Cloudinary__ApiSecret` | Cloudinary account configuration | Image uploads | `<cloud-name>`, `<api-key>`, `<api-secret>` |
| `StaffInvitations__ActivationUrl` | Frontend staff activation page | Staff invitation emails | `https://app.example.com/staff/activate` |
| `StaffInvitations__ExpirationHours`, `StaffInvitations__ResendCooldownMinutes` | Invitation lifetime and minimum time between sends | Defaults provided | `24`, `5` |
| `StaffInvitations__MaxResendsPerWindow`, `StaffInvitations__ResendWindowMinutes` | Resend limit and window | Defaults provided | `3`, `15` |
| `StaffInvitations__Smtp__Enabled`, `StaffInvitations__Smtp__Host`, `StaffInvitations__Smtp__Port`, `StaffInvitations__Smtp__Security` | SMTP enablement, endpoint, and TLS mode | Email delivery | `true`, `smtp.example.com`, `587`, `StartTls` |
| `StaffInvitations__Smtp__Sender`, `StaffInvitations__Smtp__Username`, `StaffInvitations__Smtp__Password` | Sender and SMTP credentials | Email delivery | `mailer@example.com`, `<smtp-user>`, `<smtp-password>` |
| `Cors__AllowedOrigins__0` | First trusted browser origin. Use subsequent indexes for additional origins | Separate frontend origin | `http://localhost:5173` |
| `DataProtection__KeyDirectory` | Writable key-ring directory for protected guest court selection credentials | Set for persistence across container restarts | `/var/lib/court-booking/keys` |

For a local environment with SePay disabled, clear the inherited bank code, account number, account-holder name, webhook keys, and API token together. Partial SePay payment configuration fails startup validation. Use the [SePay](docs/sepay-payment-api-contract.md) and [staff invitation](docs/staff-invitation-smtp-api-contract.md) contracts when configuring the integrations.

## Database

PostgreSQL holds the authoritative booking and payment state. Key schemas include `auth` for accounts and permissions, `core` for branches and courts, `customer` for customer records, `booking` for bookings and court selections, `payment` for payments and callback records, `matching` for player rooms and preferences, `notification` for the inbox and outbox, `inventory` for stock movements and receipts, and `media` for uploaded file metadata. Bookings reference branch and court data, booking details carry reserved time ranges, and payments link settlement back to a booking.

The checked-in SQL scripts extend existing schemas and seed data. A complete baseline dump and a migration runner are absent from the repository. Apply scripts with `psql`, recording which files have been applied to each environment. Review same-date dependencies and handle the undated `updatefunction_get_court_status.sql` separately after checking the installed function and schema. Test the pending sequence on staging before deploying.

```powershell
# Example for a baseline that already contains the prerequisite booking/payment changes.
psql -h localhost -U court_booking_dev -d court_booking_dev -v ON_ERROR_STOP=1 -f Database/Migrations/20261125_AddCourtSelectionHolds.sql
```

Use a migration account with the required DDL privileges and keep its credentials outside the command line. Back up before applying changes. Restore into a new database and verify it before switching application traffic.

```powershell
pg_dump -h localhost -U '<backup-user>' -d court_booking_dev -Fc -f court-booking.dump
pg_restore -h localhost -U '<restore-user>' -d court_booking_restore --exit-on-error court-booking.dump
```

Replace the user placeholders before running these examples and create the empty restore database first.

## Authentication and authorization

Log in with `POST /api/auth/login/email` or `POST /api/auth/login/phonenumber`. Send the access token in the `Authorization: Bearer` header. Use `POST /api/auth/refresh-token` to refresh the session and the logout routes to revoke refresh sessions. JWT validation checks signature, issuer, audience, and lifetime.

Role codes referenced in the backend and SQL include `SUPER_ADMIN`, `ADMIN`, `BRANCH_ADMIN`, `BRANCH_OWNER`, `BRANCH_MANAGER`, `STAFF`, and `CUSTOMER`. Access depends on the endpoint's policies and permissions. For branch-scoped operations such as booking management, the requested branch is checked against the caller's current authorization and assignment.

```http
GET /api/auth/me HTTP/1.1
Host: localhost:5117
Authorization: Bearer <access-token>
```

## API documentation

Use Swagger UI in Development for the full endpoint schemas, methods, and response definitions. These route groups provide starting points.

| Workflow | Route |
| --- | --- |
| Authentication and staff activation | `/api/auth`, `/api/auth/staff-invitations` |
| Branches, courts, and court status | `/api/branches`, `/api/courts`, `/api/court-status` |
| Bookings and temporary selections | `/api/bookings`, `/api/booking-holds`, `/api/court-selections` |
| [Branch booking operations](docs/branch-booking-management-api-contract.md) | `/api/branches/{branchId}/bookings` |
| [Payments](docs/sepay-payment-api-contract.md) | `/api/payments`, `/api/bookings/{bookingId}/payment-status` |
| [Branch staff](docs/branch-owner-staff-management-api-contract.md) | `/api/branch-owner/staff` |
| [Matching](docs/player-matching-api-contract.md) | `/api/player-matches` |
| [POS](docs/pos-sales-api-contract.md), inventory, and reports | `/api/branches/{branchId}/sales`, `/api/branches/{branchId}/inventory`, `/api/business-statistics` |
| Notifications, profile, and files | `/api/me/notifications`, `/api/me/profile`, `/api/files/upload` |

## Realtime communication

| SignalR hub | Access | Events |
| --- | --- | --- |
| `/hubs/court-status` | Public branch/date boards. Hold mutations verify signed-in or protected guest ownership through the API | `SlotHeld`, `SlotReleased`, `SlotsBooked`, `CourtStatusInvalidated` |
| `/hubs/notifications` | JWT required. The connection closes when authentication expires | `NotificationCreated`, `NotificationsRead` |

Connect using a SignalR client, configure an access token factory for the notification hub, and allow WebSocket upgrades through the proxy. On reconnect, renew the token if needed, rejoin the court board, and refetch the court snapshot or notification inbox over HTTP. Events indicate that client state should be refreshed. The [court selection guide](docs/realtime-court-selection.md) and [notification contract](docs/realtime-booking-notifications-api-contract.md) describe the client workflows.

## Payment integration

For an active SePay payment hold, `POST /api/payments/sepay` initializes the transfer and returns QR payment information with a payment code. The frontend checks `GET /api/bookings/{bookingId}/payment-status`. Configure a publicly reachable HTTPS URL ending in `/api/payments/sepay/webhook` and choose the matching API key or HMAC authentication mode.

The webhook and reconciliation worker use the same settlement path. Provider transaction identifiers support idempotent processing. An exact payment for an active hold marks the payment `PAID` and confirms the reserved details and booking in one transaction. Underpayments and overpayments move to `UNDERPAID` and `OVERPAID`. A late payment can enter `PAYMENT_REVIEW` after the hold expires. The reconciliation worker checks incoming transactions when the API token and environment-specific API URL are configured. Use separate Sandbox and Production credentials and account settings. [SePay API contract](docs/sepay-payment-api-contract.md)

## File storage

Send authenticated multipart requests to `POST /api/files/upload` with `file` and `category`. The service accepts JPEG, PNG, and WebP files up to 5 MiB and validates the file extension and signature. The HTTP request limit is 6 MiB to accommodate multipart overhead. Cloudinary stores the image, while PostgreSQL tracks file metadata and ownership.

For an avatar, upload with `category=avatar`, then send the returned file ID as `avatarFileId` to `PUT /api/me/profile`. The API validates ownership and attachability. Use `removeAvatar: true` to remove the profile reference. [Avatar API contract](docs/self-profile-avatar-api-contract.md)

## Docker

The [Dockerfile](Dockerfile) builds and publishes with the .NET 8 SDK, then runs the API as an unprivileged user in the ASP.NET Core 8 runtime image. It defaults to Production, listens on port `10000`, and configures console logging. PostgreSQL and Redis run separately. The repository ships a standalone Dockerfile.

For a local container smoke check, supply environment variables from a private file stored outside the repository and build context. Configure PostgreSQL and Redis with addresses reachable from the container. On Docker Desktop, services on the host can typically be reached at `host.docker.internal`. The Development override below exposes Swagger locally. Supply local overrides for any tracked provider settings before running it.

```powershell
docker build -t court-booking-api .
docker run -d --name court-booking-api --env-file ../court-booking.local.env -e ASPNETCORE_ENVIRONMENT=Development -p 127.0.0.1:10000:10000 court-booking-api
docker logs -f court-booking-api
# After verifying http://localhost:10000/health and /health/ready
docker stop court-booking-api
docker rm court-booking-api
```

Database persistence and backups belong to the PostgreSQL service. If you mount a Data Protection key directory, give the runtime user write access and preserve the mount when replacing the container.

## Build and test

```powershell
dotnet restore CourtBookingManagement.sln
dotnet build CourtBookingManagement.sln --no-restore
dotnet test CourtBookingManagement.sln --no-build --no-restore
dotnet publish src/CourtBookingManagement.Api/CourtBookingManagement.Api.csproj -c Release
```

- [API tests](tests/CourtBookingManagement.Api.Tests) are included in the solution. xUnit and Moq cover validation, permissions, invitations, matching, webhook processing, and related application behavior. Branch booking integration tests opt in through `BRANCH_BOOKING_TEST_POSTGRES` and skip when it is unset.
- [Court selection tests](tests/CourtBookingManagement.CourtSelection.Tests) run separately. The PostgreSQL scenario requires `COURT_SELECTION_TEST_PG`. The fixture creates and drops an isolated test database. Use a disposable server and a role with permission to create those databases.

```powershell
$env:COURT_SELECTION_TEST_PG = 'Host=localhost;Database=postgres;Username=<test-user>;Password=<test-password>'
dotnet test tests/CourtBookingManagement.CourtSelection.Tests/CourtBookingManagement.CourtSelection.Tests.csproj
```

## Deployment

The Docker image and startup configuration support a Render Docker Web Service. The source establishes the expected deployment behavior. Check the live release and worker activity in the service's deploy and runtime logs.

1. Provision PostgreSQL and Redis and apply the database changes before starting the new API release.
2. Set production connection strings, JWT options, frontend CORS origins, and credentials for each enabled integration. Check Redis TLS, SMTP network access, and outbound payment API access.
3. Build from the backend root using `Dockerfile`. The `RENDER` startup path listens on `PORT` (fallback `10000`) and expects TLS termination at the edge. Set `ReverseProxy__KnownProxies__0` or `ReverseProxy__KnownNetworks__0` for trusted forwarding sources when needed.
4. Use `/health/ready` to check PostgreSQL readiness. `/health` checks HTTP liveness. Check Redis, SMTP, and payments separately.
5. Keep HTTPS and WebSocket upgrades available for both hub paths. Persist Data Protection keys for guest credentials. A multi-instance deployment needs shared keys and SignalR scale-out for timely cross-instance events.
6. Register the production HTTPS webhook and verify settlement using provider test procedures. `BookingHoldExpirationWorker` and `SePayReconciliationWorker` are hosted in the API process. Reconciliation depends on valid provider configuration. Verify the deployed revision, runtime logs, and resulting database state.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| `42P01` undefined table or `42703` undefined column | Verify the target database and baseline version. Compare installed schema with pending migrations. |
| `23503` foreign key violation | Check the referenced user, branch, court, or other parent record and whether it exists in the same database. |
| Startup options validation fails | Check the effective environment, required JWT and database settings, and partially configured integrations. |
| Readiness probe fails | Check network reachability, PostgreSQL credentials, TLS settings, and connection limits. |
| `401 Unauthorized` or `403 Forbidden` | For 401, check token expiry, issuer, audience, and signature. For 403, check permissions and the caller's branch assignment. |
| `409` on a court hold or checkout | Refresh the board and check lease expiry, overlapping bookings, and the idempotency key used for retries. |
| Redis connection failure | Verify host, port, TLS, credentials, and connectivity from the API runtime. |
| SMTP authentication failure | Verify sender, TLS mode, SMTP credentials, and whether the provider requires an app password. |
| SePay webhook rejected or reconciliation returns 401 | Verify the webhook mode and secret independently from the reconciliation token. Check that the token and API hostname belong to the same environment. |
| Swagger returns 404 | Swagger middleware is enabled in Development. |
| Hub connection or updates fail | Check WebSocket forwarding, frontend origin, token validity, and board resubscription after reconnect. |

## Security

Store production credentials in the deployment platform's secret settings. Use distinct signing keys and provider accounts per environment. Keep sensitive values out of commits, build contexts, logs, and issue reports. Rotate credential material that has appeared in Git, including in earlier revisions. Before distributing an image, ensure the configuration files copied into it contain only safe defaults.

The API uses BCrypt password hashing, JWT bearer validation, endpoint authorization and branch permission checks, input validation, rate limits on sensitive routes, and authenticated payment callbacks. Use HTTPS, preserve SQL parameterization when adding queries, and avoid logging bearer tokens, guest credentials, activation links, or webhook secrets. Restrict database and Redis access to trusted workloads.

## Contributing

1. Create a branch for the change.
2. Follow the existing layer boundaries and project conventions.
3. Update the relevant API contract or migration documentation when behavior changes.
4. Review formatting with `dotnet format CourtBookingManagement.sln --verify-no-changes`, then build and run the relevant test projects.
5. Open a pull request with the change, verification results, and any deployment implications.

## License

No license file is currently included in this repository.

## Maintainers

The repository remote is hosted under the GitHub account [nnphan](https://github.com/nnphan). The repository does not list a separate maintainer roster or support contact.
