# 0056. Painel do admin

- **Status:** Aceito
- **Data:** 2026-12-21
- **Relacionado:** ADR 0028 (página mínima de envio), ADR 0034 (cadastro de produtos), ADR 0042 (pré-venda), V4 em `docs/STATUS.md`

## Contexto

O admin tem duas listas, de pedidos (`/admin/orders`) e de produtos (`/admin/products`), mas nenhuma visão geral. Para saber quanto a loja vendeu, o que vende mais ou o que está acabando, é preciso abrir o banco. E um pedido pago sem estoque cujo reembolso automático falhou só aparece no log do servidor, que ninguém olha.

Limites que já existiam: o pedido guarda a hora em que foi **criado** (`CreatedAt`), não a hora do pagamento; o catálogo já mostra "Últimas N unidades" com 3 unidades ou menos (número escrito direto na página); custo zero e CSP sem scripts de fora, então nenhuma biblioteca de gráficos.

## Decisão

Uma página **`/admin`** (só para o papel Admin) com cinco partes. As escolhas são do autor.

1. **Vendas, em duas subabas** (`?view=kept` e `?view=all`):
   - **"Vendas que valem"** (a primeira): pedidos `Paid`, `Picking`, `Shipped` e `Delivered`.
   - **"Tudo o que foi pago"**: essas e as **desfeitas** (`PaidOutOfStock`, `Cancelled`, `Refunded`, `Withdrawn`, `AwaitingReturn`, `Returned`), com o desfeito mostrado também à parte.
   - O valor é o **total do pedido**, com frete, como o cliente pagou.
   - As listas de situações ficam num lugar só (`SalesStatuses`, na Application), e um teste garante que toda situação do pedido está classificada.
2. **"Hoje" pela hora de criação do pedido**, no horário de Brasília (desde 00:00). A diferença para a hora do pagamento é de no máximo 31 minutos, porque a sessão da Stripe expira 31 minutos depois da criação (ADR 0026). Nenhuma coluna nova e nenhuma mudança no `ConfirmPayment`.
3. **Período com seletor** (`?period=7`, `30` ou `all`), começando em **30 dias**. Os dias contam o de hoje: "7 dias" vai das 00:00 de seis dias atrás até agora. O seletor vale para o cartão do período e para os **mais vendidos**: os **5 kits** com mais **unidades**; no empate, o que rendeu mais (sem o frete); depois, o nome. O nome mostrado é o **atual** do catálogo.
4. **Estoque baixo: 3 unidades ou menos**, a mesma constante do catálogo (`Product.LowStockThreshold`). Só kits **ativos** e **fora da pré-venda** (as vagas não são estoque). Esgotados primeiro.
5. **Extras:**
   - **Fila de envio em números** (a separar, em separação, enviados aguardando entrega, devoluções a confirmar), com link para `/admin/orders`. Mostra o estado atual, sem período. "A separar" conta todos os pedidos `Paid`, inclusive os de pré-venda que esperam o fechamento do lote (a página de envio mostra quais são).
   - **"Precisa de atenção":** pedidos em `PaidOutOfStock`, `Cancelled` ou `Withdrawn`. O job de reembolso tira o pedido dessas situações em cerca de 1 minuto; um pedido que continua ali indica falha no reembolso.
   - **"Painel" no menu**, antes de "Envio" e "Produtos".
   - **Páginas de pedidos e de produtos no visual de cartões:** num segundo PR, separado, por ser só visual.

Valores inválidos no endereço são ignorados (voltam ao padrão), como nos filtros do catálogo. A página não usa JavaScript: subabas e seletor são links.

## Alternativas consideradas

- **Só as vendas que valem** ou **só tudo o que foi pago:** o autor quis as duas visões.
- **Hora do pagamento (`PaidAt`):** mais exata, mas exige migration e mudança no `ConfirmPayment` (peça central do pagamento) para uma diferença de no máximo 31 minutos perto da meia-noite.
- **Período fixo de 30 dias ou "desde sempre":** o fixo curto ficaria quase vazio (a loja é de teste e tem poucos pedidos); o "desde sempre" não mostra o que vende agora.
- **Limite de estoque por kit:** exige coluna, migration e campo no admin; fica para a reposição automática, que vai precisar de um "nível combinado" por kit.
- **Biblioteca de gráficos:** custo de manutenção e uma exceção no CSP por pouco ganho com 6 kits.

## Consequências

- **Positivas:** visão geral sem abrir o banco; reembolso travado visível; uma regra única do que é "venda" e do que é "estoque baixo".
- **Negativas / custos:** "hoje" pode errar por minutos perto da meia-noite; as somas são feitas em consultas que leem os pedidos do período (com milhares de pedidos por dia, seria preciso agregar de outro jeito); a página não se atualiza sozinha.
- **Como saber se deu errado:** números do painel diferentes de uma consulta direta no banco; um pedido que fica em "Precisa de atenção" depois de o reembolso aparecer na Stripe; uma situação nova do pedido sem classificação (o teste falha).
