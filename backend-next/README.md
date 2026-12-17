# decisao.net • Fundação e identidade em .NET 11

Etapas iniciais da [migração](../docs/architecture/23-migration-plan.md), isolada em `backend-next/`. A solução não substitui os hosts de `api/`, `backend/` ou `core/`. Nenhuma migration deve ser aplicada a um banco do legado.

## O que está aqui

- API JIT com FastEndpoints em `GET /health/live` e verificação de conexão e tabela em `GET /health/ready`. Worker verifica a leitura de `audit.revision` ao iniciar e pode processar a fila de e-mail.
- IDs monotônicos UUID v7 recuperados da [implementação histórica](https://github.com/elieserme/war/blob/f94625d84855034322ff6c8acead1c4bb331c523/backend/src/Decisao.Api/Common/Ids.cs). Domínio e configurações adaptados ao novo escopo composto.
- EF Core Code First, Npgsql e migrations Foundation, Identity e AccessManagement. Tabelas `saas.tenant`, `organization.company`, `organization.store`, `inventory.warehouse` e `audit.revision`. Documento normalizado único com validação estrutural. O cadastro valida os dígitos do CNPJ.
- Filtros globais e RLS forçado com escopo local à transação. Uma revisão JSONB por gravação, com campos explícitos, ator e correlação. Gravações de negócio deverão usar o interceptor ou integrar a auditoria explicitamente para SQL direto.

## Testes com banco descartável

A partir desta pasta, com Bash, SDK 11.0.101 ou feature band 11 compatível, Docker e OpenSSL, execute `bash verify.sh`. O script cria um PostgreSQL 18 efêmero em porta local dinâmica e remove o contêiner ao terminar. Não utiliza serviços da OCI.

Em um PostgreSQL **exclusivo de testes**, também é possível definir `DECISAO_TEST_ADMIN` externamente e executar os comandos abaixo. A fixture cria e descarta um banco e um papel temporários de nomes aleatórios. Use um administrador local descartável para a fixture. As operações de isolamento usam um login comum com pool limitado a uma conexão.

```sh
dotnet tool restore
dotnet restore Decisao.slnx
dotnet build Decisao.slnx -c Release --no-restore
dotnet test tests/Decisao.Tests -c Release --no-build
dotnet ef migrations has-pending-model-changes --project src/Decisao.Infrastructure --configuration Release --no-build
```

A suíte verifica UUID v7, contexto ausente, A/B/A e duas empresas no mesmo contratante, SQL direto, filtros desativados, FKs compostas, auditoria, rollback e políticas nas cinco tabelas. Aplica as migrations duas vezes e compara o modelo ao snapshot.

## Subir os hosts em desenvolvimento

Crie um banco vazio isolado. Configure `DECISAO_MIGRATIONS` para a conta de migração apenas na etapa EF. Para revisar o SQL antes de aplicá-lo, execute a primeira linha. A segunda aplica a migration no banco escolhido.

```sh
dotnet ef migrations script --idempotent --project src/Decisao.Infrastructure --configuration Release --no-build -o /tmp/decisao-foundation.sql
dotnet ef database update --project src/Decisao.Infrastructure --configuration Release --no-build
```

Crie separadamente um login de aplicação sem propriedade das tabelas, sem superusuário e sem BYPASSRLS. Para os fluxos de identidade, conceda os privilégios abaixo ao papel da API. Use um segundo papel para o worker. Se o envio estiver desativado, basta conceder USAGE no esquema audit e SELECT em audit.revision.

```sql
GRANT USAGE ON SCHEMA saas, organization, inventory, audit, identity TO decisao_app;
GRANT SELECT, INSERT ON saas.tenant, organization.company, organization.store,
    inventory.warehouse, audit.revision, identity.tenant_user, identity.company_user,
    identity.store_user, identity.registration TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON identity.account, identity.login_session TO decisao_app;
GRANT UPDATE ON identity.company_user, identity.store_user TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON identity.profile, identity.invitation TO decisao_app;
GRANT INSERT ON identity.mail_outbox TO decisao_app;
GRANT USAGE ON SCHEMA audit, identity TO decisao_worker;
GRANT SELECT ON audit.revision TO decisao_worker;
GRANT SELECT, UPDATE ON identity.mail_outbox TO decisao_worker;
```

Forneça `ConnectionStrings__App` a cada host. Configure `Auth__SigningKey` apenas na API com pelo menos 32 bytes aleatórios em Base64. Para um teste local, use `export Auth__SigningKey="$(openssl rand -base64 32)"`. Uma nova chave invalida as assinaturas anteriores. Execute em terminais distintos.

```sh
dotnet run --no-build -c Release --project src/Decisao.Api -- --urls http://127.0.0.1:5077
dotnet run --no-build -c Release --project src/Decisao.Worker
```

## Identidade em testes internos

| Rota relativa a `/v1/auth` | Comportamento |
| --- | --- |
| POST signup | Valida CNPJ numérico ou alfanumérico, cria conta global, contratante, empresa, matriz, depósito Principal e proprietário em uma transação. Retorna 201. |
| POST signin | Recebe email, password e tenantId opcional. Sem seleção, escolhe o primeiro documento ativo em ordem crescente. Pode retornar desafio de cinco minutos. |
| POST refresh | Rotaciona o token opaco e revoga a sessão anterior. Reutilização encerra a família. Serializar renovações no cliente, inclusive entre abas. |
| POST signout | Encerra a sessão atual ou todas com allDevices. |
| GET me e GET stores | O primeiro retorna o perfil e IDs de lojas permitidas. O segundo é uma extensão que requer stores.read e retorna IDs e nomes. |
| POST switch-tenant | Recebe tenantId textual, revalida vínculo e gera nova sessão. |
| GET mfa e POST mfa/setup | Estado e preparação do TOTP. O segredo pendente vence em dez minutos. |
| POST mfa/enable, mfa/recovery-codes e mfa/disable | Confirma o código e encerra outras sessões. Códigos de recuperação só são exibidos na criação ou renovação. |
| POST mfa/verify | Consome desafio e TOTP ou código de recuperação. Um novo desafio substitui o anterior. |

Os contratos de resposta, o catálogo de sete perfis, os validadores de documentos e as rotinas de TOTP e recuperação vieram de [backend](../backend/src/Decisao.Api). O proprietário recebe `["*"]`. Os demais recebem as permissões dos perfis e as concessões conhecidas da empresa ativa. A API usa PasswordHasher do ASP.NET Core Identity, JWT HS256 de 15 minutos e renovação de 30 dias. Após cinco erros, a conta fica bloqueada por 15 minutos. Os testes de integração usam chaves efêmeras.

### Escopo e auditoria

- `identity.account` é global, com e-mail único e índice único de desafio. A API consulta a conta antes da seleção de empresa. Dados de senha e fatores ficam fora da revisão. Falhas pré-autenticação atualizam o contador global sem revisão empresarial.
- `tenant_user`, `company_user` e `store_user` usam RLS por ator e FKs compostas. A chave incorpora o usuário e o caminho até a entidade. A lista de escolhas contém apenas vínculos ativos. Documento e nome fantasia são projeções do vínculo. Ao implementar edição cadastral, atualize essas projeções na mesma operação.
- `login_session` usa UUID v7, índice de família e hash único de renovação. O RLS permite acesso pelo ator e leitura pelo hash exato durante a renovação. `registration` usa a chave composta da empresa e RLS por contratante e empresa. Guarda dados complementares do cadastro, incluindo o código de indicação, sem processar comissões.
- O filtro do grupo de autenticação verifica a sessão, resolve os vínculos e configura o contexto local da transação. O RLS empresarial limita a empresa. A restrição por loja está na consulta `AllowedStores`. Antes de expor módulos comerciais, reutilize a verificação de sessão e aplique o recorte por estabelecimento a cada recurso. `CompanySession.RunAsync` pressupõe escopo já autorizado.

### Gestão de acessos

| Rotas a partir de `/v1` | Contrato |
| --- | --- |
| GET e PUT `auth/me` | Lê o contexto e altera nome, telefone e idioma da conta global. |
| GET `auth/sessions`, DELETE `auth/sessions/{familyId}` | Lista sessões ativas da conta e encerra uma família. A renovação conserva a família e a data inicial. |
| POST `auth/change-password` | Exige senha atual e mantém apenas a sessão que fez a alteração. |
| POST `auth/recover-password` e `auth/reset-password` | A solicitação retorna 202 inclusive para e-mail desconhecido. A redefinição usa um token de uso único válido por 30 minutos, encerra as sessões e preserva o segundo fator. Requer ao menos um vínculo ativo. |
| GET `permissions`, GET e POST `roles`, GET, PUT e DELETE `roles/{id}` | Permissões por módulo e administração de perfis. O código é estável. Perfis em uso ou de sistema não podem ser excluídos. A remoção de um perfil personalizado é lógica e reserva o código. |
| GET `users`, GET e PUT `users/{id}` | Diretório da empresa e substituição do vínculo. Identificador do usuário global dentro da empresa. A suspensão invalida sessões daquele vínculo mesmo após reativação. |
| GET e POST `users/invitations`, POST `users/invitations/{id}/resend`, DELETE `users/invitations/{id}` | Convite válido por sete dias. O reenvio troca o token. Cancelar impede o aceite. |
| GET `auth/invitations/{token}`, POST `auth/invitations/{token}/accept` | Uma conta nova informa nome e senha. Uma existente usa a sessão da própria conta ou a senha. Conta com TOTP recebe desafio antes da nova sessão. |
| GET `stores` | Retorna as lojas permitidas para o seletor do desktop com id, name e active. A fundação ainda considera todos os estabelecimentos ativos. |

As listas paginadas usam `page` a partir de zero, `size` até 200 e `X-Total-Count`. A implementação inicial pagina em memória. Ao salvar o vínculo, `storeIds` vazio concede todas as lojas. Um administrador restrito a lojas não pode delegar um perfil de alcance maior. O último proprietário ativo é protegido por serialização das alterações do diretório por empresa.

`identity.profile` guarda perfis personalizados e substituições dos sete padrões. A chave inclui contratante, empresa e UUID do perfil. IDs padrão são constantes do catálogo, sempre resolvidos no escopo da empresa. `identity.invitation` usa o mesmo escopo e unicidade por empresa e e-mail. Uma nova tentativa após cancelamento reutiliza a linha. A política de consulta por hash permite pré-visualizar o convite antes do login. O diretório abre leitura e alteração de vínculos de outros usuários apenas na empresa selecionada durante a transação administrativa. A API verifica as permissões do solicitante.

### Fila de e-mail

O envio começa desligado. Para testar com SMTP de homologação, configure antes de criar as mensagens.

- API e worker precisam de `Mail__KeyDirectory` apontando para o mesmo diretório persistente e protegido de chaves de Data Protection. Sem essa configuração, a API usa seu provedor local, adequado à simulação. O worker habilitado exige o diretório explícito. Trocar o diretório sem preservar as chaves impede a leitura das mensagens anteriores.
- No worker, defina `Mail__Enabled=true`, `Mail__WebUrl` com a origem HTTPS do React, `Mail__Host`, `Mail__Port` (587 por padrão), `Mail__From`, `Mail__User` e `Mail__Password`. Use SMTP com STARTTLS. Guarde segredos fora do repositório.
- `identity.mail_outbox` é uma fila global por UUID v7 com índice parcial por próxima tentativa. O conteúdo cifrado é gravado junto da operação original. O worker reserva uma mensagem por vez com `FOR UPDATE SKIP LOCKED`, tenta por até 20 segundos e limpa o conteúdo ao confirmar a entrega. Uma interrupção entre envio e confirmação pode gerar duplicata.
- Após seis falhas a mensagem fica retida. Monitore `SELECT count(*) FROM identity.mail_outbox WHERE sent_at IS NULL AND attempts >= 6`. Investigue a causa antes de reprocessar. Para links expirados, gere outro convite ou outra solicitação de senha. Evite registrar URLs com tokens no proxy e nas ferramentas de telemetria.

### Verificação com clientes

Com o monorepositório completo e Node.js 24, execute `CLIENT_CONTRACTS=true bash verify.sh`. Sem Docker, use o PostgreSQL descartável descrito acima e acrescente `-p:ClientContracts=true` ao build antes de executar os testes com `--no-build`.

A prova opcional sobe Kestrel em loopback e usa os arquivos originais ApiClient e Json do desktop e os módulos HTTP e de sessão do React e do Expo. O teste substitui a configuração do empacotador, o armazenamento e a comunicação entre abas. Verifica autenticação, renovação, lojas, paginação de perfis, permissões e encerramento de sessões. Os testes da fila simulam falha e entrega sem contato externo.

### Limites

Continuam pendentes a validação visual nos aplicativos, SMTP de homologação, autenticação social, gerenciamento de dispositivos de sincronização offline, equivalência completa de erros e filtros do legado e histórico detalhado nas telas. O controle de sessões identifica logins e não apaga dados locais de aparelhos. Antes de produção, revisar privilégios, proteção de chaves, limites distribuídos, retenção da fila e HTTPS. O limitador atual atua por IP e por processo. Não há migração de credenciais antigas, emissão fiscal ou sincronização comercial neste incremento.
