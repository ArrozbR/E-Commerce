# KeycapStore

Loja online de kits de keycaps (as teclas dos teclados mecânicos), vendidos em lotes limitados e em pré-venda. É um projeto de portfólio em .NET 10: as marcas são fictícias e o pagamento roda no **modo teste da Stripe**, mas o resto é real e está no ar.

**Loja:** https://keycapstore.duckdns.org

[![CI](https://github.com/ArrozbR/E-Commerce/actions/workflows/ci.yml/badge.svg)](https://github.com/ArrozbR/E-Commerce/actions/workflows/ci.yml)

![Página inicial da KeycapStore](docs/imagens/home.png)

> **Para testar uma compra:** crie uma conta (use um e-mail seu se quiser receber os e-mails da loja), ponha um kit no carrinho e pague com o cartão de teste `4242 4242 4242 4242`, qualquer data futura e qualquer CVC. Nada é cobrado e nada é enviado. Não use dados reais de cartão.

## O que a loja faz

**Para o cliente**

- Catálogo com busca e filtros (tipo, conjunto de cores, só os disponíveis) e uma página por kit, com o teclado desenhado nas cores do kit.
- Carrinho, frete cotado na hora pelo Melhor Envio (sandbox) e pagamento com cartão ou Pix pelo Payment Element da Stripe, sem sair da loja.
- Pré-venda com mínimo: se o lote não atinge o mínimo até o fim da campanha, os pedidos são cancelados e reembolsados sozinhos.
- Cupom de primeira compra, enviado no e-mail de boas-vindas.
- "Meus pedidos" com o andamento e o código de rastreio, cancelamento antes do envio e direito de arrependimento de 7 dias depois da entrega.
- Conta com senha ou com o Google, "esqueci minha senha", troca de e-mail, endereço salvo, baixar os meus dados e excluir a conta.
- E-mails da loja: pagamento, envio, reembolso, "avise-me quando voltar" e novidades (com descadastro em um clique).
- Português e inglês, tema claro e escuro.

**Para o admin**

- Painel com as vendas, os mais vendidos, a fila de envio e o que precisa de atenção.
- Pedidos separados por etapa: separar, enviar com rastreio, entregar e confirmar devoluções.
- Cadastro dos kits: preço, estoque, pré-venda, medidas do pacote e nível de reposição.
- Extrato do estoque de cada kit (toda mudança fica anotada) e reposição automática a cada duas semanas.

## O que o código tem de interessante

O foco do projeto é o backend:

- **O webhook da Stripe é a única fonte da verdade sobre o pagamento.** A assinatura é conferida sobre o corpo bruto da requisição. Cada evento é gravado com chave única na mesma transação da mudança do pedido, então um evento repetido (em sequência ou ao mesmo tempo) não tem efeito. O valor e a moeda são conferidos contra o pedido. A volta do cliente pelo navegador nunca muda nada.
- **O estoque nunca fica negativo.** A reserva é um `UPDATE ... WHERE stock >= @qty` atômico, na mesma transação que cria o pedido: dois clientes disputando a última unidade, só um leva (há um teste de concorrência com PostgreSQL real). Toda mudança de estoque grava um movimento no extrato na mesma transação, e os testes conferem que o estoque é sempre a soma do extrato.
- **Máquina de estados no domínio.** `Order.Status` tem `private set`. Cada transição é um método que confere o estado de origem e lança uma exceção, que a página traduz para 409. A concorrência é otimista, pelo `xmin` do PostgreSQL.
- **Redes de segurança, não o caminho principal:** conciliação com a Stripe a cada 10 minutos para pedidos parados, reembolso automático quando um pagamento chega sem estoque e liberação de reservas órfãs. Toda chamada à Stripe tem chave de idempotência.
- **Caixa de saída de e-mails.** O e-mail é anotado no banco na mesma transação da mudança que o causa e é enviado depois por um job, com novas tentativas. Nenhuma requisição espera o Gmail.
- **Segurança:** CSP sem nenhum script escrito na página, limite de tentativas por IP no login e no cadastro, bloqueio de conta, antiforgery em todo POST, sessão conferida no banco a cada requisição e segredos só em `user-secrets` e `.env`. Nenhum dado de cartão passa pela loja.
- **Testes:** cerca de 1.000 (345 de unidade e 660 de integração em 29/12/2026). Os de integração sobem a aplicação inteira com PostgreSQL real (Testcontainers) e eventos da Stripe assinados localmente. Regra do projeto: todo teste novo é visto falhando com uma sabotagem no código antes de ser aceito.
- **CI/CD:** cada PR roda formatação, build, testes e busca de segredos (gitleaks), e a `main` é protegida. O merge gera a imagem no GitHub Container Registry. O deploy espera uma aprovação manual, entra na VM por SSH com uma chave que só pode rodar o script de deploy, aplica as migrations num passo separado e confere se o site respondeu.
- **Operação:** backup diário do banco, criptografado com `age` e guardado na Cloudflare R2 (com restauração testada todo mês), `/health`, monitoramento externo e um alerta se o backup não rodar. Custo zero: tudo roda em planos gratuitos.

## Telas

| Catálogo | Página do kit |
|---|---|
| ![Catálogo com busca e filtros](docs/imagens/catalogo.png) | ![Página do Kit Brasa (base)](docs/imagens/kit.png) |

## Stack

.NET 10 · ASP.NET Core MVC + Razor · EF Core 10 + PostgreSQL 17 · ASP.NET Core Identity (cookies e Google) · Stripe (Payment Element e webhooks) · Melhor Envio (cotação de frete) · MailKit + Gmail · Tailwind CSS 4 + GSAP · xUnit + Testcontainers · Docker Compose · GitHub Actions + GHCR · Nginx + Let's Encrypt · Oracle Cloud Always Free · Cloudflare R2

## Arquitetura

Um monolito em quatro projetos, com as dependências apontando para dentro:

```mermaid
flowchart LR
    Web --> Application
    Web --> Infrastructure
    Infrastructure --> Application
    Infrastructure --> Domain
    Application --> Domain
```

- **Domain:** as regras de negócio (`Order`, `Product`, `Cart`, `Coupon`), sem nenhum pacote.
- **Application:** os casos de uso e as interfaces de tudo o que é externo (`IPaymentGateway`, `IShippingQuotes`, `IEmailSender`).
- **Infrastructure:** EF Core, Identity, Stripe, Melhor Envio, e-mail e os jobs.
- **Web:** controllers finos, páginas Razor e o webhook.

Os detalhes, com os fluxos de compra e de pagamento, estão em [`docs/ARQUITETURA.md`](docs/ARQUITETURA.md).

## Como rodar

### Os testes

Precisa só do [.NET 10 SDK](https://dotnet.microsoft.com/download) e do Docker ligado:

```bash
dotnet test tests/KeycapStore.UnitTests
dotnet test tests/KeycapStore.IntegrationTests
```

Os testes de integração sobem um PostgreSQL descartável pelo Testcontainers. A Stripe, o Melhor Envio, o Google e o e-mail são trocados por versões falsas, então nenhum teste fala com um serviço de verdade.

### A loja no seu computador

Precisa do .NET 10 SDK, do Docker, do Node.js e de contas de teste gratuitas na Stripe, no Melhor Envio (sandbox) e no Google Cloud (um cliente OAuth com `https://localhost:7290/signin-google` como endereço de retorno). A aplicação confere as configurações na partida e **não sobe** se faltar alguma.

1. Suba o banco e o Mailpit, uma caixa de e-mails falsa que fica em http://localhost:8025. Antes, copie o `.env.example` para `.env` e troque a senha.

   ```bash
   docker compose up -d db mailpit
   ```

2. Guarde as configurações secretas com o `user-secrets` (elas ficam fora do repositório):

   ```bash
   cd src/KeycapStore.Web
   dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Database=keycapstore;Username=keycapstore;Password=<a senha do .env>"
   dotnet user-secrets set "Stripe:SecretKey" "<chave secreta de teste da Stripe>"
   dotnet user-secrets set "Stripe:PublishableKey" "<chave publicável de teste da Stripe>"
   dotnet user-secrets set "Stripe:WebhookSecret" "<segredo mostrado pelo stripe listen>"
   dotnet user-secrets set "Authentication:Google:ClientId" "<ID do cliente OAuth>"
   dotnet user-secrets set "Authentication:Google:ClientSecret" "<segredo do cliente OAuth>"
   dotnet user-secrets set "MelhorEnvio:Token" "<token do sandbox do Melhor Envio>"
   dotnet user-secrets set "MelhorEnvio:ContactEmail" "<seu e-mail>"
   ```

3. Gere o CSS, crie as tabelas e rode a loja em https://localhost:7290:

   ```bash
   npm ci
   npm run build
   dotnet run -- migrate
   dotnet run --launch-profile https
   ```

4. Para a loja saber dos pagamentos, encaminhe os webhooks com a [Stripe CLI](https://docs.stripe.com/stripe-cli), num outro terminal:

   ```bash
   stripe listen --latest --events checkout.session.completed,checkout.session.async_payment_succeeded,checkout.session.async_payment_failed,checkout.session.expired --forward-to https://localhost:7290/webhooks/stripe
   ```

5. Para ter um admin, rode `dotnet run -- create-admin --email <seu e-mail>` dentro de `src/KeycapStore.Web`. A senha é gerada e mostrada uma vez só.

## Documentação

- [`docs/DEFINICOES.md`](docs/DEFINICOES.md): o escopo, as regras de negócio e o fluxo de pagamento.
- [`docs/ARQUITETURA.md`](docs/ARQUITETURA.md): as camadas, os fluxos, as transações e a operação.
- [`docs/decisoes/`](docs/decisoes/): 59 decisões (ADRs), cada uma com o contexto, as alternativas e o porquê.
- [`docs/STATUS.md`](docs/STATUS.md): o diário do projeto, com os marcos, as horas e o que deu errado no caminho.
- [`docs/runbooks/backup.md`](docs/runbooks/backup.md): como fazer e restaurar o backup.

## Como foi feito

Projeto de aprendizado, feito de 30/09 a 29/12/2026 (cerca de 80 horas), em marcos (v1 a V4) e PRs pequenos. Foi desenvolvido com o [Claude Code](https://claude.com/claude-code) como par de programação; as regras de trabalho estão em [`CLAUDE.md`](CLAUDE.md) e em [`.claude/rules/`](.claude/rules/).

## In English

KeycapStore is a portfolio e-commerce store for limited-batch keycap kits, built with .NET 10, ASP.NET Core MVC, EF Core + PostgreSQL and Stripe in test mode. The focus is the backend: a signed, idempotent Stripe webhook as the single source of truth for payments, atomic stock reservation with a stock ledger, an order state machine in the domain, an e-mail outbox, integration tests against a real PostgreSQL, and a CI/CD pipeline with manual approval. The store is live and bilingual at https://keycapstore.duckdns.org (switch to EN in the menu). The documentation is in Portuguese.
