# Assinaturas e operação do SaaS

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](08-catalog.md)

A [cobrança atual](../10-plataforma-e-cobranca.md) usa assinatura por empresa. A nova assinatura pertence ao tenant e referencia uma versão imutável do plano. Registrar separadamente empresa pagadora e dados utilizados em cada fatura.

## Modelo comercial

| Registro | Responsabilidade |
|---|---|
| `plan_version`, `plan_feature`, `plan_limit` | Preço, periodicidade mensal/anual, módulos e franquias |
| `subscription`, `subscription_history`, `subscription_addon` | Vigência, alterações e recursos adicionais |
| `usage`, `invoice`, `invoice_item` | Consumo e memória de cálculo por ciclo |
| `payment`, `webhook_event` | Conciliação com Mercado Pago e repetição segura de eventos |
| `partner`, `partner_commission`, `coupon` | Indicações, comissões e descontos versionados |

Upgrade imediato, downgrade programado para o próximo ciclo se o uso couber. A mensalidade do decisao.net pertence ao financeiro da plataforma.

### Cadastro e avaliação opcional

Pela D30, o cadastro cria a assinatura Essencial na mesma transação da empresa inicial. O proprietário ocupa a primeira das duas vagas e a Matriz ocupa a única loja. O plano é gratuito. A versão inicial é fixa e não altera contratos anteriores. A [tela de assinatura](../../frontend/src/pages/settings/business-trial.tsx) permite ao proprietário ativo solicitar a avaliação para o tenant. Abrir a página não inicia o período.

A avaliação libera dez usuários e lojas ilimitadas durante 14 dias consecutivos a contar da confirmação, sem gerar fatura. A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221005426_EssentialBusinessTrial.cs) cria `saas.business_trial` com chave primária e referência à assinatura por tenant. O registro imutável identifica o solicitante e os limites do intervalo, com início incluso e término exclusivo. A política força RLS por tenant e confere o ator na inclusão. A ativação é auditada, sem espelho offline. Chamadas repetidas ou concorrentes retornam o mesmo intervalo. Há uma avaliação por tenant.

Na expiração, sem contratação, os limites do Essencial voltam a valer sem depender de um job. Usuários, reservas válidas, lojas existentes e respectivos dados são preservados. Bloquear somente aumentos de uso que excedam os limites. O [teste de integração](../../archive/backend-ef/tests/Decisao.Tests/BusinessTrialTests.cs) cobre o cadastro, a autorização, a última vaga, pedidos simultâneos, expiração e preservação de acessos.

### Empresarial mensal

A D31 preserva até o último instante dos 14 dias gratuitos. Sem avaliação ativa, a contratação inicia imediatamente o primeiro ciclo. O fluxo adota a autoridade financeira da D22 e identifica a empresa em sessão como pagadora na revisão. O pedido fixa o preço mensal de R$ 499,00 e o fim da avaliação exibido. Se o prazo mudar antes da confirmação, a API exige nova revisão. Reenviar a mesma operação devolve o comprovante original. Outra contratação recebe conflito.

A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221010845_MonthlyBusinessPlan.cs) cria `saas.monthly_contract`, com chave por tenant, vínculo à assinatura e chave alternativa com a pagadora. RLS força leitura por tenant e inclusão pela pagadora com verificação do solicitante. Em `saas.monthly_period`, a chave por tenant e número do ciclo impede duplicação. A referência composta ao contrato fixa a pagadora e o índice único vincula uma fatura por período. RLS restringe os períodos à empresa do tenant. Ambos são imutáveis para a aplicação, auditados e sem réplica offline.

O [processador](../../archive/backend-ef/src/Decisao.Api/Billing/MonthlyBilling.cs) usa o aniversário mensal em São Paulo, limitado ao último dia quando necessário, sempre a partir da data original. A primeira fatura imediata participa da transação da contratação. Nos demais casos o comando periódico registra os ciclos iniciados, sem antecipar cobrança. O acesso ao Empresarial independe do horário de execução do comando. A integração externa e a política de atraso ainda exigem validação antes da operação comercial.

### Execução do faturamento

O [serviço periódico](../../archive/backend-ef/src/Decisao.Api/Billing/MonthlyWorker.cs) é um modo explícito do executável, separado da API web. A primeira rodada ocorre na partida e as demais começam um minuto após a anterior terminar. Cada pagadora usa sua própria transação. Falhas de persistência são contadas sem registrar dados financeiros, credenciais ou identificadores pessoais. A próxima rodada busca novamente apenas as pendências. O operador também pode usar a execução avulsa com agendador externo. A escolha de um minuto reduz o atraso entre o início do ciclo e a emissão local sem mudar o vencimento.

### Cancelamento do Empresarial mensal

Pela D32, a pagadora confirma o encerramento na mesma condição de autoridade da contratação. Durante a avaliação, o acesso gratuito termina no instante previsto e a primeira fatura não nasce. No ciclo pago, o limite exclusivo é o aniversário seguinte. O faturamento atrasado recupera os ciclos iniciados antes desse limite e não renova depois dele. A aplicação volta aos limites do Essencial sem apagar usuários, reservas válidas, lojas ou histórico. Cancelar não estorna faturas. A D33 permite desfazer o cancelamento ou contratar novamente conforme a data.

A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221014547_CancelMonthlyPlan.cs) cria `saas.monthly_cancellation` com chave por tenant, índice único e referência ao contrato por tenant e pagadora. RLS forçado restringe leitura ao tenant e inclusão à pagadora, com verificação de ator e propriedade de todas as empresas. O registro auditado é imutável para a aplicação e não integra a sincronização offline. O bloqueio da assinatura serializa o cancelamento com o faturamento. Os limites de lojas e vagas são calculados no instante da escrita.

### Retomada e recontratação

Antes do fim exclusivo do acesso, a D33 permite ao proprietário ativo em todas as empresas desfazer o cancelamento na pagadora. Nenhum título é gerado nessa ação. O preço e a data original de início continuam valendo, inclusive quando o início ainda é futuro. Cada cancelamento tem uma revisão própria, iniciada em zero. Repetir uma retomada de revisão anterior não remove um cancelamento posterior.

A partir do término, a consulta oferece o preço vigente. A nova confirmação identifica a contratação anterior e usa outro identificador de operação. O novo ciclo começa na confirmação sem reiniciar a avaliação. Um pedido antigo não pode abrir outro ciclo. O faturamento apura períodos de cada contratação separadamente, inclusive quando ainda há faturas anteriores por emitir.

A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221020143_ResumeMonthlyPlan.cs) preserva as linhas anteriores vinculando períodos e cancelamentos à operação original. A chave do contrato passa a ser tenant e operação, com índice único por tenant e instante de confirmação. Períodos acrescentam número do ciclo e cancelamentos acrescentam revisão à chave do contrato. Referências compostas incluem a pagadora. A tabela imutável `saas.monthly_restore` usa a mesma chave do cancelamento e índice único incluindo empresa. RLS forçado restringe leitura ao tenant e inclusão à pagadora com verificação de ator e propriedade de todas as empresas. Cada retomada gera auditoria, sem cópia offline. A reversão da migration recusa perda de histórico.

### Vencimento, carência e regularização

A D34 usa o instante de início de cada ciclo mensal como vencimento. São sete dias corridos (168 horas) de carência. A partir desse limite, inclusive, a assinatura fica somente para leitura. O relógio do banco define a transição. A tela mostra os horários em São Paulo. A [função da migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221023116_MonthlyOutstandingBalance.cs) retorna apenas a data da fatura mensal emitida mais antiga sem baixa no tenant atual. Uma emissão atrasada conserva o vencimento original. O serviço não bloqueia por ciclos ainda sem fatura, portanto monitorar a execução do faturamento.

O [controle da API](../../archive/backend-ef/src/Decisao.Api/Auth/BillingAccess.cs) alcança todas as empresas, inclusive se o plano já voltou ao Essencial. Não altera o histórico nem antecipa o cancelamento. A baixa confirmada libera a próxima escrita se nenhuma outra fatura tiver ultrapassado a carência. Um reembolso é um evento separado e não apaga a baixa. Vagas anuais avulsas não participam deste cálculo.

Continuam disponíveis consultas, simulações e exportações sem alteração comercial, segurança e troca de sessão, registro técnico do dispositivo e cancelamento da renovação. As notificações verificadas do provedor continuam aptas a registrar baixa. A aceitação de convite verifica a assinatura do destino. As demais escritas do cliente recebem HTTP 423 com `billing_read_only`. As filas preservam a ordem e os IDs até nova tentativa. A [suíte](../../archive/backend-ef/tests/Decisao.Tests/BillingAccessTests.cs) cobre a fronteira de sete dias, duas faturas, empresas da mesma assinatura, isolamento entre tenants e liberação após baixa.

### Consumo da assinatura

O proprietário consulta o total do tenant. A contagem de vagas usa as mesmas chaves de identidade da D17. Um convite pendente para um usuário já contabilizado não aumenta a ocupação e o aceite de uma reserva transfere uma vaga para a contagem de ativos. O [agregado de lojas](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221010217_TenantStoreUsage.cs) usa o contexto do tenant sem aceitar identificador externo. A tela mostra quando a ocupação excede o plano e preserva os totais reais, mesmo acima da franquia.

## Vagas adicionais no plano anual

Pela [D22](DECISIONS.md), a contratação exige propriedade ativa em todas as empresas do tenant e uma sessão na empresa pagadora. A [tela de assinatura](../../frontend/src/pages/settings/annual-seats.tsx) apresenta a simulação antes da confirmação. A data de ativação é o dia da confirmação no horário de São Paulo. O dia da renovação pertence ao ciclo seguinte.

O [cálculo](../../archive/backend-ef/src/Decisao.Domain/AnnualSeatCharge.cs) multiplica o preço anual unitário pela quantidade e pelos dias restantes, divide pelos dias reais do ciclo e arredonda uma vez para centavos, com meio centavo para cima. Um ciclo de 01/01/2024 a 01/01/2025 tem 366 dias. Duas vagas de R$ 366,00 anuais ativadas em 29/02/2024 custam R$ 614,00 pelos 307 dias restantes. O vencimento continua em 01/01/2025. Se o total arredondado for zero, registra-se a ativação sem fatura de valor zero.

O ciclo e seu preço são provisionados pela plataforma. A tabela `saas.annual_seat_cycle` tem chave de tenant e início, referência à assinatura e à pagadora e restrição de exclusão para impedir ciclos simultâneos. `saas.seat_addon` tem chave de tenant e operação, referência ao ciclo e índice único para a fatura quando houver. O índice de vigência atende à soma de vagas. Ambas usam RLS forçado por tenant e pagadora, sem atualização ou exclusão pelo papel da API. As outras empresas consultam somente a quantidade adicional agregada. A capacidade se soma ao limite contratado enquanto o adicional estiver vigente e não altera o limite base.

Ativação, fatura local e auditoria usam a mesma transação e o mesmo bloqueio dos convites. O mesmo ID de operação e os mesmos dados devolvem a contratação original. Uma simulação vencida não autoriza novo valor. A tela reutiliza o ID ao repetir uma confirmação sem resposta na mesma aba, inclusive após recarregar a página, sem reenviar automaticamente. São registros da plataforma, sem espelho offline. A cobrança externa e a renovação automática de vagas não são executadas por esse fluxo.

O [histórico de vagas e faturas](../../frontend/src/pages/settings/annual-seat-history.tsx) exige a mesma autoridade da contratação na empresa pagadora, inclusive para ciclos encerrados. A consulta mostra o preço do ciclo, os dias proporcionais, o valor registrado na fatura e a data da aprovação em horário de São Paulo. Cada contratação aparece como paga, parcialmente ou integralmente reembolsada, em aberto ou sem cobrança quando o total arredondou para zero.

### Virada do ciclo anual

Pela D23, provisionar o próximo ciclo e seu preço não cria vagas nem faturas. O proprietário ativo de todas as empresas confirma uma nova contratação na pagadora pelo preço vigente e pelos dias restantes. Enquanto a ocupação for igual ou superior à capacidade, o sistema preserva os acessos ativos e recusa convites e reativações que consumam outra vaga. Um convite válido já reservado pode ser aceito. A [migration de transferência da reserva](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220115510_PreserveInvitationSeat.cs) adia a liberação da vaga aceita até o fim da transação, independentemente da ordem em que o EF grave o vínculo e o aceite.

## Notificações de pagamentos em homologação

O [receptor](../../archive/backend-ef/src/Decisao.Api/Billing/PaymentNotification.cs) fica desativado por padrão. Só deve ser habilitado em uma instância isolada de homologação com banco e conta de testes exclusivos. A aplicação recusa essa configuração em Production. O [teste automatizado](../../archive/backend-ef/tests/Decisao.Tests/PaymentNotificationTests.cs) intercepta a chamada HTTP ao provedor e usa PostgreSQL descartável. Nenhum pagamento real foi consultado.

Na configuração protegida da instância, usar `Billing__MercadoPago__SandboxEnabled` como chave de ativação. Sob o mesmo prefixo `Billing__MercadoPago__`, configurar `WebhookSecret`, `AccessToken`, `CollectorId` e `ActorId` (UUID do ator técnico de auditoria). Nunca copiar chaves para o repositório. Direcionar o tópico de pagamentos ao POST `/v1/billing/mercado-pago/notifications`, com `type=payment` e `data.id` numérico na consulta.

O receptor valida a [assinatura do Mercado Pago](https://www.mercadopago.com.br/developers/pt/docs/checkout-bricks/additional-content/your-integrations/notifications/webhooks) com uma tolerância local de cinco minutos. Consulta o pagamento no [serviço do provedor](https://www.mercadopago.com.br/developers/pt/docs/automatic-payments-orders/configure-notifications/profiles) antes da transação local. Usa o ID de requisição assinado e o ID do pagamento para conciliação. Ignora valores e escopo declarados no corpo. A baixa inicial exige pagamento aprovado de teste em BRL para o recebedor configurado, sem reembolso e no valor integral da fatura.

A convenção local de `external_reference` é `dn1:<tenant>:<empresa pagadora>:<fatura>`, com três UUIDs sem hífens. O teste cria uma fatura sintética. A emissão da cobrança com essa referência, homologação externa, caixa de entrada persistente, publicação do novo painel, reprocessamento e ciclo de assinatura ainda estão pendentes. O receptor confirma os demais estados além de `approved` e `refunded` sem alterar a baixa. Indisponibilidade do provedor retorna 503.

### Reembolso parcial e acumulado

Pela D25, a consulta de homologação com estado `approved` e `transaction_amount_refunded` positivo inferior ao valor pago registra um crédito pelo acréscimo confirmado. O serviço exige a baixa original e serializa a gravação por tenant. Totais iguais ou menores não alteram o crédito. A [migration de créditos](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220125307_RefundCredits.cs) mantém lançamentos imutáveis por pagamento na pagadora. A fatura original e a quantidade de vagas permanecem intactas até o reembolso integral.

Em uma fatura de R$ 49,90, acumulados de R$ 10,25 e R$ 20,00 geram créditos de R$ 10,25 e R$ 9,75. Um aviso atrasado de R$ 5,00 não gera lançamento. A confirmação integral de R$ 49,90 registra os R$ 29,90 restantes e retira as vagas na mesma transação. O registro integral da D24 marca a retirada e não deve ser somado aos créditos. Estornos integrais anteriores à D25 continuam visíveis pelo valor original.

### Reembolso integral

Pela D24, quando a consulta de homologação retornar `refunded` e o total reembolsado coincidir com o valor integral, registrar um estorno por pagamento aprovado na mesma pagadora e fatura. A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220121646_FullPaymentRefund.cs) exclui as vagas correspondentes do saldo do tenant a partir do registro local em São Paulo. O histórico preserva a fatura, o pagamento e a data do estorno. A D23 continua valendo para acessos e reservas. Repetições e aprovações atrasadas não devolvem as vagas.

Valor parcial com status `refunded` retorna 422. Não há reembolso iniciado pela API. O teste usa provedor simulado.

### Reembolso antes da baixa

Pela D26, a notificação verificada de uma fatura existente sem baixa retorna 202 após registrar o [aviso auditado](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220130837_RefundNotices.cs) na pagadora. Validar o valor original da fatura e a identidade de tenant e empresa antes de aceitar. Um acumulado igual ou menor não cria outro aviso. O histórico exibe o maior valor pendente para revisão, sem alterar o crédito nem a capacidade.

Ao confirmar a baixa da mesma fatura e do mesmo pagamento, o serviço aplica o maior acumulado pendente em uma única transação com a baixa. O vínculo ao pagamento resolve a pendência e preserva os avisos. Uma baixa com outro identificador mantém o aviso em revisão. Fatura inexistente, valor original divergente ou pagamento já associado a outra fatura na pagadora retornam 409. A confirmação pode chegar pelo receptor ou pela consulta de homologação da D35.

### Consulta periódica de avisos anteriores à baixa

O [processo de conciliação](../../archive/backend-ef/src/Decisao.Api/Billing/RefundReconciliation.cs) fica desligado por padrão. Na mesma instância isolada do receptor de homologação, habilitar `Billing__MercadoPago__Reconciliation__Enabled` e definir os UUIDs de `TenantId` e `CompanyId` sob o prefixo `Billing__MercadoPago__Reconciliation__`. Esses identificadores correspondem à pagadora. Usar uma única instância com essa tarefa por pagadora para evitar consultas redundantes.

Após cinco minutos, consultar até 25 pares distintos de fatura e pagamento por rodada, com intervalo de cinco minutos entre o término de uma rodada e a próxima. A seleção ocorre sob RLS da pagadora e exclui faturas com baixa e avisos encerrados. A transação de leitura termina antes da consulta HTTP. O relatório operacional conta consultas, confirmações e indisponibilidades sem revelar dados de pagamento.

A referência devolvida deve coincidir com tenant, pagadora e fatura selecionados. A baixa exige a mesma aprovação integral sem reembolso exigida pelo receptor. Se a resposta indicar apenas reembolso, aprovação com valor já devolvido, dados incompatíveis ou indisponibilidade, a pendência permanece. Uma confirmação válida reaplica o maior acumulado já registrado na mesma transação da baixa. O reenvio posterior do webhook não repete o crédito. A consulta não descobre pagamentos sem aviso anterior nem substitui a revisão de divergências.

### Revisão da divergência

A D27 permite ao proprietário da pagadora consultar em [Assinatura](../../frontend/src/pages/settings/refund-reviews.tsx) o identificador da fatura, maior acumulado pendente e data do último aviso nessa empresa. O histórico completo e a contratação continuam sujeitos à D22. A consulta da empresa omite identificadores externos e justificativas internas.

O [administrador da plataforma](../../archive/backend-ef/src/Decisao.Api/Billing/PlatformRefunds.cs) compara os identificadores do aviso e da baixa. Quando divergem, pode encerrar o aviso pelo acumulado vigente. A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220135057_RefundDismissals.cs) preserva a justificativa e a identidade do administrador em registro imutável vinculado ao aviso. A auditoria registra a ação sem copiar o texto livre. O encerramento abrange os acumulados menores do mesmo pagamento e fatura. Um acumulado maior abre nova revisão. Repetir o pedido idêntico não duplica o encerramento. Sem baixa, ou com identificador correspondente, a API recusa a ação. O encerramento não movimenta créditos, pagamentos ou vagas.

## Casos de fronteira

Contar cada usuário ativo uma vez por tenant. Reservar uma vaga por e-mail normalizado enquanto houver convite pendente, até aceite, cancelamento ou expiração. Um usuário já ativo em outra empresa do tenant continua contando uma vez. A consolidação das lojas ativas segue em avaliação. Documentar quais estados fiscais consomem franquia e deduplicar por documento. Ao atingir limite, informar recurso, uso e plano. Recepção de pendências anteriores e regularização fiscal exigem fluxo próprio.

Separar estados de avaliação, ativo, pendente, tolerância, leitura, suspensão e cancelamento. Prazos comerciais e retenção dependem do contrato. Testar dois convites simultâneos para a última vaga e notificações repetidas do mesmo pagamento. Uma nova versão de plano preserva as condições anteriores até migração explícita.
