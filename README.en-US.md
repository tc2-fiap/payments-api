**English** · [Português](README.pt-BR.md)

# FIAP Games — Payments API

The payment gateway abstraction — an ordered fallback chain (`PaymentGatewayChain`) over `SimulatedPaymentGateway`, `AbacatePayGateway`, and `MercadoPagoGateway`, selected via `PaymentGateway:Providers`. `SimulatedPaymentGateway` decides deterministically by price (never `Random`, so BDD scenarios stay reproducible) — `>999.00` or a price ending in `.13` is `Rejected`, everything else `Approved` — and is always the default and last resort. Owns the `payments` Postgres schema.

## Run standalone

```bash
cp .env.example .env
docker compose up --build
```

Brings up this service plus its own Postgres and RabbitMQ. API on `localhost:8085`, Swagger at `/swagger`.

## Run as part of the system

Deployed by the [`orchestration`](https://github.com/tc2-fiap/orchestration) Helm chart alongside the other services and the frontend — see [`../orchestration/README.en-US.md`](../orchestration/README.en-US.md). Reached through the Kong API Gateway (the single entry point) at `/api/payments/*` — `/api/payments/{orderId}` is admin-only, `/api/payments/checkout/{orderId}` is a separate, player-facing, ownership-checked route on the same prefix (`../documentation/spec/notes.md` 40).

## What's here

- `Domain/Payment.cs` — one row per order (unique on `OrderId`), storing the actual request/response payload exchanged with the gateway — even the simulated one documents its own deterministic decision this way, so the admin view always has something real to render. Also carries `PixCopyPasteCode`/`PixQrCodeBase64` (both nullable — populated only when a real PIX gateway produced a QR code).
- Consumes `OrderPlacedEvent` (checks for an existing `Payment` row first — idempotent on `OrderId`), publishes `PaymentProcessedEvent`.
- `GET /api/payments/{orderId}` — admin-only, full raw gateway payloads.
- `GET /api/payments/admin` — admin-only, paginated, filterable by `status`/`from`/`to`; every payment across every order, not just one — the same `Payment` table as `/{orderId}` above, listed system-wide (`../documentation/spec/notes.md` 43).
- `GET /api/payments/checkout/{orderId}` — any authenticated user, for their *own* order only (`Payment.UserId` mismatch → `404`); a narrow view (status, gateway, price, and the PIX QR/copy-paste code when one exists) is what the frontend's checkout page renders.
- `IPaymentGateway` is swappable via config (`PaymentGateway:Providers`, an ordered comma-separated list) — `SimulatedPaymentGateway`, `AbacatePayGateway`, and `MercadoPagoGateway` are all built. Real gateways confirm asynchronously: a charge can return `Processing`, and a background `PaymentStatusPollingService` polls the provider's own status endpoint until it resolves. A webhook receiver (`POST /api/payments/webhooks/{provider}`) is also built, but dormant in this local topology — see [`notes.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/notes.md) 38.

## Test

```bash
cd tests/FiapGames.Payments.Tests && dotnet test
```

The integration tests start a real Postgres (plus MongoDB in the catalog and DynamoDB Local in notifications) through Testcontainers, so they need **Docker** with socket access; without it they are skipped with a message. The form that works on any machine and measures coverage is `scripts/test-all.sh` in the `orchestration` repository (see [`TEST_COVERAGE.md`](https://github.com/tc2-fiap/documentation/blob/main/test-coverage/TEST_COVERAGE.md)).

## Documentation

Full architecture, event contracts, and the project-wide decision record live in the `documentation` repo — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (or `../documentation/` if you have it cloned as a sibling) — see [`ARCHITECTURE.en-US.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.en-US.md) and [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.4.
