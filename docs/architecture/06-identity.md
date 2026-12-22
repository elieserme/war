# Identidade e permissões

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](07-saas.md)

Uma conta de usuário pertence a vários contratantes por vínculos explícitos. Separar contas administrativas da plataforma conforme o [admin existente](../05-admin-plataforma.md).

## Identidade administrativa da plataforma

Pela D28, o [serviço de autenticação](../../archive/backend-ef/src/Decisao.Api/Auth/PlatformAuth.cs) exige uma conta administrativa criada em ambiente confiável. Não há cadastro público. A primeira senha válida permite configurar o aplicativo autenticador. O primeiro código confirma o vínculo e libera a sessão. Cada desafio vale cinco minutos e cada passo TOTP só pode ser usado uma vez. Cinco falhas bloqueiam o acesso por quinze minutos. A sessão dura até oito horas com acesso de quinze minutos. A rotação invalida o acesso anterior. Reutilizar a renovação revoga a família da sessão.

A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220140051_PlatformIdentity.cs) cria tabelas globais protegidas por RLS forçado no schema `platform`. Somente o contexto transacional da identidade administrativa acessa esses registros. Não há espelho offline.

| Tabela | Chaves e política |
|---|---|
| account | UUID, e-mail normalizado e hash do desafio únicos. Inserção pelo provisionamento ou por administrador autenticado. A API consulta a conta e atualiza autenticação e bloqueio. |
| session | UUID, referência à conta, índices únicos para hashes de acesso e renovação e índice por conta e família. Consulta, inclusão e revogação. |
| audit | UUID, referência à conta e índice por conta e data. Leitura e inclusão de ações, sem senha, segredo, código ou token. |

As ações sobre faturas continuam no escopo da pagadora com o ator administrativo auditado. A [D27](07-saas.md) delimita o encerramento de pendências. O novo painel cobre login, recuperação, auditoria de acesso e revisão de reembolsos. A administração das demais funções do painel permanece pendente.

### Operadores

O [painel de operadores](../../admin/src/pages/Operators.tsx) lista contas administrativas, situação, segundo fator e último acesso. O primeiro administrador é provisionado por comando. O [serviço](../../archive/backend-ef/src/Decisao.Api/Auth/PlatformOperators.cs) permite cadastrar, bloquear e desbloquear outros administradores, seguindo o [escopo do painel](../05-admin-plataforma.md). O cadastro não oferece perfis de empresa ou parceiro.

Para mudar a situação, bloquear as linhas do responsável e da conta afetada em ordem de UUID e revalidar a sessão na mesma transação. O responsável precisa estar ativo e ser diferente do alvo. Assim, sempre resta um administrador ativo. A [auditoria](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220232953_PlatformOperatorAudit.cs) preserva os dois identificadores. O [teste concorrente](../../archive/backend-ef/tests/Decisao.Tests/PlatformOperatorTests.cs) confirma que dois operadores não conseguem se bloquear mutuamente e que uma sessão revogada não volta a funcionar após desbloqueio.

### Troca da senha administrativa

O próprio administrador autenticado confirma a senha atual e escolhe outra de 12 a 256 caracteres em [Minha conta](../../admin/src/pages/MyAccount.tsx). A transação bloqueia a conta, revalida a sessão atual, invalida desafios já emitidos e encerra as demais sessões, inclusive a renovação. O autenticador e os códigos de recuperação continuam válidos. A auditoria registra `password_changed` sem conteúdo das credenciais. Os [testes de troca de senha](../../archive/backend-ef/tests/Decisao.Tests/PlatformPasswordTests.cs) verificam as duas sessões e o desafio pendente.

### Consulta da auditoria de acesso

A [consulta administrativa](../../archive/backend-ef/src/Decisao.Api/Auth/PlatformAuditQuery.cs) exige sessão da plataforma. A [tela](../../admin/src/pages/PlatformAudit.tsx) apresenta os eventos de identidade em ordem decrescente de data e UUID. A redefinição do segundo fator identifica o administrador e a conta afetada. A criação por comando, a solicitação de desafio e as falhas de autenticação ficam sem responsável confirmado. A projeção omite credenciais, hashes, códigos, desafios e tokens. As decisões sobre faturas continuam na auditoria da pagadora.

### Recuperação administrativa

Pela D29, a primeira confirmação do autenticador e cada troca concluída geram dez códigos descartáveis exibidos uma vez. A [migration](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261220191914_PlatformRecovery.cs) mantém apenas os hashes na conta. Contas já configuradas sem códigos recebem o conjunto no próximo login por TOTP. As sessões renovadas não recebem os códigos.

Após validar a senha, o operador usa um código de recuperação para invalidar as sessões, trocar o segredo e iniciar uma nova configuração de TOTP. A transação consome o código sob bloqueio da conta. Se o operador perder o novo desafio, o próximo acesso exige outro código descartável. Só a confirmação do novo autenticador libera a sessão e substitui os códigos restantes.

Sem códigos, outro administrador autenticado confirma a identidade do solicitante e informa o e-mail da conta e a justificativa. A ação invalida desafios, sessões e códigos anteriores. A senha permanece válida e o próximo acesso exige cadastrar o autenticador. A tabela `platform.audit` registra a conta afetada, o administrador responsável, a data e a justificativa. A referência ao administrador é indexada e a restrição impede que ele seja o próprio solicitante. Ver [testes de recuperação](../../archive/backend-ef/tests/Decisao.Tests/PlatformRecoveryTests.cs).

## Cadastro, convites e segundo fator

A [D42](DECISIONS.md) abrange contas do ERP. As contas administrativas da plataforma têm endpoints próprios. O [contrato de cadastro web](../../frontend/src/api/enrollment.ts) representa a empresa e seu primeiro proprietário. A web exige aceite dos termos, valida o CNPJ e limita a razão social a 200 caracteres. O cadastro não chama serviços externos de preenchimento. A API mantém os cinco regimes aceitos e usa simples_nacional quando o regime é omitido.

1. O administrador cria um convite por empresa e e-mail. A API grava o convite e enfileira a mensagem na mesma transação. O link vale sete dias e pode ser substituído por reenvio. A prévia expõe somente nome da empresa, e-mail, existência da conta e validade.
2. Uma conta nova fornece nome e senha. Uma existente comprova identidade pela sessão correspondente ou pela senha. Com MFA ativo, a resposta intermediária contém apenas mfaRequired, challenge e challengeExpiresAt. A pessoa ainda não ganhou acesso. A reserva continua pendente até aceite, expiração ou cancelamento, com a contagem por e-mail vigente.
3. Web e mobile repassam o desafio inteiro para POST /v1/auth/mfa/verify. Não interpretar nem truncar o campo. Ele vence em cinco minutos e um novo desafio substitui o anterior. O desafio de convite usa Data Protection para proteger a referência ao hash do link. A conta armazena o hash do desafio. Nenhuma tabela nova é necessária.
4. Na confirmação, a API verifica novamente a conta, o convite, o bloqueio de faturamento, os perfis e as lojas. Depois de obter o bloqueio do diretório da empresa, confirma que o mesmo link segue pendente. O segundo fator válido, o vínculo, o aceite e a emissão da sessão são efetivados na mesma transação. Reenviar ou revogar impede o uso do desafio anterior. Erro de código não cria vínculo. Um desafio concluído não é reutilizável.
5. Ao habilitar ou renovar os códigos de recuperação, guarde os dez códigos fora do dispositivo. A renovação exige o aplicativo autenticador, invalida o lote anterior e encerra as outras sessões. Cada código de recuperação serve uma vez para entrar ou desativar o segundo fator.

Referências de implementação em [convites](../../archive/backend-ef/src/Decisao.Api/Auth/Invitations.cs) e [MFA](../../archive/backend-ef/src/Decisao.Api/Auth/Factors.cs). As definições de prévia, aceite e verificação estão nos contratos de [web](../../frontend/src/api/identity.ts) e [mobile](../../mobile/src/api/identity.ts), comparados na CI.

## Lojas da sessão

A partir da [D41](DECISIONS.md), a [resposta autenticada](../../archive/backend-ef/src/Decisao.Api/Auth/AuthResponse.cs) inclui `stores`, uma lista de UUIDs da empresa corrente. Cadastro, entrada, confirmação de MFA, aceite de convite com sessão, renovação e troca de empresa usam esse contrato. O desafio de MFA anterior à confirmação contém apenas mfaRequired, challenge e challengeExpiresAt. O login dos administradores da plataforma segue seu contrato próprio.

- A API expande o acesso a todas as lojas em IDs explícitos. Em vínculos restritos, consulta lojas do vínculo ativo. O resultado obedece ao mesmo escopo de [GET /v1/auth/me](../../archive/backend-ef/src/Decisao.Api/Auth/MeResponse.cs). A renovação recalcula esse escopo, sem copiá-lo do token anterior.
- O cadastro inclui a matriz recém-criada. O aceite restrito inclui os IDs validados no convite, pois os vínculos ainda estão na transação. O significado de lista vazia na **entrada de convite** continua sendo todas as lojas. Na **resposta de autenticação**, uma lista vazia significa nenhuma loja.
- Web e mobile intersectam os IDs com a lista de lojas que receberam ou carregaram localmente. O desktop aplica o mesmo filtro à lista de lojas ativas e ao cache por operador no arquivo da empresa. Uma lista ausente não libera as linhas do cache. Os clientes não substituem as verificações de autorização do servidor.
- Uma revogação feita durante a desconexão só chega ao aparelho quando ele volta a consultar o servidor. Uma operação offline recusada permanece sujeita à revisão no escopo original. Não transferir a fila para outro operador.

## Modelo

- `identity.tenant_user` registra participação e estado do convite.
- `identity.company_user` associa o vínculo à empresa. `store_user` limita os estabelecimentos. Representar acesso a todas as lojas com opção explícita.
- Perfis agregam ações. Exemplos existentes incluem `sales.offline`, `sales.view_all` e `products.view_cost`. Reconciliar aliases antes de renomear permissões.
- Aplicar limites de desconto, valor de compra e aprovação ao escopo concedido. Duas permissões em empresas diferentes jamais se combinam para conceder uma terceira ação.

## Decisão por requisição

Avaliar recurso do plano, vínculo ativo, perfil, empresa, estabelecimento, depósito ou conta aplicável e visibilidade do registro. O servidor determina os campos permitidos. Ocultar custo também exige revisar margens, totalizadores, ordenações e filtros que dependam dele.

Na troca de empresa, substituir o contexto ativo, reavaliar permissões e particionar cache e espelhos por usuário e escopo. Preservar as filas pendentes no vínculo de origem. Manter o segundo fator já disponível.

**Cenário** — Maria administra a empresa A e vende apenas na loja 2 da empresa B. Em B, ela não pode aprovar o próprio desconto usando o perfil de A. O painel, o Excel e o mobile devem mostrar o mesmo recorte. Alterar a permissão invalida o escopo sincronizado.
