# Arquitetura: KeycapStore

Visão técnica do sistema como ele está em produção (atualizada em 29/12/2026). O **porquê** de cada escolha está nos ADRs (`docs/decisoes/`). O escopo e as regras de negócio estão em `docs/DEFINICOES.md`; as regras de pagamento e estoque, em `.claude/rules/pagamentos.md`.

---

## 1. Visão geral

```mermaid
flowchart TB
    cliente([Navegador]) -- "HTTPS 443" --> nginx

    subgraph vm["VM Oracle Cloud Always Free (E2.1.Micro, x86_64, 1 GB)"]
        nginx["Nginx + Let's Encrypt"] -- "127.0.0.1:8080" --> app
        subgraph compose["Docker Compose"]
            app["app: KeycapStore.Web<br/>(ASP.NET Core + job de manutenção)"] --> db[("db: PostgreSQL 17<br/>sem porta publicada")]
        end
        backup["backup.sh (timer diário)"] --> db
    end

    stripe["Stripe (modo teste)"] -- "webhooks assinados" --> nginx
    app -- "sessões, consultas, reembolsos" --> stripe
    app -- "cotação de frete" --> melhorenvio["Melhor Envio (sandbox)"]
    app -- "SMTP 587" --> gmail["Gmail da loja"]
    cliente -- "login" --> google["Google OAuth"]
    cliente -- "formulário de pagamento" --> stripe
    backup -- "dump criptografado (age)" --> r2["Cloudflare R2"]
    backup -- "sinal de vida" --> hc["healthchecks.io"]
    uptime["UptimeRobot"] -- "/health a cada 5 min" --> nginx
```

- **Monolito:** um processo web e um banco. Os jobs rodam dentro do mesmo processo (`OrderMaintenanceJob`).
- **Pagamento dentro da loja:** o Payment Element da Stripe (sessão do Checkout com `ui_mode = elements`, ADR 0040). O resultado chega por **webhook**.
- **A VM é descartável:** o `deploy/bootstrap-vm.sh` a reconstrói do zero, e o banco volta do backup, que fica em outro provedor. A VM é a E2.1.Micro porque não havia capacidade Ampere A1 em São Paulo (ADR 0020).
- **Custo zero:** todos os serviços estão em planos gratuitos. A Stripe fica no modo teste para sempre (ADR 0057).

---

## 2. Solution

```
KeycapStore.slnx
├── src/
│   ├── KeycapStore.Domain/           regras de negócio puras (sem nenhum pacote NuGet)
│   ├── KeycapStore.Application/      casos de uso (interfaces) e portas para o mundo externo
│   ├── KeycapStore.Infrastructure/   EF Core, Identity, Stripe, Melhor Envio, e-mail, jobs, comandos
│   └── KeycapStore.Web/              MVC + Razor, webhook, admin, traduções, CSS (Tailwind), Program.cs
├── tests/
│   ├── KeycapStore.UnitTests/        Domain, peças puras das outras camadas, testes de arquitetura
│   └── KeycapStore.IntegrationTests/ WebApplicationFactory + PostgreSQL real (Testcontainers)
├── deploy/                           compose de produção, deploy.sh, reconstrução da VM, backup
├── docs/                             definições, arquitetura, ADRs, status, runbooks
├── .github/workflows/ci.yml          CI e CD
├── Directory.Build.props             .NET 10, Nullable, TreatWarningsAsErrors
└── .editorconfig
```

### Regra de dependência

```mermaid
flowchart TB
    Web --> Application
    Web --> Infrastructure
    Infrastructure --> Application
    Infrastructure --> Domain
    Application --> Domain
```

As setas apontam para dentro. **Por quê:** as regras de negócio (o centro) não podem mudar quando a tecnologia (a borda) muda, e precisam ser testáveis sem banco, sem rede e sem Stripe. A `Application` define **o que precisa** (`IPaymentGateway`, `IShippingQuotes`, `IEmailSender`), e a `Infrastructure` **fornece** (`StripePaymentGateway`, `MelhorEnvioShippingQuotes`, `MailKitEmailSender`). Isso é a inversão de dependência. O `Web` conhece a `Infrastructure` só para montar tudo no `Program.cs`.

### Referências dos projetos de teste

| Projeto | Referencia | Por quê |
|---|---|---|
| `IntegrationTests` | `Web`, `Infrastructure` | O `WebApplicationFactory` sobe a aplicação a partir do `Program.cs` (no `Web`), e o teste usa o `AppDbContext` (na `Infrastructure`) para preparar e conferir o banco. |
| `UnitTests` | as quatro camadas | Testa o `Domain` e as peças **puras** das outras camadas, que não precisam de banco nem de rede: a leitura da resposta do Melhor Envio, o filtro de exceções, os textos de situação, o guarda contra scripts escritos nas páginas. Os **testes de arquitetura** (`UnitTests/Architecture`) carregam as DLLs de todas as camadas para conferir as dependências. |

**Regra:** um teste que precisa de banco, HTTP de verdade ou da Stripe é um teste de integração. Separar os testes de arquitetura num projeto próprio foi considerado e adiado (projeto novo exige ADR).

### Módulos (pastas dentro de cada camada)

| Módulo | Responsabilidade |
|---|---|
| `Catalog` | Kits, estoque disponível, pré-venda, extrato do estoque, reposição automática, "avise-me quando voltar", catálogo público |
| `Carts` | Carrinho guardado por cliente (sem preço: o preço vem do catálogo) |
| `Orders` | `Order`, máquina de estados, checkout com reserva, frete, cupom, envio, cancelamento, arrependimento, painel do admin |
| `Payments` | Sessão do Checkout, webhook, idempotência, conciliação, reembolso |
| `Identity` | Conta, login (senha e Google), "esqueci minha senha", troca de e-mail, exclusão e exportação dos dados, comandos de admin |
| `Notifications` | Caixa de saída de e-mails, modelos (português e inglês), envio pelo Gmail, novidades com descadastro |

---

## 3. Modelo de dados

### Domínio (núcleo)

```
Order
├── Id, CustomerId?          (anulável: o pedido sobrevive à exclusão da conta, ADR 0033)
├── Status : OrderStatus     (private set; muda só por métodos da entidade)
├── Items[]                  (snapshot: ProductId, nome, preço unitário, desconto unitário, quantidade)
├── ShippingAddress          (value object; snapshot com o nome do destinatário)
├── ShippingFee, ShippingService, ShippingDeliveryDays   (a opção de frete escolhida)
├── CouponCode?              (ADR 0059; Total = itens - desconto + frete)
├── PreOrderShipsAt?         (envio previsto, se for de pré-venda)
├── Language                 (idioma dos e-mails e da página da Stripe)
├── StripeSessionId?, StripePaymentIntentId?, TrackingCode?, DeliveredAt?
└── xmin                     (token de concorrência do PostgreSQL)

Product
├── Id, Name, Price, Stock, IsActive    (Stock = disponível para venda; reservar = decrementar)
├── PaletteKeys/Legends/Accent, KitKind (desenho do kit)
├── WeightKg, WidthCm, HeightCm, LengthCm (pacote, para o frete)
├── PreOrderEndsAt?, PreOrderShipsAt?, PreOrderMinimumUnits?, PreOrderOutcome?, PreOrderOpenedAt?
└── RestockLevel?            (vazio = edição limitada, sem reposição)

Cart (um por cliente) ── CartItem (ProductId, Quantity; no máximo 10 por kit)
SavedAddress (um por cliente)
Coupon (fixo no código: PRIMEIRA10, 10% nos kits)
```

### Tabelas de apoio (na `Infrastructure`)

| Tabela | Para quê | Garantia no banco |
|---|---|---|
| `processed_stripe_events` | evento da Stripe já processado | chave primária no `event.id` |
| `outbox_emails` | caixa de saída de e-mails (só tipo, pedido ou cliente e idioma; o texto é montado no envio) | índice único por tipo + pedido |
| `stock_movements` | extrato do estoque (cada mudança, com o motivo e o pedido) | gravado na mesma transação da mudança |
| `restock_cycles` | ciclos de reposição já feitos | chave primária no número do ciclo |
| `stock_alerts` | "avise-me quando voltar" | chave cliente + kit |
| `newsletter_subscriptions`, `product_announcements` | quem quer novidades e quais kits já foram anunciados | chaves únicas |
| `DataProtectionKeys` | chaves que protegem cookies e links, guardadas no banco para sobreviver aos deploys | — |
| `AspNet*` | contas, papéis e logins externos do Identity | e-mail único |

### Máquina de estados do pedido

```mermaid
stateDiagram-v2
    [*] --> AwaitingPayment: Finalizar
    AwaitingPayment --> AwaitingConfirmation: webhook (unpaid)
    AwaitingPayment --> Paid: webhook ou conciliação
    AwaitingConfirmation --> Paid: webhook ou conciliação
    AwaitingPayment --> Expired: webhook (sessão expirada)
    AwaitingPayment --> Failed: Pix recusado, Stripe fora ou pedido órfão
    AwaitingConfirmation --> Failed: Pix recusado
    Expired --> Paid: pagamento atrasado, estoque reservado de novo
    Failed --> Paid: pagamento atrasado, estoque reservado de novo
    Expired --> PaidOutOfStock: pagamento atrasado sem estoque
    Failed --> PaidOutOfStock: pagamento atrasado sem estoque
    PaidOutOfStock --> Refunded: job de reembolso
    Paid --> Picking: admin
    Paid --> Cancelled: cliente ou fechamento da pré-venda
    Picking --> Cancelled: cliente
    Cancelled --> Refunded: job de reembolso
    Picking --> Shipped: admin (com rastreio)
    Shipped --> Delivered: admin
    Shipped --> Withdrawn: arrependimento
    Delivered --> Withdrawn: arrependimento (até 7 dias)
    Withdrawn --> AwaitingReturn: job de reembolso
    AwaitingReturn --> Returned: admin confirma a devolução
```

A tabela completa (quem chama cada método) está em `.claude/rules/pagamentos.md` §4.

---

## 4. Fluxos principais

### Compra

```mermaid
sequenceDiagram
    actor C as Cliente
    participant W as Web
    participant S as CheckoutService
    participant DB as PostgreSQL
    participant ME as Melhor Envio
    participant ST as Stripe

    C->>W: endereço + "Ver opções de frete"
    W->>S: QuoteShippingAsync
    S->>ME: cotação (CEP + pacotes)
    ME-->>C: opções de frete
    C->>W: escolhe o frete (só o id) + cupom + "Finalizar"
    W->>S: PlaceOrderAsync
    S->>ME: cota de novo (o preço vem do servidor)
    S->>DB: transação: cupom, UPDATE estoque WHERE stock >= qty (por kit, em ordem de Id),<br/>cria o pedido (snapshot), anota o extrato, apaga o carrinho
    W->>S: StartPaymentAsync
    S->>ST: cria a sessão (brl, valores do pedido, expira em 31 min, chave session-{id})
    S->>DB: grava o StripeSessionId
    C->>W: /Checkout/Pay/{id}
    W-->>C: Payment Element (client_secret só para o dono)
    C->>ST: paga com cartão ou Pix
    ST-->>C: volta para /orders/{id}/return
    C->>W: GET /orders/{id}/status a cada 2 s (só lê)
```

Se a Stripe falhar ao criar a sessão, o pedido vai para `Failed` e o estoque volta, numa transação (compensação).

### Webhook

```mermaid
sequenceDiagram
    participant ST as Stripe
    participant W as POST /webhooks/stripe
    participant H as StripeWebhookHandler
    participant DB as PostgreSQL

    ST->>W: evento (corpo bruto + Stripe-Signature)
    W->>H: confere a assinatura (EventUtility.ConstructEvent)
    alt assinatura inválida
        H-->>ST: 400
    else
        H->>DB: BEGIN
        H->>DB: INSERT processed_stripe_events(event.id)
        alt já existia
            H-->>ST: 200 (duplicata, sem efeito)
        else
            H->>DB: carrega o pedido por metadata.order_id
            H->>H: confere valor e moeda
            H->>DB: transição pelo método do domínio<br/>(+ estoque e extrato em Expire/Failed)<br/>+ e-mail na caixa de saída
            H->>DB: COMMIT
            H-->>ST: 200
        end
    end
```

Qualquer exceção desfaz a transação inteira e responde 500, para a Stripe tentar de novo. As transições de pago e expirado moram em `CheckoutSessionTransitions`, usadas também pela conciliação.

### Job de manutenção

O `OrderMaintenanceJob` roda a cada minuto. Cada tarefa tem o próprio escopo e o próprio `try`, então a falha de uma não para as outras:

| Tarefa | O que faz |
|---|---|
| `OrphanOrderReleaser` | pedido `AwaitingPayment` **sem sessão** há mais de 10 min → `Failed` + estoque (D35) |
| `PreOrderCloser` | 1 h depois do fim da campanha: lote confirmado ou pedidos cancelados (ADR 0042) |
| `RefundProcessor` | reembolsa `PaidOutOfStock`, `Cancelled` e `Withdrawn` pela API da Stripe (chave `refund-{id}`) |
| `PaymentReconciler` | a cada 10 min, pergunta à Stripe sobre pedidos parados há mais de 40 min (ADR 0037) |
| `Restocker` | no ciclo do calendário (segunda-feira sim, segunda-feira não, 9h de Brasília), completa os kits até o nível (ADR 0058) |
| `StockAlertNotifier` | kit voltou ao estoque → e-mail do "avise-me" |
| `ProductAnnouncer` | kit novo ou pré-venda aberta → e-mail de novidades para quem pediu |
| `EmailOutboxDispatcher` | envia os e-mails pendentes; nova tentativa em 1 min, 5 min, 30 min, 2 h, 6 h e 12 h |

### E-mails (caixa de saída, ADR 0049)

A mudança que causa o e-mail (pagamento, envio, reembolso, conta criada...) anota uma linha em `outbox_emails` **na mesma transação**. A linha não guarda o texto: o `EmailComposer` monta a mensagem na hora do envio, no idioma guardado. Assim nenhuma requisição espera o Gmail, e uma queda no meio não deixa uma mudança sem e-mail nem um e-mail sem mudança.

---

## 5. Transações e concorrência

| Garantia | Mecanismo |
|---|---|
| Evento da Stripe processado uma vez só | `processed_stripe_events` com chave primária, inserido na mesma transação da transição |
| Transição aplicada uma vez só | concorrência otimista pelo `xmin` + conferência do estado de origem na entidade |
| Estoque nunca negativo | `UPDATE ... WHERE stock >= qty AND is_active AND campanha aberta`; 0 linhas = esgotado e tudo é desfeito |
| Sem deadlock entre reservas | os kits são reservados em ordem de `ProductId` |
| Um pedido aguardando pagamento por cliente | índice único parcial `IX_orders_CustomerId_Open` |
| Estoque = soma do extrato | todo caminho que muda o estoque grava o movimento na mesma transação |
| Reposição uma vez por ciclo | `INSERT` do número do ciclo em `restock_cycles` antes de repor, kits trancados com `FOR UPDATE` |
| Nenhuma chamada duplicada à Stripe | chaves de idempotência `session-{orderId}` e `refund-{orderId}` |
| Link de "esqueci minha senha" usado uma vez | o link depende do carimbo de segurança da conta, que muda na troca; o `ConcurrencyStamp` do Identity deixa passar só uma troca simultânea |

**Nada de lock em memória.** Garantias entre processos só existem no banco. Os testes de concorrência disparam requisições realmente paralelas e conferem o efeito no banco.

---

## 6. Segurança

- **Contas:** ASP.NET Core Identity com cookie `HttpOnly` + `Secure` + `SameSite=Lax` (8 h, renovável); bloqueio depois de 3 senhas erradas; a sessão é conferida no banco a cada requisição (trocar a senha derruba as outras sessões). Login com o Google só com e-mail e perfil, sem juntar contas sozinho (ADR 0039). Papel `Admin` só pelo comando `create-admin`.
- **Formulários:** antiforgery em todo POST; o login só volta para endereços da própria loja.
- **Navegador:** CSP com scripts só da loja e da Stripe, nenhum script escrito na página (guardado por um teste), `frame-ancestors 'none'`, `nosniff`, `Referrer-Policy` (ADR 0055).
- **Abuso:** limite de tentativas por IP no login, no cadastro e no "esqueci minha senha", com página 429 (ADR 0053); limite de cotações de frete.
- **Segredos:** `dotnet user-secrets` no PC e `.env` fora do repositório na VM, com `ValidateOnStart` (a aplicação não sobe sem eles); gitleaks no CI.
- **Dados:** nenhum dado de cartão passa pela loja; os logs têm só IDs (nunca e-mail, nome ou endereço). O cliente baixa os próprios dados e exclui a conta pela "Minha conta".
- **Rede:** só as portas 22, 80 e 443 abertas; SSH só por chave e sem root; fail2ban; PostgreSQL sem porta publicada; aplicação só em `127.0.0.1`.

---

## 7. Entrega e operação

```mermaid
flowchart LR
    pr[PR] --> ci["CI: formatação, build,<br/>testes de unidade e de integração,<br/>gitleaks"]
    ci --> merge[merge na main]
    merge --> img["imagem no GHCR<br/>(etiqueta = hash do commit)"]
    img --> aprov["Environment production<br/>(aprovação manual)"]
    aprov --> ssh["SSH como deploy<br/>(chave só roda o deploy.sh)"]
    ssh --> deploy["deploy.sh: baixa a imagem,<br/>roda as migrations num passo separado,<br/>troca a versão e confere o site"]
```

- **Deploy:** o `deploy.sh` confere o hash, baixa a imagem antes de trocar e busca o `compose.prod.yaml` e o próprio `deploy.sh` do mesmo commit. As migrations rodam com `migrate` (nunca na inicialização). Se o site não responder em 60 s, o script mostra o comando para voltar à versão anterior.
- **Observabilidade:** Serilog em JSON no console (rotação do Docker: 3 arquivos de 10 MB); `/health` confere o banco e o disco (< 85%); UptimeRobot a cada 5 min; a Stripe avisa por e-mail se o webhook falhar.
- **Backup:** timer do systemd às 02:30 → `pg_dump` → criptografado com `age` (a chave privada fica fora da VM) → 2 cópias locais e envio para a R2 (`daily/` por 8 dias, `weekly/` por 29, com bucket lock) → sinal para o healthchecks.io, que avisa se o backup não rodar. A restauração é testada todo mês (`docs/runbooks/backup.md`).
- **Atualizações:** `unattended-upgrades` diário na VM e Dependabot semanal (NuGet, Docker e actions).
- **VM descartável:** `deploy/bootstrap-vm.sh` (idempotente) refaz swap, fuso, Docker, firewall, SSH, fail2ban, Nginx, HTTPS e o timer do backup.
