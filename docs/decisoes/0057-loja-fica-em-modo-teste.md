# 0057. A loja fica em modo teste: sem go-live

- **Status:** Aceito
- **Data:** 2026-12-21
- **Relacionado:** `docs/DEFINICOES.md` §1, §11, D02; ADR 0018 (backups), ADR 0025 (roadmap e "parte legal libera o go-live"), ADR 0032 (arrependimento), ADR 0033 (exclusão de conta), ADR 0041 (frete pelo Melhor Envio)

## Contexto

Desde o começo a loja funciona em **modo teste, pronta para produção** (D02), e o `DEFINICOES.md` §11 já dizia que a v1 "não vai para produção". Mesmo assim, o go-live virou um objetivo implícito: o ADR 0025 pôs a parte legal da v2 primeiro porque ela "libera o go-live", e vários ADRs e o `docs/STATUS.md` passaram a guardar pendências "para o go-live": termos de uso, política de privacidade, prazo de guarda dos pedidos, nota fiscal, frete de volta no arrependimento, job de anonimização, avisar a Stripe da exclusão de conta, chaves de produção da Stripe, Pix em produção e conta de produção no Melhor Envio.

Em 21/12/2026, ao montar a lista do que faltava, o autor respondeu que esses itens não serão feitos: os kits e as marcas são fictícios, ninguém vai comprar de verdade, e a loja é um projeto de portfólio para aprender .NET.

## Decisão

A KeycapStore **fica para sempre em modo teste**: chaves de teste da Stripe, sandbox do Melhor Envio, nenhum cliente real. O go-live **sai dos planos**.

- O checklist do `DEFINICOES.md` §11 continua no documento como registro do que seria preciso, mas **não é trabalho pendente**.
- As pendências "para o go-live" dos ADRs 0032, 0033 e 0041 e do `docs/STATUS.md` ficam **adormecidas**: nenhuma entra nos próximos passos.
- A qualidade de produção continua valendo (testes, segurança, webhooks, idempotência, backups, monitoramento), porque é ela que o portfólio mostra. A loja continua publicada em https://keycapstore.duckdns.org.
- O teste mensal de restauração do backup continua: ele prova o processo, não depende de clientes reais.

## Alternativas consideradas

- **Fazer o go-live:** exigiria textos jurídicos, nota fiscal, cadastro completo na Stripe e no Melhor Envio e cuidar de dados de clientes reais, para vender produtos que não existem. Rejeitada pelo autor.
- **Deixar o go-live "para um dia":** manteria a lista de pendências viva no STATUS e nas propostas de cada sessão, sem que ninguém pretenda fazê-la. Rejeitada: a lista atrapalha a escolha do próximo passo.

## Consequências

- **Positivas:** o tempo vai para o que o portfólio mostra (código, testes, operação); o STATUS fica mais curto; nenhum dado pessoal real precisa ser tratado de propósito.
- **Negativas / custos:** o pagamento nunca é provado com dinheiro real; o Pix em produção, o frete de produção e a conta Stripe ativada ficam sem teste; o pedido de 16/10 com nome e endereço que parecem reais continua no banco até alguém excluir a conta ou o pedido ser apagado à mão.
- **Como saber se deu errado:** se o autor decidir vender algo de verdade, este ADR é substituído e o checklist do §11, com as pendências dos ADRs 0032, 0033 e 0041, volta a ser o ponto de partida.
