# Registro de decisões e pendências

[Índice](00-overview.md) · [Decisões](DECISIONS.md)

**Versão de planejamento de 16/12/2026.** Uma decisão de produto define o comportamento esperado. Uma proposta técnica precisa ser verificada em implementação. A [linha histórica](../DECISIONS.md) permanece como evidência do sistema de origem.

## Decisões de produto e arquitetura

| ID | Decisão | Consequência |
|---|---|---|
| D01 | Monólito modular em ASP.NET Core 11 JIT, API e Worker | Reaproveitar FastEndpoints, domínio e testes de backend |
| D02 | EF Core Code First, SQL especializado e PostgreSQL | Reaproveitar o modelo histórico seletivamente, sem Atlas no novo banco |
| D03 | Banco compartilhado, schemas por domínio, RLS, filtros e FKs compostas | Validar isolamento no pool, no Worker e nas consultas gerenciais |
| D04 | Tenant distinto de empresa, UUID v7 e documento alternativo | Adaptar vínculos, login, sincronização e armazenamento |
| D05 | Catálogos independentes, copiáveis ou compartilhados | Configuração de preço e crédito por empresa |
| D06 | Uma variação mínima por produto, embalagem e fator explícitos | Preservar o histórico comercial e fiscal. Kits agora, produção depois |
| D07 | Saldo por depósito, custo por estabelecimento e variação | Manter reservas, trânsito, rastreabilidade, inventário e ajustes |
| D08 | Preço por empresa com exceção de loja e compras conferidas | Aprovar reajustes e preservar condições históricas |
| D09 | Pedido, financeiro, fiscal, estoque e entrega independentes | Trocas, entregas parciais e comissões vinculadas |
| D10 | Razão por partidas dobradas e correções por reversão | Fechamentos e conciliação por período |
| D11 | OS com estados internos e etapas configuráveis | Preservar checklists, agendamento, garantias e atendimento offline |
| D12 | MEI e Simples Nacional primeiro | Motor próprio e adaptadores sujeitos a homologação |
| D13 | Identidade global, perfis por vínculo e planos versionados | Cobrança por tenant, recursos adicionais e operadores separados |
| D14 | Clientes offline compatíveis e operações idempotentes | Manter cursor e código local pesquisável |
| D15 | Auditoria por revisão e eventos | SQL especializado também publica alterações |
| D16 | Construtor de relatórios na primeira versão | Métricas controladas, permissões e quatro formatos |

## Revisão de 19/12/2026

- D17. [Licenças](07-saas.md) por tenant. A vaga de um e-mail pendente é compartilhada entre convites e convertida em uso no aceite. Cancelamento ou expiração libera a vaga se não houver outro vínculo ativo ou pendente. Substitui a proposta de medição de 16/12. O teste LastInvitationSeatIsSharedAcrossCompaniesAndReleasedOnCancellation cobre concorrência, ativação e expiração.

- D18. Venda offline de competência fechada preserva a data original e recebe ajuste separado em competência aberta após autorização contábil. Substitui a pendência de política de 16/12 em [livro-razão](14-ledger.md). A autorização não altera sessões de caixa encerradas nem habilita a cobrança novamente. O teste ApprovedLateSalePostsOnceInOpenPeriodWithoutReopeningOrChangingOriginalDate cobre o reenvio.

- D19 (19/12/2026). Por decisão do produto, a API de produção será a de [backend](../../backend/README.md). A compatibilidade com a API legada deixa de ser requisito. Substitui a exigência anterior do [plano](23-migration-plan.md) de manter um adaptador de borda para o contrato legado. A nova API pode usar `/v1` sem reproduzir os contratos anteriores. Atualizar e testar os consumidores que serão publicados com ela. Preservar os dados e reconciliar operações offline antes do corte. Verificar os fluxos ponta a ponta conforme [testes e aceite](22-testing.md). Esta decisão não executa a implantação.

- D20 (19/12/2026). Por decisão do produto, todos os [relatórios](20-reporting.md) usam `America/Sao_Paulo` para interpretar períodos relativos e exibir instantes, inclusive consolidações entre lojas. Substitui a proposta de resolver períodos no fuso de cada loja. Datas comerciais já gravadas mantêm seu dia original. Validar virada do dia, troca de ano, fevereiro bissexto e clientes em outros fusos em [report-calendar.test.ts](../../frontend/src/pages/reports/report-calendar.test.ts).

- D21 (19/12/2026). Qualquer autor pode publicar a própria versão de relatório dentro da empresa. Para publicar entre empresas, o administrador do tenant é o usuário ativo com papel de proprietário em todas as empresas desse tenant. Verificar o conjunto completo na publicação e na leitura. A definição é executada no contexto e com os direitos do leitor. Complementa [relatórios](20-reporting.md) e mantém versões particulares por padrão. O [teste entre empresas](../../backend/tests/Decisao.Tests/ReportSharingTests.cs) cobre revogação, outro tenant e perda de autoridade ao cadastrar nova empresa.

- D22 (19/12/2026). Na [assinatura anual](07-saas.md), cobrar vagas adicionais pelos dias restantes do ciclo, incluindo a ativação e excluindo o dia da renovação. Manter o vencimento original. Só pode confirmar o proprietário ativo de todas as empresas do tenant na sessão da empresa pagadora. A regra substitui a pendência de proporcionalidade anual e amplia a capacidade disponível para a contagem de D17. A autorização usa o critério de propriedade de D21 por decisão explícita para cobrança. Os [testes](../../backend/tests/Decisao.Tests/AnnualSeatTests.cs) cobrem ano bissexto, limites, concorrência e perda de autoridade.

- D23 (20/12/2026). As [vagas adicionais anuais](07-saas.md) da D22 encerram sua vigência na renovação. O provisionamento do preço do ciclo seguinte exige nova confirmação na pagadora para contratar vagas. Preservar os acessos existentes e as reservas válidas da D17. Sem capacidade livre, bloquear operações que aumentem a ocupação. O aceite de um convite reservado transfere a vaga ao usuário.

- D24 (20/12/2026). O [reembolso integral confirmado](07-saas.md) retira as vagas da contratação correspondente. Preservar acessos e reservas válidas e bloquear nova ocupação sem saldo, como na D23. Registrar o estorno separadamente, sem apagar a fatura nem o pagamento.

- D25 (20/12/2026). O [reembolso parcial](07-saas.md) gera crédito financeiro e preserva as vagas. Registrar somente o acréscimo sobre o maior total reembolsado já confirmado para o pagamento. Quando o acumulado atingir o valor integral da fatura, aplicar a D24 uma única vez.

- D26 (20/12/2026). Quando o [aviso de reembolso](07-saas.md) chegar antes da baixa, registrar a pendência para revisão sem afetar vagas ou gerar crédito. Ao confirmar o pagamento correspondente, reprocessar o maior acumulado confirmado na mesma transação da baixa, conforme D24 e D25.

- D27 (20/12/2026). O proprietário ativo da empresa pagadora pode consultar as [pendências de reembolso](07-saas.md) dessa empresa, mesmo sem ser proprietário das demais. Somente o administrador da plataforma pode encerrar um aviso incompatível com uma baixa existente, com justificativa obrigatória e auditoria. O encerramento preserva pagamentos, créditos e vagas. A D26 continua vigente enquanto faltar a baixa.

- D28 (20/12/2026). Manter [contas administrativas próprias](06-identity.md) na nova API. Exigir senha e segundo fator TOTP por aplicativo, inclusive no primeiro acesso. Contas, credenciais e sessões são independentes das empresas. O operador criado para a D27 é administrador da plataforma. A propriedade de empresas não concede essa autoridade.

- D29 (20/12/2026). A [recuperação do segundo fator administrativo](06-identity.md) exige senha e um código descartável. Sem códigos, somente outro administrador autenticado pode redefinir o fator, com justificativa obrigatória e auditoria. Revogar as sessões existentes e exigir a confirmação de um novo autenticador. Manter a senha e invalidar códigos anteriores após a troca.

- D53 (22/12/2026). O [Core](../../core/README.md) volta à raiz para validação em .NET 11 Native AOT. O console JIT do Core mantém o modelo EF Core e cria um banco PostgreSQL 18 separado. A API usa credenciais de execução. A D37 continua valendo para produção e para os demais arquivos históricos. A promoção do código não troca hosts nem migra dados existentes.

- D52 (22/12/2026). A API ativa usa Minimal APIs em todas as rotas. Esta decisão substitui apenas a escolha de FastEndpoints da D01. A última rota que exigia essa dependência era `GET /health/live`. Os [testes de saúde](../../backend/tests/Decisao.Tests/IdentityTests.cs) verificam que a rota continua anônima e independente do banco, enquanto `GET /health/ready` exige acesso ao PostgreSQL. Os contratos de `/v1` permanecem iguais.

- D51 (21/12/2026). Ampliamos D49 e D50 para [NFC-e SP em homologação](17-fiscal.md#parcelamento-na-nfc-e-sp). O caixa com perfil fiscal preparado conserva a entrada e representa o saldo revisado em um único pagamento a prazo, inclusive com vencimento único. As parcelas ficam no financeiro. Sem perfil, não oferecer a condição na venda fiscal. Publicar a API antes dos clientes e seguir o [roteiro de validação](26-deployment.md#homologação-da-d51).

- D50 (21/12/2026). O [mobile sem NFC-e automática](../../mobile/README.md#parcelamento-online-e-offline) também pode aplicar condições já sincronizadas sem conexão. Mudanças entre cálculo online e local exigem nova conferência. Verificar novamente o dia em São Paulo, a forma, os percentuais e os valores dentro da transação que grava o pedido, o estoque e a fila. Uma tentativa online de resultado incerto permanece online e usa a mesma chave. A D50 amplia a D48 sem alterar os fluxos de assinatura ou contingência fiscal. Consulte a [homologação](26-deployment.md#homologação-da-d50).

- D49 (21/12/2026). O [PDV desktop](../12-desktop.md#condição-de-pagamento-no-pdv) usa condições ativas do espelho local para a parte a prazo em vendas sem NFC-e automática. Preservar na fila a chave, a emissão e todas as parcelas conferidas. Recusar a gravação se mudar o dia em São Paulo e encaminhar divergências na sincronização para revisão. O lançamento local não autoriza recalcular o acordo com um cadastro posterior. Consulte a [homologação](26-deployment.md#homologação-da-d49).

- D48 (21/12/2026). Estendemos a D47 para uma única parte em crediário ou boleto combinada com outros meios. O cronograma usa os percentuais originais sobre o valor dessa parte, sem incluir entrada ou troco. API, web e mobile conferem o mesmo rateio em centavos. O aplicativo exige conexão e emissão automática de NFC-e desativada para esse fluxo. Preservamos as filas existentes e o fluxo fiscal. Consulte [vendas](12-sales.md#parcelamento-por-condição) e [homologação](26-deployment.md#homologação-da-d48).

- D47 (21/12/2026). A [forma de pagamento da baixa](13-finance.md#forma-de-pagamento-da-baixa) é opcional e identifica o meio efetivo da operação. Preservar nome e identificador no movimento e no estorno. A [condição comercial](12-sales.md#parcelamento-por-condição) da D46 pode gerar parcelas somente após escolha explícita no fechamento em crediário ou boleto integral. Guardar a proposta calculada no pedido e conferir cada data e valor no servidor. A impressão distingue proposta de parcelamento confirmado. Ver [implantação e aceite](26-deployment.md#implantação-da-d47).

- D46 (21/12/2026). A [baixa em lote na web](13-finance.md#baixa-em-lote-na-web) usa os saldos integrais selecionados e exige conferência explícita antes de gravar. A D44 continua aplicável a ajustes individuais. A [condição de pagamento e a entrega](12-sales.md#condições-comerciais-do-pedido) voltam ao editor com persistência própria, substituindo essa parte da D44. A condição registra o acordo comercial sem gerar parcelas automaticamente. A previsão é uma data civil, independente da validade do orçamento. Ver [implantação e aceite](26-deployment.md#implantação-da-d46).

- D45 (21/12/2026). Na [reedição de pedidos](12-sales.md#reedição-de-pedidos), conservar a seleção de estoque e os valores da linha para evitar troca de embalagem ou perda de desconto. A baixa usa conta do mesmo estabelecimento do título, inclusive quando ambos são da empresa sem loja. No [lote de baixas](13-finance.md#baixas-em-lote-e-estornos), conferir o saldo por parcela antes de efetivar o conjunto. O extrato identifica originais já estornados mesmo quando o estorno está fora do intervalo. Ver [homologação](26-deployment.md#homologação-de-reedição-e-estorno).

- D44 (21/12/2026). Na [baixa individual](13-finance.md#baixa-individual), usar a data escolhida, uma chave por confirmação e o saldo observado. Uma repetição reconhecida tem precedência sobre a conferência do saldo. Isso evita duplicar uma baixa parcial após perda da resposta. Removemos da edição a forma de pagamento da baixa, a condição de pagamento e a previsão de entrega do [pedido](12-sales.md#entrada-de-pedidos), pois a API não as grava. Seguir o [roteiro de baixa](26-deployment.md#homologação-de-baixas).

- D43 (21/12/2026). A web confirma a [devolução em dinheiro](12-sales.md#devolução-em-dinheiro) pelo valor líquido e pelo total já devolvido. A API verifica os dois valores após reconhecer repetições, evitando que uma venda alterada gere uma saída diferente da autorizada. Os campos são opcionais para preservar a identidade das operações já criadas. A consulta de [movimentos por turno](13-finance.md#movimentos-por-turno) valida acesso ao caixa e filtra antes de paginar. Web e mobile compartilham o contrato de pagamentos verificado na CI. Seguir o [roteiro de homologação](26-deployment.md#homologação-de-devoluções).
- D42 (21/12/2026). Para contas do ERP com MFA, só concluir o [aceite de convite](06-identity.md#cadastro-convites-e-segundo-fator) depois de validar o segundo fator e a versão atual do convite. Até lá o convite segue pendente e a reserva segue a regra comercial vigente. Reenvio e revogação invalidam o aceite em curso. O desafio é opaco para web e mobile. O cadastro web usa preenchimento manual enquanto não houver consultas públicas de CNPJ e CEP na API ativa. O [roteiro de homologação](26-deployment.md#homologação-de-cadastro-convite-e-mfa) cobre a rotação dos códigos, a troca de sessão e a fila SMTP.
- D41 (21/12/2026). A [sessão do ERP](06-identity.md#lojas-da-sessão) inclui os IDs das lojas autorizadas na empresa selecionada já na emissão e na renovação. Isso elimina a janela em que os clientes reutilizavam lojas de outro vínculo até chegar a resposta de /auth/me. Lista vazia ou ausente não concede acesso. Preferências de loja passam a ser individuais por usuário e empresa. O servidor continua aplicando o escopo em cada operação. [Roteiro de atualização](26-deployment.md#atualização-dos-clientes-de-loja) e [aceite](27-remaining-plan.md#contratos-de-autenticação).
- D40 (21/12/2026). [Sessões e caixa](27-remaining-plan.md#contratos-de-sessão-e-caixa) usam tipos explícitos conferidos nos dois clientes. O aviso do caixa aberto considera o último total informado pelos aparelhos ativos do próprio operador na empresa. O registro do aparelho não identifica loja nem caixa. A pendência orienta a sincronização e não altera saldos ou bloqueia a decisão de fechar. Vendas novas de um turno encerrado exigem revisão conforme [T06](24-acceptance.md). Preservar o reenvio da operação confirmada.
- D39 (21/12/2026). O [ensaio T14](26-deployment.md#ensaio-de-recuperação-isolada) passa a usar dois clusters PostgreSQL 18 com volumes, logins e senhas provisionados de forma independente. O destino preserva a chave de assinatura, os arquivos de proteção e as permissões do dump. Exigir sessão válida e conclusão do segundo fator com a origem desligada. A medição sintética local não aprova o RPO nem o RTO do piloto.
- D38 (21/12/2026). Para evitar troca implícita de ambiente após D37, [uma imagem](../../backend/Dockerfile) serve à API, migrations e workers. O [Compose](26-deployment.md) usa banco PostgreSQL 18 dedicado, logins separados, chaves persistentes, API em loopback e TLS no proxy. SMTP e faturamento exigem ativação explícita. Publicação manual no GHCR pela main após CI, corte dos clientes separado e admin selecionado por VITE_PLATFORM_NEXT. Testar banco vazio, repetição de migrations, sessões, permissões, proxies e restauração sintética. O [plano restante](27-remaining-plan.md) condiciona o piloto a recuperação e conciliação.
- D37 (21/12/2026). Por decisão do produto, o projeto migrado de `backend-next/` passa a ocupar [backend/](../../backend/README.md), única API ativa. O [arquivo histórico](../../archive/README.md) preserva Go, ASP.NET anterior, Core experimental e DFe, sem workflows de build ou publicação próprios. Substitui os caminhos anteriores da D19, mantendo a dispensa de compatibilidade. O CI testa o backend com PostgreSQL 18 e os contratos dos clientes. A mudança de diretórios não troca hosts nem reutiliza bancos anteriores.
- D36 (21/12/2026). Para recuperar uma [importação de NF-e](11-purchasing.md) após perda de resposta, a revisão na web gera um UUIDv7 estável. Um reenvio com o mesmo conteúdo e operador, dentro do escopo autorizado, retorna o recebimento atual. Alterações na operação geram conflito. A chave fiscal continua impedindo outra importação ativa da mesma nota. [Teste da API](../../backend/tests/Decisao.Tests/PurchasingTests.cs) e [teste do cliente](../../frontend/src/api/purchases.test.ts).
- D35 (21/12/2026). Na homologação isolada, a [conciliação periódica](07-saas.md) de avisos anteriores à baixa é opcional e limitada à pagadora configurada. Reutilizar os critérios de validação do receptor, sem inferir aprovação de um reembolso e sem resolver divergências administrativas. Preserva D26 e D27. [Testes com provedor simulado](../../backend/tests/Decisao.Tests/PaymentNotificationTests.cs).
- D34 (20/12/2026). A mensalidade vence no início do ciclo pago. A assinatura tem sete dias de carência e depois permanece somente para leitura até a confirmação da baixa. Preservar os dados e as operações offline. [Desktop](../12-desktop.md) e [mobile](../13-mobile-offline.md) mantêm a fila pendente ao receber HTTP 423 com `billing_read_only`. A entrada em operação do bloqueio depende de clientes com esse tratamento.
- D33 (20/12/2026). Até o fim exclusivo do acesso previsto pela D32, a pagadora pode [desfazer o cancelamento](07-saas.md) sem alterar preço, avaliação, aniversário ou faturas. Encerrado o acesso, exige nova confirmação pelo preço vigente e mantém o histórico. [Testes de repetição e recontratação](../../backend/tests/Decisao.Tests/MonthlyTests.cs).
- D32 (20/12/2026). O [cancelamento mensal](07-saas.md) interrompe a renovação ao fim do ciclo em curso. Se a avaliação continua ativa, cancela a contratação antes da primeira fatura e preserva todos os dias gratuitos. Complementa D31 sem alterar faturas nem pagamentos anteriores. [Testes](../../backend/tests/Decisao.Tests/MonthlyTests.cs).
- D31 (20/12/2026). Na contratação do [Empresarial mensal](07-saas.md) por R$ 499,00, o primeiro ciclo pago começa no instante em que termina a avaliação ativa. Sem avaliação ativa, começa na confirmação. A contratação não consome dias gratuitos e a avaliação por si só não autoriza cobrança. [Testes de fronteira e repetição](../../backend/tests/Decisao.Tests/MonthlyTests.cs).
- D30 (20/12/2026). Novos tenants iniciam no [Essencial gratuito](07-saas.md) com dois usuários e uma loja. Somente a solicitação do proprietário inicia a avaliação do Empresarial por 14 dias. Substitui a proposta de avaliação automática no cadastro. Mantém a contagem de D17 e a preservação de acessos e reservas de D23 ao retornar ao Essencial.

## Validações em aberto

| Tema | Evidência para fechar |
|---|---|
| Código histórico | Build comparativo com os testes atuais e inspeção das diferenças |
| Numeração e transição de IDs | Ensaiar duas estações e um cliente antigo com venda pendente |
| Regras comerciais | Aprovar prioridades de preço, limites, tolerância, comissão e retenção |
| Impostos e competência | Aprovação do responsável fiscal e contábil por cenário e vigência |
| Aplicativos e fiscal | XML, impressão, assinatura A1, contingência e licenças por arquitetura |
| Capacidade e continuidade | Carga, recuperação e orçamento reais antes do piloto comercial |

## Como atualizar

Manter o ID de cada decisão. Para uma mudança incompatível, adicionar nova linha com data, motivação, decisão substituída, efeito sobre contratos e teste associado. Atualizar o capítulo e o plano de transição no mesmo conjunto de mudanças.
