# 0058. Extrato do estoque e reposição automática

- **Status:** Aceito
- **Data:** 2026-12-28
- **Relacionado:** ADR 0034 (ajuste de estoque pelo admin), ADR 0042 (pré-venda), ADR 0051 ("avise-me quando voltar"), ADR 0056 (painel do admin), ADR 0057 (loja em modo teste), `.claude/rules/pagamentos.md` §5, V4 em `docs/STATUS.md`

## Contexto

Um kit esgotado fica esgotado até o admin lembrar de usar o "Ajustar estoque". A V4 previa uma **reposição automática** (ideia do autor: a cada 2 semanas, voltar a um nível combinado ou repor pelo consumo). Como a loja não tem produtos reais nem fornecedor (ADR 0057), a reposição faz o papel de um fornecedor que entrega a cada 2 semanas.

O estoque também não tem histórico: ninguém sabe dizer por que um kit tem 7 unidades. O ADR 0034 deixou isso como questão em aberto ("os ajustes não guardam histórico"), e o ADR 0056 deixou o "nível por kit" para a reposição.

Hoje o estoque muda em **4 lugares** do código, todos por diferença e num `UPDATE` condicional:

| Lugar | Mudança | Quando |
|---|---|---|
| `CheckoutService` | − | reserva no "Finalizar" |
| `StockRelease.ReleaseStockAsync` | + | devolução: pedido expirado, pagamento que falhou, pedido sem sessão de pagamento, cancelamento (do cliente ou do lote de pré-venda) e devolução do arrependimento com volta ao estoque |
| `StockRelease.TryReserveStockAsync` | − | nova reserva do pagamento que chegou depois da expiração |
| `ProductAdminService.AdjustStockAsync` | + ou − | ajuste do admin |

Além deles, o estoque nasce na **criação** do kit.

## Decisão

As cinco escolhas são do autor (28/12/2026).

1. **Repor até um nível combinado.** Cada kit pode ter um **nível de reposição**. Na reposição, um kit abaixo do nível recebe a diferença (nível 20 com 7 em estoque → entram 13); no nível ou acima dele, nada muda.
2. **Só os kits com o nível preenchido.** O nível vazio quer dizer "sem reposição": o kit é uma edição limitada e pode esgotar de vez. **Pré-venda nunca é reposta** (as vagas do lote não mudam depois de criadas, ADR 0042) e não tem o campo. Um kit **fora de venda** é pulado; volta a ser reposto quando voltar à venda.
3. **Calendário da loja: segunda-feira sim, segunda-feira não, às 9h de Brasília.** O primeiro ciclo começa em **04/01/2027, 9h** (12:00 UTC); o ciclo *n* começa 14 × *n* dias depois. A tarefa automática que já roda a cada minuto (`OrderMaintenanceJob`) confere se o ciclo atual já foi feito. Se a loja estava fora do ar no começo do ciclo (um deploy, por exemplo), a reposição acontece quando ela voltar, **uma vez só por ciclo**. A garantia mora no banco: uma tabela de ciclos com o número do ciclo como chave; a rodada anota o ciclo **antes** de repor, na mesma transação, e uma segunda rodada esbarra na chave (o mesmo padrão do `processed_stripe_events`). Cada kit é reposto com a sua linha trancada (`SELECT ... FOR UPDATE`), para que uma reserva simultânea espere a reposição terminar e a soma continue certa.
4. **O admin vê o básico:** o campo "Nível de reposição" no cartão de cada kit normal, "Próxima reposição: …" no topo da página de produtos e "Última reposição: +N em …" no cartão. O "estoque baixo" continua com o limite fixo de 3 (`Product.LowStockThreshold`). Não existe "Repor agora": o "Ajustar estoque" já cobre a reposição à mão.
5. **Extrato completo do estoque.** Toda mudança de estoque grava um **movimento** (tabela `stock_movements`: kit, data, quantidade com sinal, motivo e, quando houver, o pedido) **na mesma transação** da mudança. Os motivos:
   - **saldo de abertura:** gravado pela migration com o estoque de cada kit naquele momento, porque o passado não tem registro;
   - **kit criado:** o estoque inicial (ou as vagas de uma pré-venda);
   - **reserva** do pedido (−) e **nova reserva** do pagamento atrasado (−);
   - **devolução**, com o motivo deduzido da situação em que o pedido acabou de entrar: expirado, falhou, cancelado ou devolvido;
   - **ajuste do admin** (+ ou −);
   - **reposição automática** (+).

   **A regra de ouro:** o estoque de um kit é sempre a soma dos movimentos dele. Os testes conferem essa soma depois de cada caminho; um caminho novo que esquecer de anotar faz o teste falhar. A nova reserva anota os movimentos **só depois** de reservar todos os itens, porque desfazer até o *savepoint* não desfaz entidades que o EF já está acompanhando. O cartão do kit ganha o link **"Ver extrato"**, que abre os movimentos do mais novo ao mais antigo. Não se guarda **quem** ajustou: a loja tem um admin só.

**Entrega em 2 PRs:** primeiro o extrato (decisão 5); depois a reposição (decisões 1 a 4), que já grava os seus movimentos no extrato.

## Alternativas consideradas

- **Repor o que vendeu no período:** exige definir o que conta como "vendido" (cancelado? devolvido?), e um kit que ninguém comprou nunca recebe nada. As duas regras juntas, escolhidas por kit, dobrariam os testes.
- **Todos os kits com um nível padrão:** acaba com a ideia de edição limitada da loja.
- **Cada kit no seu ritmo** ou **intervalo por kit:** mais estado guardado por kit, mais campos e uma "próxima reposição" diferente para cada um.
- **Estoque baixo pelo nível de cada kit:** duas regras no painel (a fixa, para os kits sem nível, e a do nível) para pouca diferença.
- **Botão "Repor agora":** um segundo caminho para a mesma coisa que o "Ajustar estoque" já faz.
- **Só as reposições no histórico**, ou **reposições + ajustes:** o autor quis o extrato completo, que também responde "por que este kit tem 7 unidades?".
- **Gatilho no banco gravando os movimentos sozinho:** nunca esqueceria um caminho, mas não sabe o motivo nem o pedido, e as regras do projeto não usam procedimentos no banco.

## Consequências

- **Positivas:** o estoque se explica sozinho (cada unidade tem uma linha); kits esgotados voltam sem ação do admin, e o "avise-me quando voltar" (ADR 0051) avisa os inscritos sem código novo, porque o job já confere o estoque a cada minuto; a reposição não repete dentro do ciclo nem com dois processos.
- **Negativas / custos:** mais uma escrita em cada mudança de estoque, inclusive dentro do webhook (um `INSERT` por item, na transação que já existe); a tabela cresce com cada pedido (algumas linhas por pedido, irrelevante no tamanho da loja); todo caminho novo que mexer no estoque precisa anotar o movimento; o extrato só começa no saldo de abertura; uma reserva de um pedido que ainda não foi pago pode fazer a reposição completar o nível e, se o pedido expirar depois, o estoque passar do nível (aceito: a próxima reposição não tira nada).
- **Como saber se deu errado:** um kit cujo estoque é diferente da soma do extrato; dois movimentos de reposição do mesmo kit no mesmo ciclo; um kit de pré-venda ou fora de venda reposto.
