[English](README.en-US.md) · **Português**

# FIAP Games — Payments API

A abstração do gateway de pagamento — uma cadeia de fallback ordenada (`PaymentGatewayChain`) sobre `SimulatedPaymentGateway`, `AbacatePayGateway` e `MercadoPagoGateway`, selecionada via `PaymentGateway:Providers`. O `SimulatedPaymentGateway` decide de forma determinística pelo preço (nunca `Random`, para que os cenários de BDD permaneçam reproduzíveis) — acima de `999.00` ou preço terminando em `.13` é `Rejected`, todo o resto é `Approved` — e é sempre o padrão e o último recurso. Dono do schema `payments` no Postgres.

## Rodar de forma independente

```bash
cp .env.example .env
docker compose up --build
```

Sobe este serviço mais seu próprio Postgres e RabbitMQ. API em `localhost:8085`, Swagger em `/swagger`.

## Rodar como parte do sistema

Implantado pelo chart Helm [`orchestration`](https://github.com/tc2-fiap/orchestration) junto com os outros serviços e o frontend — ver [`../orchestration/README.pt-BR.md`](../orchestration/README.pt-BR.md). Acessado pelo API Gateway Kong (a entrada única) em `/api/payments/*` — `/api/payments/{orderId}` é somente admin, `/api/payments/checkout/{orderId}` é uma rota separada, voltada ao jogador e com verificação de posse, no mesmo prefixo (`../documentation/spec/notes.md` 40).

## O que tem aqui

- `Domain/Payment.cs` — uma linha por pedido (única por `OrderId`), armazenando o payload real de request/response trocado com o gateway — mesmo o simulado documenta sua própria decisão determinística dessa forma, para que a visão de admin sempre tenha algo real para exibir. Também carrega `PixCopyPasteCode`/`PixQrCodeBase64` (ambos anuláveis — preenchidos só quando um gateway PIX real gerou um QR code).
- Consome `OrderPlacedEvent` (verifica primeiro se já existe um `Payment` para aquele pedido — idempotente por `OrderId`), publica `PaymentProcessedEvent`.
- `GET /api/payments/{orderId}` — somente admin, payloads brutos completos do gateway.
- `GET /api/payments/admin` — somente admin, paginado, filtrável por `status`/`from`/`to`; todo pagamento entre todos os pedidos, não só um — a mesma tabela `Payment` do `/{orderId}` acima, listada de todo o sistema (`../documentation/spec/notes.md` 43).
- `GET /api/payments/checkout/{orderId}` — qualquer usuário autenticado, só para o *próprio* pedido (divergência em `Payment.UserId` → `404`); uma visão restrita (status, gateway, preço e o QR code/código copia-e-cola PIX quando existir) é o que a página de checkout do frontend exibe.
- `IPaymentGateway` é substituível via configuração (`PaymentGateway:Providers`, uma lista ordenada separada por vírgulas) — `SimulatedPaymentGateway`, `AbacatePayGateway` e `MercadoPagoGateway` estão todos construídos. Gateways reais confirmam de forma assíncrona: uma cobrança pode retornar `Processing`, e um `PaymentStatusPollingService` em background consulta o endpoint de status do provedor até resolver. Um receptor de webhook (`POST /api/payments/webhooks/{provider}`) também está construído, mas inativo nesta topologia local — ver [`notes.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/notes.md) 38.

## Testar

```bash
cd tests/FiapGames.Payments.Tests && dotnet test
```

Os testes de integração sobem Postgres (e, no catálogo, MongoDB; nas notificações, DynamoDB Local) de verdade por Testcontainers, então precisam de **Docker** com acesso ao socket; sem ele são pulados com uma mensagem. A forma que roda em qualquer máquina, e mede a cobertura, é `scripts/test-all.sh` no repositório `orchestration` (ver [`TEST_COVERAGE.md`](https://github.com/tc2-fiap/documentation/blob/main/test-coverage/TEST_COVERAGE.md)).

## Documentação

A arquitetura completa, os contratos de eventos e o registro de decisões do projeto vivem no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (ou `../documentation/` se você o tiver clonado como irmão) — ver [`ARCHITECTURE.pt-BR.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.pt-BR.md) e [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.4 (em inglês).
