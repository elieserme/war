# Plano após o arquivamento • 21/12/2026

[Plano de transição](23-migration-plan.md) · [Evidências T01 a T14](24-acceptance.md) · [Operação](26-deployment.md)

A API ativa em backend é o destino de produção. Arquivar código e preparar imagens não transfere dados, filas, contratos nem domínios. A aprovação de cada etapa exige registrar SHA, ambiente, comandos, resultado observado e responsável na matriz. Um teste simulado não encerra o aceite de loja.

## P0 • Antes de qualquer piloto com dados reais

1. **Infraestrutura e recuperação, T01, T02 e T14.** Publicar e executar a imagem candidata na arquitetura do servidor. Testar instalação limpa, atualização da versão anterior, rotação dos três logins e isolamento RLS sob carga. Proteger chaves e anexos em armazenamento externo, automatizar backup físico e WAL e restaurar em outro host. O [ensaio da CI](26-deployment.md#ensaio-de-recuperação-isolada) cobre dois clusters no mesmo host com empresa sintética, sessão e MFA. Faltam o segundo host, a recuperação completa com WAL, anexos e a medição em escala real. Medir RPO de até 5 minutos e RTO de até 60 minutos incluindo chaves, anexos e filas. Monitorar prontidão, disco, falhas de worker e latência p95 e p99.
2. **Contratos e identidades, T02 e T10.** Inventariar rotas usadas por web, admin, desktop e mobile, substituir tipos congelados do Go por contratos gerados ou mantidos a partir da nova API e validar erros, dinheiro, datas e paginação. Completar as telas administrativas que ainda dependam do serviço antigo. Validar MFA, recuperação, revogação e SMTP de homologação. Exigir os binários candidatos funcionando sem chamadas ao legado.
3. **Dados e dispositivos, T05, T06 e T10.** Criar importação repetível para banco separado, com mapa de IDs por tenant, empresa, loja e dispositivo. Inventariar snapshots, comprovantes, certificados, documentos e operações não enviadas. Ensaiar duas cargas e uma retomada interrompida. Comparar quantidades, saldos por depósito, caixa, títulos e protocolos. Exigir zero divergência sem explicação e nenhuma operação duplicada ou descartada.

### Contratos de autenticação

A [D41](06-identity.md#lojas-da-sessão) substitui os tipos de usuário, empresa, vínculo, tokens, perfil e desafio de MFA na [web](../../frontend/src/api/identity.ts) e no [mobile](../../mobile/src/api/identity.ts). A CI compara as duas definições. A resposta do ERP é testada em [IdentityTests](../../backend/tests/Decisao.Tests/IdentityTests.cs), [convites](../../backend/tests/Decisao.Tests/AdministrationTests.cs) e [clientes reais contra a API de teste](../../backend/tests/Decisao.Tests/ClientContracts.cs).

Para T02 e T10, use dois operadores na mesma empresa, um restrito a uma loja e outro com duas. Teste o login com e sem segundo fator, a seleção de outra empresa e a renovação. Remova o acesso à loja selecionada, reconecte e verifique que ela não reaparece ao reiniciar sem rede. No desktop, [SessionTests](../../desktop/tests/Decisao.Desktop.Tests/SessionTests.cs) cobre essa retomada com servidor simulado. Ainda falta o aceite em aparelhos reais.

A [D42](06-identity.md#cadastro-convites-e-segundo-fator) cobre o cadastro web, o gerenciamento de convites e MFA do ERP e o aceite em web e mobile. [Testes do cadastro](../../frontend/src/auth/pages/signup-page.test.ts) conferem os cinco regimes. Continuam pendentes a [homologação SMTP e em aparelhos](26-deployment.md#homologação-de-cadastro-convite-e-mfa), a avaliação de um provedor de consulta cadastral e a revisão das chamadas de consulta em outros formulários. A D43 cobre o contrato de pagamentos, a [devolução web em dinheiro](12-sales.md#devolução-em-dinheiro) e a consulta por turno. Em seguida, revisar os demais campos de pedidos e as baixas financeiras nos consumidores. Validar devoluções em aparelhos e caixas reais, definir o fracionamento de lotes e os canais de reembolso eletrônico e homologar o fluxo fiscal antes de ampliar o escopo. A API ativa não oferece as rotas sociais do legado. Manter os provedores sociais desabilitados no corte até implementar e homologar o fluxo completo.

### Contratos de sessão e caixa

D40 inicia a substituição dos tipos congelados. A [web](../../frontend/src/api/sessions.ts) e o [mobile](../../mobile/src/api/sessions.ts) mantêm os mesmos tipos em pacotes independentes. A CI compara os arquivos e executa [testes de sessão](../../backend/tests/Decisao.Tests/AdministrationTests.cs), [caixa](../../backend/tests/Decisao.Tests/SalesTests.cs) e [fluxo mobile](../../backend/tests/Decisao.Tests/mobile-fiscal.mjs). Ao alterar campos, atualize os dois contratos e os testes no mesmo commit. Ainda dependem da referência antiga outros recursos em api/types.ts, módulos de negócio e a lista de rotas exportáveis da web. Priorizar as rotas pendentes listadas acima.

- GET /v1/auth/sessions informa a família da sessão, empresa, datas, indicador da sessão atual e dados opcionais de IP e agente. Simular acesso em dois aparelhos, atualizar o token de um e encerrar essa família pelo outro. Verificar que a sessão revogada perdeu acesso.
- GET /v1/cash-sessions/{id}/summary devolve methods por ID, tipo e nome da forma de pagamento, valores monetários em strings com duas casas e pendingDevices como lista. O esperado soma abertura, suprimentos e vendas em dinheiro e subtrai sangrias e devoluções. Cada aparelho informa sua própria fila na empresa. O aviso mostra apenas contagens positivas de aparelhos ativos do operador autenticado no próprio caixa aberto. Um caixa de outro operador ou já fechado recebe lista vazia.
- Antes de fechar, sincronize todos os aparelhos e atualize a tela. Uma lista vazia não garante que um aparelho desconectado enviou sua fila. Confirme contagem, devoluções e diferença. Se houver cash_session_review, mantenha a operação original na fila e confira o turno, operador e loja antes da conciliação. Não recrie a venda com outro ID. No piloto, repetir com dois operadores e aparelhos reais, testar uma devolução e anexar a conferência de saldos à matriz T06.

## P1 • Homologação por fluxo

| Frente | Trabalho restante e condição de aceite |
|---|---|
| Comercial e compras, T03 e T04 | Medir venda de 101 itens e devoluções parciais com volume de loja. Repetir a importação idempotente de NF-e após perda de rede real. Validar o tratamento de fornecedor e produto ainda sem vínculo antes de automatizar cadastros. |
| Estoque, caixa e inventário, T05 a T07 | Repetir conflitos após reinício físico do desktop e celular e conciliar caixa pelo operador. T07 permanece pendente por decisão do produto. Usar duas lojas, operadores distintos, coletor e SMTP de homologação. Comparar séries, lotes, validade e avisos. |
| Financeiro e serviços, T08 e T09 | Completar plano de contas configurável. Obter aceite contábil para venda tardia com data original e ajuste autorizado em período aberto. Repetir anexo, atribuição e aplicação de peça com desconexão real. Conferir comissões, garantias e estornos. |
| Fiscal, T11 | Homologar cada modelo, UF e regime efetivamente utilizados com credenciais dedicadas. Provar autorização, consulta após timeout, cancelamento, contingência e recuperação do XML. Bloquear emissão real onde faltar evidência. |
| Relatórios, T12 | Completar o construtor e validar versões, revogação, custos e escopo de loja com sessões reais. Confirmar períodos relativos em America/Sao_Paulo e compartilhamento entre empresas apenas por administrador do tenant. |
| SaaS, T13 | Homologar provedor externo, notificações, baixa, reembolso fora de ordem e revisão de divergência. Exercitar avaliação, cancelamento, recontratação, inadimplência, renovação de vagas e reservas concorrentes por e-mail. Conciliar faturas e capacidade na pagadora antes de ativar cobranças. |

## P2 • Corte controlado

- Escolher uma empresa piloto após P0 e os aceites P1 pertinentes. Registrar responsáveis por dados, fiscal, suporte e retorno. Congelar alterações, drenar filas, capturar delta final e conferir totais antes de direcionar clientes.
- Validar a primeira venda online e offline, sincronização, estoque, caixa, emissão aplicável e fechamento. Interromper expansão em caso de acesso entre tenants, duplicação, perda de fila, inconsistência financeira ou falha de recuperação.
- Antes da primeira escrita, desfazer o direcionamento se necessário. Depois de gravar, isolar o destino, preservar evidências e reconciliar novos fatos conforme o plano de reversão. Expandir por lotes apenas após fechamento conciliado e aprovação dos responsáveis. Manter os artefatos históricos somente para consulta e retenção.
