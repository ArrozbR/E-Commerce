# Regras de pagamento (Stripe)

Estas regras são inegociáveis. Qualquer código que toque em pedido, estoque, sessão da Stripe ou webhook deve segui-las. Justificativas completas em `docs/DEFINICOES.md` §7–§8 e nos ADRs 0003–0007.

## 1. Fonte da verdade

- **O webhook assinado da Stripe é a ÚNICA fonte da verdade sobre pagamento.** Só o handler do webhook muda um pedido para `Paid`, `AwaitingConfirmation`, `Expired`, `Failed` ou `PaidOutOfStock`. `Refunded` só pelo job de reembolso, depois de a Stripe aceitar o reembolso.
- **O redirecionamento (`success_url`) não prova nada.** A página de retorno apenas consulta o próprio backend (`GET /orders/{id}/status`, restrito ao dono do pedido) e **nunca** altera estado.
- Nenhum endpoint de admin, nenhuma tela e nenhum comando altera estado de pagamento. **Exceção (ADR 0031):** o cliente pode **cancelar** o próprio pedido `Paid`/`Picking`; o reembolso continua sendo do job, pela API da Stripe. **Exceção (ADR 0032):** o cliente pode **desistir** (arrependimento) de um pedido `Shipped` ou `Delivered` há até 7 dias; o reembolso também é do job. **Exceção (ADR 0037):** a **conciliação** pode levar um pedido parado (`AwaitingPayment`/`AwaitingConfirmation` com sessão, há mais de 40 min) a `Paid`, `PaidOutOfStock` ou `Expired`, **somente** pelo que a API da Stripe responder sobre a sessão desse pedido, e pelo **mesmo código** de transição do webhook (com a conferência de valor e moeda). **Cancelar o pagamento (ADR 0044) não é exceção:** o cliente pode pedir à Stripe que **expire a sessão** de um pedido `AwaitingPayment` dele; a requisição não muda o pedido, e o `Expired` + estoque continuam vindo do webhook `checkout.session.expired`. Se a Stripe **recusar** expirar (a sessão já não está aberta), a loja consulta a sessão desse pedido e aplica a transição da conciliação na hora (ADR 0054), com as mesmas regras da exceção acima, exceto os 40 minutos. **Exceção (ADR 0042):** o **fechamento da pré-venda** (job, 1 hora depois do fim da campanha) cancela os pedidos `Paid` de um lote que não atingiu o mínimo, pelo mesmo `Cancel()`; o reembolso continua sendo do job.
- Consultar a API da Stripe (polling) é só rede de segurança (conciliação a cada 10 min, ADR 0037), nunca o caminho principal.

## 2. Webhook: `POST /webhooks/stripe`

Ordem obrigatória:

1. **Ler o corpo bruto** da requisição (sem model binding) e verificar a assinatura com o header `Stripe-Signature` e o segredo `whsec_...`, usando o SDK oficial (`EventUtility.ConstructEvent`). A verificação vive na `Infrastructure`.
2. Se a assinatura for inválida ou estiver ausente, responder **`400`**, sem tocar no banco.
3. Tipos tratados:
   - `checkout.session.completed`
   - `checkout.session.async_payment_succeeded`
   - `checkout.session.async_payment_failed`
   - `checkout.session.expired`

   Qualquer outro tipo recebe **`200`** e é ignorado, com um log de nível Debug. (Spike de 30/09/2026: com Pix no Checkout, `checkout.session.completed` chegou só depois do Pix pago, já com `paid`, e nenhum `async_payment_*` apareceu. Esses eventos e o ramo `unpaid` são mantidos como defesa. O caminho de falha e expiração do Pix ainda precisa ser observado: Q1b em `docs/STATUS.md`.)
4. **Tudo numa única transação no banco:**
   1. `INSERT` do `event.id` em `ProcessedStripeEvents` (restrição **UNIQUE**). Uma violação de unicidade significa duplicata: responder **`200`** sem nenhum efeito.
   2. Carregar o pedido por `metadata.order_id`. Se o pedido não existir, registrar Warning e responder **`200`**.
   3. **Conferir `amount_total` e `currency` contra o pedido.** Se divergirem, **não** marcar como pago, registrar um alerta (Error) e responder `200`.
   4. Aplicar a transição **pelo método do domínio** (seção 4).
   5. Commit e resposta **`200`**.
5. Qualquer exceção **desfaz a transação inteira** e o endpoint responde **`500`**, para a Stripe tentar de novo. Nunca responder `200` quando o processamento falhou.
6. O handler precisa ser rápido. Nada de chamadas lentas ou de e-mail dentro da requisição do webhook.

### Mapeamento evento → transição

| Evento | Condição | Transição |
|---|---|---|
| `checkout.session.completed` | `payment_status == "paid"` | `ConfirmPayment()` → `Paid` |
| `checkout.session.completed` | `payment_status == "unpaid"` | `MarkAwaitingConfirmation()` → `AwaitingConfirmation` |
| `checkout.session.async_payment_succeeded` | — | `ConfirmPayment()` → `Paid` (aceito também a partir de `AwaitingPayment`, para eventos fora de ordem) |
| `checkout.session.async_payment_failed` | — | `MarkFailed()` → `Failed` + **liberar estoque** |
| `checkout.session.expired` | — | `Expire()` → `Expired` + **liberar estoque** |

**A decisão é pelo `payment_status`, nunca pelo meio de pagamento.** Não existe `if (method == "pix")` no fluxo.

## 3. Idempotência

- **Webhook:** o `event.id` é gravado em `ProcessedStripeEvents` com UNIQUE, **na mesma transação** da mudança de estado. Nunca "consultar e depois inserir" (condição de corrida). Inserir primeiro e tratar a violação.
- **Estado:** as transições são condicionais (concorrência otimista via token de concorrência do EF Core, ou `UPDATE ... WHERE Status = @esperado`). Uma segunda execução encontra o estado já alterado e não faz nada.
- **Chamadas à API da Stripe** sempre com uma chave de idempotência determinística:
  - criar sessão: `session-{orderId}`
  - reembolso: `refund-{orderId}`
- **Nunca** usar `lock`, `SemaphoreSlim`, `Mutex` ou Redis para garantir unicidade. **A garantia mora no banco.** Um lock em memória não funciona com mais de um processo.

## 4. Estados do pedido

- `Order.Status` tem **`private set`**. Nenhum código fora da entidade atribui status.
- Cada transição é um método da entidade `Order`, que valida o estado de origem e lança `InvalidOrderTransitionException` se a transição não for permitida. A camada Web traduz essa exceção para **`409 Conflict`**.

| Método | De | Para | Quem chama |
|---|---|---|---|
| (criação) | — | `AwaitingPayment` | caso de uso de checkout |
| `MarkAwaitingConfirmation()` | `AwaitingPayment` | `AwaitingConfirmation` | webhook |
| `ConfirmPayment()` | `AwaitingPayment`, `AwaitingConfirmation` | `Paid` | webhook |
| `Expire()` | `AwaitingPayment` | `Expired` | webhook |
| `MarkFailed()` | `AwaitingPayment`, `AwaitingConfirmation` | `Failed` | webhook, falha ao criar sessão, job de órfãos |
| `MarkOutOfStock()` | (confirmação sem reserva) | `PaidOutOfStock` | webhook |
| `Cancel()` | `Paid`, `Picking` | `Cancelled` (+ estoque devolvido na mesma transação) | cliente dono do pedido (ADR 0031); job de fechamento da pré-venda que não atingiu o mínimo (ADR 0042) |
| `MarkRefunded()` | `PaidOutOfStock`, `Cancelled` / `Withdrawn` | `Refunded` / `AwaitingReturn` (ADR 0032) | job de reembolso |
| `StartPicking()` | `Paid` | `Picking` | admin |
| `MarkShipped(trackingCode)` | `Picking` | `Shipped` | admin |
| `MarkDelivered(deliveredAt)` | `Shipped` | `Delivered` (grava `DeliveredAt`) | admin |
| `Withdraw(now)` | `Shipped`, ou `Delivered` com `now <= DeliveredAt + 7 dias` | `Withdrawn` | cliente dono do pedido (ADR 0032) |
| `ConfirmReturn()` | `AwaitingReturn` | `Returned` (+ estoque devolvido **só se o admin marcar**) | admin (ADR 0032) |

- **Admin:** um endpoint por ação (`POST /admin/orders/{id}/start-picking`, `/ship`, `/deliver`). **Nunca um PATCH genérico de status.**
- Cancelamento (v2, ADR 0031): só o dono, só de `Paid`/`Picking`; o reembolso é do job, nunca da requisição.
- Arrependimento (v2, ADR 0032): só o dono; reembolso na hora pelo job (sem esperar a devolução); o estoque só volta quando o admin confirma a devolução e marca "volta ao estoque".

## 5. Estoque

- `Product.Stock` = quantidade **disponível para venda**. Reservar = decrementar. Liberar = incrementar.
- **Reserva** em "Finalizar", na mesma transação que cria o pedido, **atômica e condicional**:
  ```sql
  UPDATE products SET stock = stock - @qty WHERE id = @id AND stock >= @qty AND is_active
    AND (pre_order_ends_at IS NULL OR pre_order_ends_at > @now)
  ```
  (ou `ExecuteUpdateAsync` equivalente). Se afetar 0 linhas, a transação inteira é desfeita, e o cliente vê "esgotado". **Nunca ler o estoque, checar em C# e depois gravar.** Produto inativo não é reservado, nem no "Finalizar" nem na nova reserva do pagamento atrasado (ADR 0034).
- **Limites da reserva (ADR 0044):** no máximo **1 pedido aguardando pagamento por cliente** (índice único parcial `IX_orders_CustomerId_Open`, a violação vira a recusa `OpenOrderExists`) e no máximo **10 unidades por kit** (`Cart.MaxQuantityPerItem`). Os itens reservados são os **mesmos que foram cotados** no frete; se o carrinho mudou durante a cotação, o "Finalizar" é recusado (`CartChanged`). As cotações de frete têm limite por cliente e no total (`ShippingQuoteLimits`).
- **Liberação SÓ por evento da Stripe** (`expired`, `async_payment_failed`). **Nunca por timer próprio.**
- **Pré-venda (ADR 0042):** as vagas do lote são o próprio `Stock` e a reserva é a mesma; a campanha precisa estar aberta (condição acima, também na nova reserva do pagamento atrasado). Um lote que não atingiu o mínimo devolve as vagas pelo `Cancel()` de cada pedido. O fechamento começa com um `UPDATE` condicional que tira o produto de venda e tranca a linha (ADR 0044); só depois confere pagamentos pendentes e conta as vendas. O "Salvar datas" grava com `WHERE` sem resultado do lote.
- **Única exceção (D35):** um job libera pedidos `AwaitingPayment` **sem `StripeSessionId`** há mais de 10 minutos. Sem sessão, não existe forma de pagar.
- Se a criação da sessão na Stripe falhar: `MarkFailed()` + liberar estoque (compensação).
- **Ajuste de estoque pelo admin (ADR 0034):** sempre por diferença, `UPDATE products SET stock = stock + @delta WHERE id = @id AND stock + @delta >= 0`. Nunca gravar um valor final de estoque lido antes.
- **Cancelamento pelo cliente (ADR 0031):** `Cancel()` + liberar estoque, na mesma transação.
- **Arrependimento (ADR 0032):** a desistência **não** mexe no estoque (o produto está com o cliente). O estoque volta só em `ConfirmReturn()`, se o admin marcar, na mesma transação.
- **Extrato (ADR 0058):** toda mudança de estoque grava um movimento em `stock_movements` (`RecordStockMovement`) **na mesma transação** da mudança, com o motivo e, quando houver, o pedido. O estoque de um kit é sempre a soma dos movimentos dele (saldo de abertura incluído). Um caminho novo que mexer no estoque precisa anotar e ganhar a conferência nos testes (`StockLedger.AssertBalancedAsync`). Dentro de um *savepoint*, anotar só depois de saber que tudo deu certo: desfazer até o *savepoint* não desfaz o que o EF já está acompanhando.
- **Reposição automática (ADR 0058):** só kits **à venda**, **fora da pré-venda** e com **nível** preenchido, completados até o nível no ciclo do calendário (`RestockSchedule`: segunda-feira sim, segunda-feira não, às 9h de Brasília). Numa transação só: primeiro o `INSERT` do número do ciclo em `restock_cycles` (chave primária; violação = outra rodada já fez), depois os kits trancados com `FOR UPDATE` em ordem de `Id`, o `UPDATE` por diferença e o movimento `Restocked`. Nunca "conferir se o ciclo já foi feito e depois repor" sem a chave.
- A confirmação de pagamento **não** mexe no estoque (ele já foi reservado). Se a reserva tiver sido liberada: tentar reservar de novo de forma atômica. Se conseguir → `Paid`. Se não → `PaidOutOfStock` → reembolso automático (`refund-{orderId}`) → `Refunded`. Se o reembolso falhar, o pedido continua em `PaidOutOfStock` e gera um alerta.

## 6. Criação da sessão do Checkout

- `mode = payment`, `ui_mode = elements` (Payment Element com a sessão do Checkout, ADR 0040; antes `hosted_page`). O `client_secret` da sessão vai **só para o dono** do pedido e nunca aparece em log; o Stripe.js é carregado direto de `js.stripe.com` com a chave publicável.
- `line_items` em **`brl`**, montados **a partir do snapshot do pedido no servidor**. Preço vindo do cliente é ignorado.
- **Cupom (ADR 0059):** o desconto é calculado pela loja e guardado em cada item do pedido (`UnitDiscount`); a linha de cada kit vai à Stripe pelo preço **já com desconto**, e o frete vai inteiro. Nunca usar os cupons da Stripe nem recalcular o desconto fora do domínio: o `amount_total` precisa continuar igual ao `Order.Total`. O código é conferido de novo no servidor no "Finalizar", antes da reserva.
- `client_reference_id` = `orderId` e `metadata["order_id"]` = `orderId`.
- `expires_at` = **criação do pedido (`Order.CreatedAt`) + 31 minutos** (ADR 0026). Nunca "agora": a nova tentativa com a mesma chave de idempotência precisa dos mesmos parâmetros, e a Stripe exige no mínimo 30 minutos.
- `payment_method_options.pix.expires_after_seconds` = **1800**.
- `return_url` → `/orders/{id}/return` (com `ui_mode = elements` não existem `success_url` nem `cancel_url`).
- Chave de idempotência `session-{orderId}`.
- Os meios de pagamento (cartão e Pix) são habilitados no Dashboard. Nada de lista fixa no código, exceto se o spike provar que é necessário.
- Gravar o `StripeSessionId` no pedido logo após a criação.
- Limites do Pix: de R$ 0,50 a R$ 3.000. Acima disso, o Checkout não oferece Pix, e isso é aceito.

## 7. Segredos e dados

- `sk_...` (chave secreta) e `whsec_...` (segredo do webhook) **nunca** aparecem em código, `appsettings*.json`, imagem Docker, log ou mensagem de erro.
  - Em desenvolvimento: `dotnet user-secrets`.
  - Em produção: `.env` fora do repositório.
- Configuração via Options (`StripeOptions`) com **`ValidateOnStart`**: a aplicação não sobe sem as chaves.
- **Chaves de teste e de produção nunca no mesmo ambiente.** Nenhum `if (isTest)` no fluxo de pagamento.
- **Dados de cartão nunca passam pelo sistema.** Só guardamos os IDs da Stripe (`cs_...`, `pi_...`, `re_...`, `evt_...`).
- Logs do fluxo de pagamento incluem **`event.id` e `orderId`**, e **nunca** e-mail, nome, endereço ou payload completo do evento.

## 8. Testes obrigatórios

Toda mudança no fluxo de pagamento vem acompanhada de testes que cubram, no mínimo, o cenário alterado entre os listados em `docs/DEFINICOES.md` §10.1. Os de **integração** (PostgreSQL real, eventos assinados localmente) são obrigatórios para:
- assinatura inválida
- duplicata em sequência
- duplicata em paralelo
- reserva concorrente do último item
- expiração duplicada
- evento fora de ordem
- rollback em falha
