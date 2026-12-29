# 0059. Cupom de primeira compra

- **Status:** Aceito
- **Data:** 2026-12-29
- **Relacionado:** ADR 0026 (sessão montada do snapshot do pedido), ADR 0037 (conciliação), ADR 0040 (Payment Element), ADR 0044 (um pedido aguardando pagamento por cliente), ADR 0049 (e-mails pela caixa de saída), ADR 0056 (painel do admin), ADR 0057 (loja em modo teste), `.claude/rules/pagamentos.md` §1, §2 e §6, V4 em `docs/STATUS.md`

## Contexto

O último item da V4 é o cupom de desconto. Ele mexe no que a loja tem de mais sensível: o **total do pedido**.

Hoje o total é "itens + frete", guardado no próprio pedido (os preços são copiados na criação). A sessão da Stripe é montada desse mesmo pedido, uma linha por kit e uma linha "Frete" (ADR 0026), e o webhook confere `amount_total` contra o total do pedido: se divergir, o pedido **não** é marcado como pago (`pagamentos.md` §2). Um desconto precisa manter três coisas iguais: o que o pedido diz, o que a Stripe cobra e o que o webhook confere.

Também leem o total: o reembolso (devolve o pagamento inteiro da Stripe, sem valor próprio), o painel do admin (soma os pedidos no banco), as páginas do pedido e do pagamento, o admin de envio, os e-mails e o "baixar meus dados".

## Decisão

As regras são escolhas do autor (29/12/2026).

1. **Um cupom só, de primeira compra:** o código **`PRIMEIRA10`**, o mesmo para todos, **sem validade**.
2. **10% sobre os itens.** O frete não tem desconto.
3. **Primeira compra = a conta nunca teve pedido pago.** Conta qualquer pedido que chegou a ser pago, mesmo que depois tenha sido cancelado, reembolsado ou devolvido (a lista `SalesStatuses.AllPaid`, a mesma do painel). Pedido que expirou ou falhou sem pagamento **não** conta: o cupom volta a valer.
4. **Vale na pré-venda**, como qualquer compra.
5. **O cliente digita o código no checkout**, num campo opcional (maiúsculas e minúsculas tanto faz; espaços nas pontas são ignorados). O código é conferido ao ver as opções de frete (o resumo já mostra o desconto) e **de novo no servidor** ao "Continuar para o pagamento", antes de reservar o estoque. O navegador nunca decide o desconto.
6. **O código chega por e-mail na criação da conta** (pelo cadastro e pelo Google), só para contas criadas daqui em diante, e só pelo e-mail: sem reenvio e sem mostrar na "Minha conta". É o segundo PR deste ADR.

Como a loja aplica o desconto (proposta do Claude, aceita pelo autor):

7. **Quem calcula o desconto é a loja, não a Stripe.** O desconto é **por unidade**: 10% do preço de cada kit, arredondado ao centavo (`MidpointRounding.AwayFromZero`), guardado em cada item do pedido (`UnitDiscount`), junto com o código usado (`CouponCode`). O desconto do pedido é a soma de "desconto × quantidade", e o total passa a ser **itens − desconto + frete**.
8. **A Stripe recebe cada kit pelo preço já com desconto** (preço − desconto por unidade) e o frete inteiro. Como a sessão continua montada do mesmo pedido, o `amount_total` é exatamente o total do pedido: o webhook, a conciliação e o reembolso **não mudam**.
9. **Recusas:** código desconhecido → "Cupom inválido."; conta que já teve pedido pago → "Este cupom é só para a primeira compra.". Nesses casos o pedido não é criado e nada é reservado.
10. **Onde o desconto aparece:** no resumo do checkout, na página de pagamento, na página do pedido, no admin de envio, no e-mail de "pagamento confirmado" e no "baixar meus dados". O painel do admin soma os pedidos já com o desconto.

## Alternativas consideradas

- **Cupons da própria Stripe** (desconto aplicado na sessão do Checkout): a Stripe faria a conta e decidiria o arredondamento e as linhas atingidas (na nossa sessão, o frete é uma linha como as outras). Uma diferença de um centavo entre a conta dela e a da loja faria o webhook recusar o pagamento como divergente, e o cupom teria de ser criado e mantido também na Stripe. Não foi conferido na documentação, porque não foi escolhido.
- **Desconto só no total, sem guardar por item:** a sessão da Stripe precisa de linhas; distribuir o desconto entre elas na hora de criar a sessão repetiria a conta em dois lugares, com o risco de as duas divergirem.
- **Código único por conta** (recomendação do Claude): só funcionaria na conta que recebeu o e-mail, o que dificultaria criar várias contas com e-mails inventados para ganhar descontos (o cadastro não confirma o e-mail). O autor preferiu o código igual para todos; o risco é aceito porque a loja fica em modo teste (ADR 0057).
- **Aplicação automática, sem código:** mais simples, mas não é um cupom.
- **Validade de 7 ou 30 dias, reenvio do código, mostrar na "Minha conta", mandar às contas antigas:** recusados pelo autor (menos regras).

## Consequências

- **Positivas:** um valor só, calculado num lugar só (o domínio), é o que o pedido mostra, o que a Stripe cobra e o que o webhook confere. Nenhum recurso novo da Stripe. Os pedidos antigos ficam com desconto zero.
- **Negativas / custos:**
  - Quem conhece o código usa em qualquer conta sem pedido pago, inclusive contas antigas e contas novas com e-mails inventados; quem exclui a conta e cria outra com o mesmo e-mail ganha o cupom de novo. Aceito (modo teste).
  - Se um pedido com cupom expirar, outro pedido com cupom for criado e o primeiro for pago depois (pagamento atrasado, M4), a conta terá dois pedidos pagos com cupom. Raro e aceito; o limite de um pedido aguardando pagamento por cliente (ADR 0044) impede o caso comum de dois pedidos ao mesmo tempo.
  - Quem paga com cupom e depois cancela perde o cupom (regra 3). Um pedido pago sem estoque, reembolsado sozinho, também conta como pago.
  - O Dashboard da Stripe mostra os preços já com desconto, sem o nome do cupom; o código fica só no pedido da loja.
  - Com o desconto arredondado por unidade, a soma pode diferir em centavos de "10% do total dos itens" em preços que não terminam em 0. É a conta que a loja mostra e cobra, então não há divergência com a Stripe.
  - Um cupom novo no futuro reaproveita `CouponCode` e `UnitDiscount`, mas precisa de outro ADR para as regras dele.
- **Como saber se deu errado:** um pedido com cupom recusado pelo webhook como valor divergente (log de erro), ou uma conta com pedido pago conseguindo o desconto.
