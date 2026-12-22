# decisao.net • Fundação, identidade, catálogo, estoque, compras, financeiro, vendas, ordens de serviço e simulação tributária em .NET 11

> **API arquivada pela [D54](../../docs/architecture/DECISIONS.md).** Para desenvolvimento e preparação de produção, consulte o [Core](../../core/README.md). Os comandos abaixo descrevem a árvore anterior ao arquivamento.

Consulte o [guia de manutenção](MANUTENCAO.md) para localizar regras e testes, seguir uma venda offline e investigar incidentes de acesso, cobrança ou emissão fiscal.

Para conferir devoluções e reenvios em `/v1/sales-orders/{id}/returns`, consulte o [contrato de vendas](../../docs/architecture/12-sales.md#devolução-em-dinheiro) e o [filtro por turno](../../docs/architecture/13-finance.md#movimentos-por-turno).

[Docker Compose, ambiente local e servidor de produção](../../docs/architecture/26-deployment.md) · [Pendências](../../docs/architecture/27-remaining-plan.md)

Esta era a API escolhida para produção conforme a [decisão D19](../../docs/architecture/DECISIONS.md). O [plano de migração](../../docs/architecture/23-migration-plan.md) prevê validar os consumidores com a nova API e reconciliar dados e filas antes da troca dos hosts. A compatibilidade com a API legada é dispensada. Nenhuma migration deve ser aplicada a um banco do legado.

## O que está aqui

- API JIT com Minimal APIs. `GET /health/live` retorna 200 enquanto o processo atende requisições. `GET /health/ready` também verifica conexão e acesso à tabela de lojas e retorna 503 em caso de falha do PostgreSQL. Worker verifica a leitura de `audit.revision` ao iniciar e pode processar a fila de e-mail.
- IDs monotônicos UUID v7 recuperados da [implementação histórica](https://github.com/elieserme/war/blob/f94625d84855034322ff6c8acead1c4bb331c523/backend/src/Decisao.Api/Common/Ids.cs). Domínio e configurações adaptados ao novo escopo composto.
- EF Core Code First, Npgsql e migrations Foundation, Identity, AccessManagement, CommercialCatalog, Inventory, Purchasing, Finance, Sales, Services, FiscalFoundation, TaxDetermination e LocalIssuance. Tabelas `saas.tenant`, `organization.company`, `organization.store`, `inventory.warehouse` e `audit.revision`. Documento normalizado único com validação estrutural. O cadastro valida os dígitos do CNPJ.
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

A suíte verifica UUID v7, contexto ausente, A/B/A e duas empresas no mesmo contratante, SQL direto, filtros desativados, FKs compostas, auditoria, rollback e políticas nas oito tabelas. Aplica as migrations duas vezes e compara o modelo ao snapshot.

Os testes de volume rodam na suíte normal. Para repeti-los isoladamente no banco descartável configurado acima, use `dotnet test tests/Decisao.Tests -c Release --no-build --filter "FullyQualifiedName~QueryBudget|FullyQualifiedName~SalePricing" --logger "console;verbosity=normal"`. As linhas `BUDGET` mostram os comandos do EF Core para precificação com até 500 itens, ajuste com 500 movimentos, entrada e saída de 1.000 séries e paginação de lotes. A contagem considera apenas o banco da fixture e exclui os lotes de escrita de `SaveChanges`. Ao investigar uma regressão, compare a requisição de uma linha com a de maior volume e procure consultas executadas dentro de laços.

## Subir os hosts em desenvolvimento

Crie um banco vazio isolado. Configure `DECISAO_MIGRATIONS` para a conta de migração apenas na etapa EF. Para revisar o SQL antes de aplicá-lo, execute a primeira linha. A segunda aplica a migration no banco escolhido.

```sh
dotnet ef migrations script --idempotent --project src/Decisao.Infrastructure --configuration Release --no-build -o /tmp/decisao-foundation.sql
dotnet ef database update --project src/Decisao.Infrastructure --configuration Release --no-build
```

Crie separadamente um login de aplicação sem propriedade das tabelas, sem superusuário e sem BYPASSRLS. Para os módulos atuais, conceda os privilégios abaixo ao papel da API. Use um segundo papel para o worker. Se o envio estiver desativado, basta conceder USAGE no esquema audit e SELECT em audit.revision.

```sql
GRANT USAGE ON SCHEMA catalog, purchasing, finance, sales, service, fiscal, tax, simulation TO decisao_app;
GRANT SELECT, INSERT ON simulation.document, simulation.document_event, simulation.return_document TO decisao_app;
GRANT UPDATE (status, revision, signed_xml, digest, protocol) ON simulation.document TO decisao_app;
GRANT SELECT, INSERT ON tax.rule_version, tax.calculation_item TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON fiscal.issuer, fiscal.credential, fiscal.number_series TO decisao_app;
GRANT SELECT, INSERT ON fiscal.reservation, fiscal.invalidation TO decisao_app;
GRANT SELECT, INSERT ON fiscal.dispatch TO decisao_app;
GRANT SELECT, INSERT ON fiscal.alert_record TO decisao_app;
GRANT SELECT (id, attempts, sent_at, next_attempt) ON identity.mail_outbox TO decisao_app;
GRANT UPDATE (status, attempts, next_attempt, cancel_status, cancel_xml, cancel_digest, cancel_until, cancel_next)
    ON fiscal.dispatch TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON catalog.service_order_question, catalog.contract_template, service.work_order TO decisao_app;
GRANT SELECT, INSERT ON service.asset, service.asset_visit, service.evidence TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON sales.sale, sales.cash_session TO decisao_app;
GRANT SELECT, INSERT ON sales.sale_return TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON finance.account, finance.category, finance.cost_center,
    finance.title, finance.installment, finance.bank_line TO decisao_app;
GRANT SELECT, INSERT ON finance.cash_entry, finance.ledger_pair TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON catalog.payment_method, catalog.payment_term,
    purchasing.document, purchasing.receipt_allocation TO decisao_app;
GRANT SELECT, INSERT ON purchasing.supplier_code TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON catalog.unit, catalog.category, catalog.brand, catalog.color,
    catalog.size, catalog.product, catalog.product_variant, catalog.product_package,
    catalog.product_barcode, catalog.price_list, catalog.price, catalog.partner TO decisao_app;
GRANT SELECT, INSERT ON catalog.change TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON catalog.sync_device TO decisao_app;
GRANT USAGE ON SCHEMA saas, organization, inventory, audit, identity TO decisao_app;
GRANT SELECT, INSERT ON saas.tenant, organization.company, organization.store,
    inventory.warehouse, audit.revision, identity.tenant_user, identity.company_user,
    identity.store_user, identity.registration TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON identity.account, identity.login_session TO decisao_app;
GRANT UPDATE ON inventory.warehouse TO decisao_app;
GRANT SELECT, INSERT, UPDATE ON inventory.balance, inventory.store_cost,
    inventory.lot_balance, inventory.document TO decisao_app;
GRANT SELECT, INSERT ON inventory.movement, inventory.lot TO decisao_app;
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
| GET e PUT `auth/me` | Lê o contexto com [lojas autorizadas](../../docs/architecture/06-identity.md#lojas-da-sessão) e altera nome, telefone e idioma da conta global. |
| GET `auth/sessions`, DELETE `auth/sessions/{familyId}` | Lista sessões ativas da conta e encerra uma família. A renovação conserva a família e a data inicial. |
| POST `auth/change-password` | Exige senha atual e mantém apenas a sessão que fez a alteração. |
| POST `auth/recover-password` e `auth/reset-password` | A solicitação retorna 202 inclusive para e-mail desconhecido. A redefinição usa um token de uso único válido por 30 minutos, encerra as sessões e preserva o segundo fator. Requer ao menos um vínculo ativo. |
| GET `permissions`, GET e POST `roles`, GET, PUT e DELETE `roles/{id}` | Permissões por módulo e administração de perfis. O código é estável. Perfis em uso ou de sistema não podem ser excluídos. A remoção de um perfil personalizado é lógica e reserva o código. |
| GET `users`, GET e PUT `users/{id}` | Diretório da empresa e substituição do vínculo. Identificador do usuário global dentro da empresa. A suspensão invalida sessões daquele vínculo mesmo após reativação. |
| GET e POST `users/invitations`, POST `users/invitations/{id}/resend`, DELETE `users/invitations/{id}` | Convite válido por sete dias. O reenvio troca o token. Cancelar impede o aceite. |
| GET `auth/invitations/{token}`, POST `auth/invitations/{token}/accept` | Uma conta nova informa nome e senha. Uma existente usa a sessão da própria conta ou a senha. Com TOTP, o vínculo e a sessão aguardam [confirmação do segundo fator](../../docs/architecture/06-identity.md#cadastro-convites-e-segundo-fator). |
| GET `stores` | Retorna as lojas permitidas para o seletor do desktop com id, name e active. A fundação ainda considera todos os estabelecimentos ativos. |

As listas paginadas usam `page` a partir de zero, `size` até 200 e `X-Total-Count`. A implementação inicial pagina em memória. Ao salvar o vínculo, `storeIds` vazio concede todas as lojas. Um administrador restrito a lojas não pode delegar um perfil de alcance maior. O último proprietário ativo é protegido por serialização das alterações do diretório por empresa.

`identity.profile` guarda perfis personalizados e substituições dos sete padrões. A chave inclui contratante, empresa e UUID do perfil. IDs padrão são constantes do catálogo, sempre resolvidos no escopo da empresa. `identity.invitation` usa o mesmo escopo e unicidade por empresa e e-mail. Uma nova tentativa após cancelamento reutiliza a linha. A política de consulta por hash permite pré-visualizar o convite antes do login. O diretório abre leitura e alteração de vínculos de outros usuários apenas na empresa selecionada durante a transação administrativa. A API verifica as permissões do solicitante.

### Métricas de operação

Para acompanhar a API ou o worker, use `dotnet-counters monitor --process-id <PID> --counters Decisao.Backend` ou assine o medidor `Decisao.Backend` no coletor .NET do ambiente.

- `decisao.operations` conta requisições HTTP e ciclos das filas `mail`, `nfe`, `nfce` e `sefin`. Filtre pela dimensão `operation`.
- `decisao.operation.duration` mede em segundos cada operação, sem a pausa entre consultas à fila. Separe pelo campo `outcome` para distinguir latências de filas vazias e ocupadas.
- `decisao.failures` conta respostas 5xx e exceções propagadas. Cancelamentos, respostas 4xx e novas tentativas tratadas internamente ficam fora desse contador.

O resultado HTTP informa a classe do status. Nas filas, `idle` indica ausência de trabalho e `processed` indica um ciclo com trabalho, inclusive análise manual ou nova tentativa fiscal. Consulte a situação fiscal para confirmar a autorização. O e-mail identifica também adiamento (`deferred`) e supressão (`suppressed`). Em ambos os processos, `cancelled` indica cancelamento solicitado e `error` indica exceção. As métricas omitem URLs, IDs, destinatários e conteúdo das mensagens.

### Fila de e-mail

O envio começa desligado. Para testar com SMTP de homologação, configure antes de criar as mensagens.

- API e worker precisam de `Mail__KeyDirectory` apontando para o mesmo diretório persistente e protegido de chaves de Data Protection. Sem essa configuração, a API usa seu provedor local, adequado à simulação. O worker habilitado exige o diretório explícito. Trocar o diretório sem preservar as chaves impede a leitura das mensagens anteriores.
- No worker, defina `Mail__Enabled=true`, `Mail__WebUrl` com a origem HTTPS do React, `Mail__Host`, `Mail__Port` (587 por padrão), `Mail__From`, `Mail__User` e `Mail__Password`. Use SMTP com STARTTLS. Guarde segredos fora do repositório.
- `identity.mail_outbox` é uma fila global por UUID v7 com índice parcial por próxima tentativa. O conteúdo cifrado é gravado junto da operação original. O worker reserva uma mensagem por um minuto com `FOR UPDATE SKIP LOCKED` e libera a conexão antes de chamar o SMTP. O envio tem limite de 20 segundos. A confirmação limpa o conteúdo apenas se `next_attempt` ainda corresponder à reserva. Se o worker parar, outro poderá retomar a mensagem após o vencimento. Uma interrupção entre envio e confirmação pode gerar duplicata.
- Após seis falhas a mensagem fica retida. Monitore `SELECT count(*) FROM identity.mail_outbox WHERE sent_at IS NULL AND attempts >= 6`. Investigue a causa antes de reprocessar. Para links expirados, gere outro convite ou outra solicitação de senha. Evite registrar URLs com tokens no proxy e nas ferramentas de telemetria.

### Verificação com clientes

Com o monorepositório completo e Node.js 24, execute `CLIENT_CONTRACTS=true bash verify.sh`. Sem Docker, use o PostgreSQL descartável descrito acima e acrescente `-p:ClientContracts=true` ao build antes de executar os testes com `--no-build`.

A prova opcional sobe Kestrel em loopback e usa os arquivos originais ApiClient e Json do desktop e os módulos HTTP e de sessão do React e do Expo. O teste substitui a configuração do empacotador, o armazenamento e a comunicação entre abas. Verifica autenticação, renovação, lojas, paginação de perfis, permissões e encerramento de sessões. Os testes da fila simulam falha e entrega sem contato externo.

### Limites

Continuam pendentes a validação visual nos aplicativos, SMTP de homologação, autenticação social, entrega de notificações push, validação de erros e filtros nos clientes de produção e histórico detalhado nas telas. O controle de sessões identifica logins e não apaga dados locais de aparelhos. Antes de produção, revisar privilégios, proteção de chaves, limites distribuídos, retenção da fila e HTTPS. O limitador atual atua por IP e por processo. Não há migração de credenciais antigas, emissão fiscal ou sincronização comercial neste incremento.

## Fase 3 · Cadastros comerciais

Veja [catálogo e embalagens](../../docs/architecture/08-catalog.md), [preços](../../docs/architecture/10-pricing.md) e [sincronização](../../docs/architecture/18-sync.md). Este incremento usa catálogos independentes por empresa. As 13 tabelas do esquema `catalog` têm RLS forçado pelas variáveis locais de contratante e empresa. As referências incluem os dois IDs. O acesso a preços de loja é filtrado também pela aplicação. O cadastro inicial de uma empresa inclui as 11 unidades do legado. Empresas de testes criadas antes da migration podem cadastrá-las pela API.

### Serviços comerciais

As [rotas comerciais](src/Decisao.Api/Commercial/CommercialRoutes.cs) delegam cada operação ao serviço de catálogo, estoque, compras, vendas, financeiro, ordens de serviço ou sincronização. [CommercialServices](src/Decisao.Api/Commercial/CommercialServices.cs) cria os serviços sob demanda e compartilha o contexto da requisição. As dependências entre áreas aparecem nos construtores.

O [AuthFlow](src/Decisao.Api/Auth/AuthFlow.cs) controla a transação. Por exemplo, ao entregar uma ordem de serviço, a venda e o título financeiro usam o mesmo `AppDbContext`. Se o pagamento falhar, a operação inteira é revertida. O [teste de entrega](tests/Decisao.Tests/WorkTests.cs) verifica a falha e o reenvio.

### Rotas

Os recursos abaixo usam GET e POST na coleção, GET, PUT e DELETE por `/{id}`. PUT substitui os campos editáveis. A remoção é lógica, mantém chaves reservadas e recusa dependências. As listas retornam um array, com `page` a partir de zero, `size` até 1000 e `X-Total-Count`. Valores decimais usam ponto e escala fixa em texto.

Em `GET /v1/products?salePrice:gte=10.50&salePrice:lt=12.00`, o limite inferior é inclusivo e o superior é exclusivo. Use ponto decimal e omita separadores de milhares. Valores com vírgula retornam HTTP 422 com o código `validation_error` no campo `salePrice`.

| Caminho relativo a `/v1` | Escopo e regras |
| --- | --- |
| `units`, `brands`, `colors`, `sizes` | Unidade com 0 a 4 casas, marca com modelos, cor e tamanho. |
| `product-categories` | Hierarquia sem ciclos, até 24 níveis. GET `product-categories/tree` retorna nós com data e children. |
| `products` | Produto ou serviço. Exige SKU, nome e unidade. Serviço não controla estoque. A criação inclui variação padrão e embalagem base. Atualize esses registros padrão pelo produto. |
| `variants` | Variação com SKU próprio e cor ou tamanho. POST `products/{id}/grid` recebe colorIds e sizeIds e completa até 250 combinações por requisição. Repetir a grade devolve as variações existentes. |
| `packages` e `barcodes` | A embalagem aponta para variantId e unitId. Fator positivo e imutável. Cada GTIN é texto único, inclusive zeros à esquerda. |
| `price-lists` e `prices` | Cada regra referencia priceListId e packageId. StoreId ausente cria regra da empresa. Escolha amount ou discountPercent. A faixa usa minQuantity em embalagens. Vigências incluem o início e excluem o fim. |
| `partners` | Pessoas físicas ou jurídicas com crédito, endereços e contatos. O mesmo parceiro pode ser cliente e fornecedor. O campo defaultPaymentTermId depende do futuro cadastro de condições e deve ficar vazio. |

O papel usa as ações read, create, update e delete do respectivo recurso. Categorias usam `categories`. Tamanhos, variações, embalagens, códigos e preços usam `products`. Sem `products.view_cost`, custo, custo médio e markup são nulos inclusive no feed. A edição sem essa permissão preserva os valores protegidos.

### Fluxo de venda a validar

1. Obtenha a unidade com GET `units?code=UN` e crie o produto com POST `products`. Use GET `products/lookup?code=SKU` para obter variantId e packageId. O lookup retorna o preço de cadastro da embalagem.
2. Crie uma embalagem com a unidade CX, a mesma variação e fator 12. Associe o GTIN a essa embalagem. Para vendê-la por R$ 45, crie uma lista e cadastre uma regra com aquele packageId, o storeId desejado e amount igual a 45.
3. Envie POST `prices/quote` com storeId, packageId, priceListId e quantity igual a 2. A resposta deve trazer baseQuantity igual a `24.0000`, unitPrice igual a `45.00` e total igual a `90.00`.

A cotação verifica a loja, resolve variação e embalagem e procura a faixa válida mais alta da loja antes da regra geral. Sem lista explícita ou faixa aplicável, usa o preço da variação multiplicado pelo fator. O percentual incide sobre essa base. Na embalagem base da variação padrão prevalece a promoção vigente quando menor. O arredondamento é para o par em duas casas.

A resposta é uma fotografia dos dados comerciais no momento da consulta. A cotação **não grava venda ou baixa de estoque**. O módulo de vendas persiste os campos históricos na linha confirmada para que uma alteração posterior do catálogo não mude uma reimpressão.

### Registro de aparelhos

A migration Code First `SyncDevices` cria `catalog.sync_device` com RLS forçada por tenant e empresa. A chave composta inclui o UUID v7 do aparelho. A referência ao operador usa a associação do usuário com a empresa. O número curto sequencial é único na empresa e identifica códigos provisórios. A série fiscal mantém numeração própria. A auditoria registra o identificador, o operador, o número, a quantidade pendente e a revogação. O token de push fica protegido pelo Data Protection e fora das respostas e do espelho comercial.

- `PUT /v1/sync/devices/{id}` registra o aparelho com plataforma, nome, versão e quantidade pendente. A primeira chamada retorna 201 e as demais retornam 200 com o mesmo número. Omitir `pushToken` preserva o valor. Uma string vazia remove o token.
- `GET /v1/sync/devices` lista os aparelhos do operador. A consulta por `userId` de terceiros ou por identificador de outro operador exige `users.read`.
- `DELETE /v1/sync/devices/{id}` revoga o próprio aparelho ou exige `users.update` para terceiros. A operação é idempotente. O aparelho revogado recebe `401 device_revoked` ao tentar se registrar, sincronizar com seu identificador ou usar a série vinculada na contingência.
- Para testar o contrato fiscal do Expo, instale as dependências com `npm ci` em `mobile` e use `MOBILE_FISCAL_CONTRACTS=true bash verify.sh` em `backend`. O teste interrompe o recebimento de respostas após o commit, repete o envio nas duas séries e confere a unicidade dos documentos e os saldos do caixa.

### Espelho offline

- POST com UUID v7 informado pelo cliente reconhece nova tentativa do mesmo cadastro. A criação retorna 201, o reenvio idêntico retorna 200 com o cadastro atual e uma carga diferente retorna 409. Conserve o mesmo ID e corpo ao repetir. A garantia cobre criação de cadastros neste módulo.
- GET `sync/changes?profile=mobile&limit=500` ou `profile=desktop` retorna cursor, more, scope e changes. Reenvie o cursor opaco em since. Grave página e cursor juntos. Quando ocorrer 410 sync_reset, reinicie o espelho autorizado sem apagar vendas ou ordens locais pendentes.
- O feed cobre esses cadastros, com parceiros restritos a clientes. Mudanças para fornecedor exclusivo geram remoção do espelho. O cursor depende da empresa, usuário, perfil, lojas e visibilidade dos recursos. Compartilhe o chaveiro do Data Protection entre instâncias.
- O catálogo, a revisão de auditoria e as mudanças são confirmados na mesma transação. Um bloqueio transacional por empresa ordena as escritas antes da geração das posições. A leitura usa snapshot consistente e omite versões superadas. A tabela de mudanças contém dados pessoais e custos. Restrinja seu acesso e defina retenção antes de produção.

### Limites e verificação

`CLIENT_CONTRACTS=true bash verify.sh` inclui os módulos HTTP dos três clientes. O desktop cria um produto e consulta o feed. React e Expo verificam o lookup, a escala do preço e a continuação do cursor. Os testes também cobrem concorrência, isolamento, custo oculto, vínculo de loja, descontos, grade e exclusões. Use ambiente descartável.

Ficam para os próximos incrementos a validação da fila de OS nos aparelhos, eventos de sincronização em tempo real, preços automáticos por cliente, compartilhamento opcional de catálogos, restauração pela lixeira e validação dos filtros e imagens na nova API. Os aplicativos precisam de suporte específico para usar variações e tabelas novas no PDV offline. Não aponte um espelho de produção do sistema anterior para este feed parcial.

## Fase 3 · Estoque e kardex

A migration `Inventory` amplia o depósito da fundação e implementa a primeira versão do [modelo de estoque](../../docs/architecture/09-inventory.md). Aplique em banco de testes com o proprietário das tabelas e revise os privilégios acima. A migration numera os depósitos existentes de cada loja por ID, escolhe o primeiro como principal e publica uma vez cada depósito no feed. Durante essa atualização, a transação suspende FORCE RLS para o proprietário em warehouse e change e o restaura antes do commit. Confira a escolha do depósito padrão em lojas existentes.

### Persistência e concorrência

- As oito tabelas novas possuem chave por contratante, empresa e UUID v7, com RLS forçado. As FKs de saldo e movimento vinculam loja a depósito e produto a variação. A API limita as consultas às lojas autorizadas. O banco mantém um único saldo por depósito e variação e um custo por loja e variação.
- `inventory.movement` registra os dados do item, quantidade com sinal, custo aplicado, saldo posterior, origem e operador. O papel da API só consulta e insere. Um gatilho recusa alteração e exclusão. Um estorno manual gera um lançamento oposto vinculado ao original.
- `inventory.balance` separa físico, reserva e bloqueio, com disponível igual ao físico menos as duas retenções. `inventory.store_cost` calcula média móvel por estabelecimento e variação, arredondada para quatro casas. Saídas usam o custo médio vigente. A transferência interna mantém esse custo.
- `inventory.lot` identifica lote ou série por variação e código. `inventory.lot_balance` registra quantidade e retenções por depósito. `inventory.document` mantém o estado das operações e suas linhas em JSONB, com número por tipo e empresa e identidade estável para repetição.
- As gravações passam pelo mesmo bloqueio transacional por empresa do catálogo. Saldo, custo, movimento, auditoria, documento e atualização do espelho são confirmados juntos. O bloqueio privilegia consistência e limita a vazão de escritas simultâneas da mesma empresa. Medir contenção antes de ampliar a carga.
- O feed inclui `warehouse` e `stock_balance`. A visibilidade depende da loja e das permissões. O custo médio no espelho é o do saldo. Para consultar o custo do produto com várias lojas autorizadas, informe storeId. Sem uma única loja determinada, o campo de média do produto fica nulo.

### Contratos HTTP

Os caminhos são relativos a `/v1`. Quantidade e custo unitário saem como texto com quatro casas. O total monetário usa duas. Omitir variantId seleciona a variação padrão. A quantidade com packageId é convertida para a unidade base. Informe unitCost sempre por unidade base.

| Operação | Rotas e comportamento |
| --- | --- |
| Loja e depósito | POST `stores` cria a loja com depósito principal. GET e POST `warehouses`, GET, PUT e DELETE `warehouses/{id}`. O principal deve ser substituído antes da desativação. |
| Localização física | Informe location no depósito e PUT `stock/balances/{id}/location` para o endereço da variação naquele depósito. |
| Saldos e kardex | GET `stock/balances`, `stock/movements`, `products/{id}/stock` e `products/{id}/movements`. Filtros por storeId, warehouseId, variantId e productId. Movimentos aceitam sourceId, reason, dateFrom e dateTo. |
| Ajustes | POST `stock/adjustments`. Motivos initial, adjustment, loss e internal_use. Em adjustment use direction com in ou out e quantity, ou newQuantity para definir o físico no servidor. POST `stock/movements/{id}/reverse` estorna um movimento manual uma vez. |
| Reservas e bloqueios | POST `stock/reservations` ou `stock/blocks` com warehouseId, items, reference e expiresAt opcional. POST no ID seguido de release libera o documento. O sufixo consume converte a reserva inteira em saída numa única transação. Os vencimentos são processados sob demanda nas operações e consultas de estoque e sincronização. |
| Transferências | POST `stock/transfers` com fromWarehouseId, toWarehouseId e items. Na mesma loja, POST `stock/transfers/{id}/complete`. Entre lojas, use dispatch e depois receive com um UUID v7 de recebimento e os itens conferidos. Cada recebimento parcial requer ID próprio. O saldo em trânsito permanece na linha até completar a conferência. |
| Inventários | POST `inventory-counts` com warehouseId e scope full, category ou selected. POST no ID seguido de start captura o saldo. PUT no ID seguido de items registra productId, variantId opcional e countedQuantity. POST close aplica a diferença. POST cancel encerra sem ajuste. Linhas não contadas são ignoradas. |
| Rastreabilidade | GET `stock/lots`, `stock/lots/{id}` e `stock/lots/{id}/trace`. Use lots com code, quantity, expirationDate e manufacturingDate nas entradas rastreadas. Lotes sem seleção explícita saem pela validade mais próxima e depois pela antiguidade. Séries exigem seleção individual e quantidade 1. |

### Repetição e revisão

Exemplo de entrada manual em POST `stock/adjustments`. Substitua os identificadores de depósito e produto pelos registros do ambiente de testes. Gere um UUID v7 para cada nova operação e preserve-o em todas as tentativas.

```json
{
  "id": "019b76da-a800-7000-8000-000000000101",
  "warehouseId": "019b76da-a800-7000-8000-000000000102",
  "reason": "initial",
  "items": [
    { "productId": "019b76da-a800-7000-8000-000000000103", "quantity": "100.0000", "unitCost": "10.0000" }
  ]
}
```

O reenvio com o mesmo ID, operador e conteúdo não duplica efeitos. Alterar o conteúdo retorna 409. Com `offline=true`, o ID é obrigatório e a operação deve informar o movimento relativo. Conflitos de negócio como saldo insuficiente geram revisão com HTTP 202 e nenhum movimento parcial. Consulte GET `stock/reviews` e, depois de corrigir a causa, POST `stock/reviews/{id}/retry`. A operação inteira é reavaliada. Esse mecanismo cobre ajustes de estoque. A futura fila de vendas e OS terá de preservar também os documentos e efeitos comerciais.

### Verificação e limites

Os testes com PostgreSQL incluem atualização da etapa anterior, proteção do kardex contra SQL direto, disputa pela última unidade, rollback de um lote de ajustes, repetição, estorno, transferência de 20 com recebimentos de 17 e 3, custo por loja, restrição de acesso, rastreabilidade e revisão offline. Na contagem aberta com `freeze=false`, referência 100, contagem 98 e saída posterior de 5 resultam em 93. O padrão bloqueia a movimentação dos itens contados até fechamento ou cancelamento.

A cobertura atual é de testes internos. A localização identifica um endereço por saldo. Os tipos lote e série são alternativos. A validade usa a data de São Paulo. Ainda falta a validação das telas em operação.

### Contagem cega, reservas e trânsito

- POST /inventory-counts/blind cria inventário com o mesmo corpo de /inventory-counts. A resposta de contagem omite os valores de saldo esperado e diferença durante a coleta. A opção não revoga acesso a consultas independentes de saldo. Use start e PUT items. Registre todos os itens e envie POST submit com notes de 5 a 500 caracteres. A situação pending_approval mantém o bloqueio quando freeze estiver ativo. Aprovação via approve ou nova coleta via recount requerem stock.inventory e stock.adjust. Não há exigência de operadores distintos. Inventários comuns mantêm close.
- POST /stock/reservations/{id}/consume com id UUIDv7 da operação e items contendo productId, variantId opcional e quantity consome parte da reserva na ordem dos lotes reservados. Sem items consome todo o restante. Consulte consumed e remaining. A liberação e o vencimento afetam apenas o restante.
- POST /stock/transfers/{id}/loss registra extravio entre lojas após expedição. Exige acesso às duas lojas, stock.transfer e stock.adjust, UUIDv7 da operação, notes de 5 a 500 caracteres e items com as quantidades. Para rastreados, detalhe em lots os códigos e quantidades na ordem do saldo expedido. O extravio reduz o trânsito sem alterar o saldo já baixado ou dar entrada no destino. Consulte lost e lossReason. Para os dois fluxos reutilize o mesmo ID e conteúdo em reenvios.
- GET /stock/lots?inStock=true&expiresBefore=AAAA-MM-DD filtra por saldo positivo e limite inclusivo. expiringSoon indica lotes com saldo que vencem de hoje até 30 dias em São Paulo. expired identifica os já vencidos. A política de e-mail é independente desse filtro.

 As rotinas de conferência entre lojas exigem acesso a ambas. O módulo não emite documento fiscal.

## Compras e contas a pagar

A migration `Purchasing` acrescenta duas tabelas no catálogo e quatro no esquema `purchasing`. Todas usam RLS forçado. Atualize os privilégios acima após aplicar a migration no banco de testes. As rotas abaixo usam o prefixo `/v1`. A leitura de compras exige permissão do recurso, acesso ao estabelecimento e `products.view_cost`. O financeiro tem permissão de leitura própria. A empresa vem da sessão.

### Fluxo de conferência

| Operação | Rota e regra |
|---|---|
| Formas e condições | GET, POST, PUT e DELETE em `payment-methods` e `payment-terms`. Os registros entram no feed como `payment_method` e `payment_term`. A condição aceita até 120 parcelas com `days` e `percent` somando 100%. O fornecedor pode ter `defaultPaymentTermId`. |
| Solicitação | POST `purchase-requests` com fornecedor e itens. POST `purchase-requests/{id}/approve` cria um pedido em rascunho com vínculo à solicitação. |
| Pedido | POST `purchase-orders`, depois POST `purchase-orders/{id}/send`. A ação `receive` gera um rascunho com as quantidades restantes. Na segunda entrega, confira o frete da nova nota. Os custos adicionais começam zerados. |
| Recebimento | POST `purchase-receipts` com ou sem pedido. PUT no ID substitui o rascunho. POST `purchase-receipts/{id}/confirm` efetiva a entrada. GET por ID ou lista com filtros `supplierId`, `storeId` e `status`. |
| Preços | Confira `newSalePrice` e envie POST `purchase-receipts/{id}/approve-prices` com `priceListId`. Exige confirmação de recebimentos e permissão de alterar produtos. Aplica o preço por embalagem e loja na faixa de quantidade 1. A aprovação é única e abrange todas as sugestões do documento. |
| Financeiro | GET `financial-titles` com `sourceId` do recebimento ou GET `financial-installments` com `titleId`. Neste módulo, título e recebimento compartilham o UUID. O vencimento parte da data da nota ou do dia da confirmação em São Paulo. Sem condição, há uma parcela à vista. |
| Cancelamento | POST `cancel` no documento. Um pedido enviado exige `reason`. No recebimento confirmado o cancelamento estorna os movimentos, reabre o saldo dos pedidos e cancela as parcelas na mesma transação. |
| Devolução integral | POST `purchase-receipts/{id}/return` com `reason`. Gera documento interno em `purchase-returns`, reverte as entradas e credita as parcelas em aberto. O pedido mantém a quantidade entregue. Não há emissão de nota de devolução. |

Para conferir um pedido de 100 unidades em três entregas, envie o corpo abaixo com os UUIDs do ambiente substituídos. Confirme o rascunho, repita com 35 unidades e use a ação `receive` para trazer as 25 restantes. Se houver vários depósitos principais visíveis, informe o estabelecimento ou o depósito. Para repetir um POST de criação após falha de rede, envie o mesmo UUID v7 em `id` e o mesmo conteúdo.

```json
{
  "supplierId": "<fornecedor>",
  "warehouseId": "<depósito>",
  "purchaseOrderId": "<pedido>",
  "generatePayable": true,
  "items": [
    {
      "purchaseOrderItemId": "<linha do pedido>",
      "productId": "<produto>",
      "supplierSku": "CX-01",
      "quantity": "40.0000",
      "unitCost": "10.0000"
    }
  ]
}
```

Uma linha pode atender vários pedidos enviados do mesmo fornecedor, depósito e variação. Omita os dois campos de pedido do exemplo e preencha `items[].allocations` com objetos contendo `orderId`, `orderLineId` e `baseQuantity`. A soma precisa cobrir a linha inteira na unidade base. A confirmação registra os vínculos em `purchasing.receipt_allocation`. Um rascunho não reserva quantidades. A API confere os saldos novamente sob a trava da empresa e rejeita excesso ou uma segunda confirmação com HTTP 409.

### Custo e histórico

A linha conserva descrição, SKU, unidade, embalagem, fator e valores. Duas caixas de 50 a R$ 15 cada dão 100 unidades a R$ 0,30. O desconto reduz a linha antes do rateio de frete, seguro e despesas pelo valor líquido. A diferença entre parcelas acumuladas arredondadas distribui os centavos. O custo por unidade base usa quatro casas. O estoque calcula a média por estabelecimento e variação. A sugestão de venda usa o valor informado com `updateSalePrice` ou a margem cadastrada sobre o custo da embalagem. Cancelar a compra não reverte um preço já aprovado.

A confirmação grava movimentos, lotes, saldos, custo, vínculo fornecedor–código–embalagem, pedidos, parcelas, auditoria e alterações de sincronização em uma transação. Uma parcela de valor zero invalida a operação. Saldo indisponível, custo inconsistente ou parcelas com baixa impedem o estorno. Compras e títulos ficam fora do feed de catálogo.

### XML de entrada e limites

1. Envie `xml` para POST `purchase-receipts/parse-nfe-xml`. A prévia lê NFe ou nfeProc de até quatro milhões de caracteres e recusa DTD. Confere dígito da chave, emitente, modelo 55, número, série, destinatário, totais e, no envelope processado, chave e situação declaradas no protocolo. A sugestão procura o código do fornecedor e depois o GTIN comercial.
2. Cadastre previamente fornecedor e produtos ausentes. Envie o mesmo XML para POST `purchase-receipts/import-nfe` com `warehouseId` e `items`. Informe `number` e `productId` para cada linha. Confirme a embalagem em `packageId`, sobretudo quando a unidade do fornecedor difere da interna. Para rastreáveis informe `lots` em unidades base. O XML é lido em memória. O rascunho guarda os dados extraídos e a chave.
   Para recuperação de resposta, envie também `id` (UUIDv7) e repita o corpo original, inclusive o texto do XML. A criação retorna 201. A repetição autorizada pelo mesmo operador retorna 200 com a situação atual. Alterar o corpo sob o mesmo ID retorna 409 `operation_conflict`. Outra operação com a mesma chave ativa retorna 409 `duplicate_invoice`. A prévia informa `duplicate` e, com leitura autorizada, `receipt` com `id`, `code` e `status`.
3. Revise a entrada e confirme. Uma chave já usada em documento não cancelado impede a duplicação. Um código conhecido não pode passar para outra embalagem durante a confirmação.

Esse fluxo trata o XML como dado de entrada. Faltam validação de assinatura e esquema fiscal, consulta à SEFAZ, distribuição por chave, manifestação, escrituração e emissão. A importação recusa notas que exigem outros componentes tributários para fechar o total ou cujo valor não pode ser reproduzido com quatro casas no custo unitário. O cadastro automático por XML, cotações, rateios por peso ou volume e devoluções parciais ficam para etapas posteriores. Ainda é necessário validar as telas e adaptar os clientes aos novos estados, incluindo `returned`.

## Financeiro

A migration `Finance` transfere os compromissos de compras para `finance.title` e `finance.installment`. Preserva IDs de parcelas, vencimentos e valores. Cada título de compra mantém o UUID do recebimento. A tabela anterior `purchasing.payable` fica como histórico da migração e sai das consultas da API. Pare os escritores antigos durante a atualização. Em ambiente atualizado, remova permissões de escrita antigas nessa tabela. A transação suspende temporariamente FORCE RLS para o proprietário nas duas tabelas de origem e restaura a proteção antes de terminar. O preenchimento usa `uuidv7()` do PostgreSQL 18. Confira as concessões no início deste arquivo.

### Operação em /v1

| Recurso | Uso |
|---|---|
| `financial-accounts` | GET, POST e PUT. Conta corrente usa `checking` e caixa usa `cash`. Saldo de abertura, data de abertura, tipo e loja ficam fixos. Consulte o saldo atual em `currentBalance` e os movimentos em GET `financial-accounts/{id}/statement`. |
| `financial-categories` e `cost-centers` | GET, POST e PUT. Categorias `income` ou `expense` aceitam pai do mesmo tipo. Use `active=false` para desativar cadastros. |
| `financial-titles` | POST com `kind` igual a `receivable` ou `payable`, `description` e `totalAmount`. Informe `storeId`, `partnerId`, `categoryId`, `costCenterId` e datas conforme o caso. Escolha uma condição em `paymentTermId` ou uma lista `installments` com `dueDate` e `amount`. Sem ambos, gera uma parcela. |
| `financial-installments` | GET com filtros `titleId`, `dueFrom`, `dueTo` e `overdue=true`. POST `{id}/settle` baixa uma parcela. POST `settle-batch` recebe `accountId` e até 100 itens em `items`, cada um com `installmentId` e os valores da baixa. A falha de um item desfaz o lote. |
| `financial-transactions` | GET por conta, parcela e tipo. POST registra crédito ou débito manual com `accountId`, `direction` (`credit` ou `debit`), `amount` e `description`. POST `{id}/reverse` cria o lançamento inverso. |
| `financial-transfers` | POST com `fromAccountId`, `toAccountId` e `amount`. GET lista transferências. DELETE no ID estorna as duas pontas. |
| `bank-statements` | POST `import-ofx` recebe `accountId` e `ofx` textual em BRL. GET lista linhas. POST `{id}/reconcile` com `transactionId` vincula uma linha a um movimento da mesma conta e valor com sinal. Para desvincular envie o campo nulo com permissão de estorno. |

Contas e títulos sem loja exigem acesso a todos os estabelecimentos. A baixa e a transferência exigem o mesmo escopo de loja nas duas pontas. Ao pagar uma compra, escolha uma conta do estabelecimento que recebeu os produtos. A conta do tipo caixa representa um saldo financeiro. As sessões do PDV registram a conferência por operador.

### Baixa e estorno

Exemplo de corpo para POST `financial-installments/{id}/settle` de uma conta a pagar. Substitua os dois identificadores por UUIDs v7 do ambiente.

```json
{
  "id": "<operação>",
  "accountId": "<conta>",
  "amount": "1000.00",
  "interest": "30.00",
  "fine": "20.00",
  "discount": "10.00",
  "fee": "0.00"
}
```

A parcela baixa R$ 1.000 de principal e o banco registra saída de R$ 1.040. A tarifa aumenta o desembolso ou reduz a entrada. Omitir `amount` liquida o principal restante. Para repetir uma baixa, lançamento ou transferência após perda de resposta, use o mesmo `id` e corpo. Para estornar, use outro UUID estável no corpo do estorno. Uma conciliação ativa bloqueia o estorno. O cancelamento de título manual exige POST `financial-titles/{id}/cancel` com `reason`. Cancele uma compra pelo recebimento, depois de estornar as baixas.

A importação OFX aceita um extrato por requisição, até 5.000 identificadores FITID distintos. Repetir conta e FITID com a mesma data e valor preserva o registro. Dados divergentes geram conflito. A importação não altera o saldo. O leitor cobre os campos comuns de SGML e XML. Valide os formatos específicos de cada banco com amostras anonimizadas.

### Relatórios e limites

GET `reports/cash-flow` e GET `reports/dre` aceitam `dateFrom`, `dateTo` em AAAA-MM-DD e `storeId`. O período padrão é o mês corrente em São Paulo. O fluxo soma movimentos efetivos e mostra em separado as parcelas ainda abertas com vencimento no período. A projeção usa o saldo pendente no momento da consulta. Em períodos passados ela não reconstrói o que se previa naquela data.

A DRE gerencial usa a competência dos títulos manuais, movimentos avulsos e ajustes financeiros. A compra entra como estoque contra fornecedores. Transferências e principal das baixas não geram resultado novamente. Cada linha de `finance.ledger_pair` guarda um débito e um crédito pelo mesmo valor. Gatilhos protegem os pares e os movimentos contra edição e exclusão. O modelo inicial usa grupos fixos e BRL. Ainda faltam plano contábil configurável, agrupamento por `dreGroup`, fechamento por período, recorrência, renegociação e rateio por múltiplos centros. Os testes de contrato exercitam os clientes HTTP. As telas e a integração bancária real exigem validação separada.

## Vendas e PDV

A migration `Sales` cria `sales.sale`, `sales.cash_session` e `sales.sale_return` com chaves compostas e RLS forçado. Também acrescenta a origem da venda no financeiro. Use os privilégios listados no início deste arquivo. As rotas a seguir usam o prefixo `/v1`.

### Configuração de uma loja para testes

1. Crie uma conta financeira do tipo `cash` vinculada ao estabelecimento. Cadastre uma forma de pagamento `cash` com `allowsChange=true`. O dinheiro entra na conta da sessão aberta pelo operador.
2. Para Pix, cadastre uma conta bancária e associe seu UUID a `financialAccountId` em uma forma `pix`. A API registra a informação de pagamento enviada pelo PDV. A confirmação pelo provedor ainda depende de integração.
3. Para crediário, use `store_credit` com `generatesReceivable=true` e configure `maxInstallments`. Informe o cliente na venda. A condição de recebimento a prazo também vale para boleto. Métodos com prazo de liquidação positivo geram parcelas em aberto.
4. Abra a sessão com POST `cash-sessions/open`, enviando `storeId`, `financialAccountId` e `openingAmount`. O valor inicial representa a contagem física. Para transferir o fundo inicial, informe também `fromAccountId` com a permissão de transferência. Abertura sem transferência preserva o saldo financeiro existente.

### Ciclo do pedido

| Rota | Efeito |
|---|---|
| POST `sales-orders/calculate` | Valida os itens e calcula preços, descontos, rateio e total sem persistir a venda. |
| POST `sales-orders` | Cria rascunho ou conclui diretamente com `complete=true` e pagamentos. PUT no ID substitui os itens antes da conclusão. |
| POST `sales-orders/{id}/quote` | Converte o rascunho em orçamento. |
| POST `sales-orders/{id}/confirm` | Reserva as quantidades no depósito. A edição de pedido confirmado refaz a reserva na mesma transação. |
| POST `sales-orders/{id}/complete` | Recebe `payments`, consome a reserva, registra saída, custo e recebimentos. A soma dos pagamentos precisa coincidir com a venda. |
| GET `sales-orders/{id}/print` | Retorna dados para impressão e valor por extenso. Descrição, SKU, unidade, fator, preço, quantidade e descontos vêm da venda. Custos exigem `products.view_cost`. |
| POST `sales-orders/{id}/cancel` | Exige `reason`. Libera reservas ou reverte uma venda concluída sem devolução. Uma baixa posterior precisa ser estornada antes. Conciliação bancária e caixa fechado impedem o estorno automático. |
| POST `sales-orders/{id}/returns` | Para venda liquidada, informe UUID v7 em `id`, motivo em `reason` e `items` com `saleItemId` e `quantity`. O reembolso é em dinheiro no caixa aberto, com retorno ao estoque disponível. GET na mesma rota lista as devoluções. |

O desconto geral é rateado pelo valor líquido dos itens. Redução do preço de referência ou desconto acima de 10% exige `sales.discount_override`. O percentual de comissão da linha é informado por quem tem `sales.view_all`. O relatório GET `reports/commissions` usa o líquido dos itens após devoluções e libera a comissão proporcionalmente ao principal recebido. O período é o da emissão da venda, com a posição atual das baixas. A DRE incorpora o custo das mercadorias vendidas, o estorno desse custo e as devoluções.

### Exemplo de venda mista

Substitua os identificadores pelos UUIDs de teste. Com preço de R$ 20 por unidade, o cliente entrega R$ 50 em espécie e paga R$ 40 por Pix. O caixa registra R$ 20 líquidos, com troco de R$ 30. O banco recebe R$ 40 se a tarifa for zero.

```json
{
  "id": "<uuid-v7-da-venda>",
  "channel": "mobile",
  "storeId": "<loja>",
  "complete": true,
  "items": [
    { "productId": "<produto>", "quantity": "3.0000", "unitPrice": "20.00" }
  ],
  "payments": [
    { "paymentMethodId": "<dinheiro>", "amount": "20.00", "receivedAmount": "50.00" },
    { "paymentMethodId": "<pix>", "amount": "40.00" }
  ]
}
```

### Caixa, sincronização e limites

- GET `cash-sessions/current?storeId=...` localiza a sessão do operador. GET `cash-sessions/{id}/summary` resume pagamentos e valor esperado. POST `supply` ou `withdrawal` no ID movimenta o caixa com `amount` e UUID v7 opcional em `id` para repetição segura. POST `close` compara `closingAmountDeclared` com o esperado. Diferenças ficam registradas para apuração.
- Mobile e desktop podem acrescentar `offlineAt` com fuso ao POST de conclusão direta. O UUID v7 da venda é obrigatório nesse caso. Mesmo operador, UUID e conteúdo retornam a venda atual sem nova saída ou cobrança. Conteúdo divergente retorna 409. Venda em espécie anterior à abertura atual ou sem turno aberto retorna 409 `cash_session_review`. Preserve a pendência no dispositivo para conferência. Não altere o horário nem crie um segundo UUID para forçar a entrada.
- O feed inclui `sales_order` e `cash_session` conforme loja, operador e permissões. O escopo de cursor mudou. Em 410, reinicialize o espelho e preserve a fila local. A validação usa os clientes HTTP de desktop, web e mobile em ambiente local. A operação das telas, do SQLite e da fila completa com o aparelho desconectado ainda requer testes de ponta a ponta.
- A devolução parcial usa o líquido proporcional e o custo original. Para itens rastreados, devolva a linha inteira com seus lotes ou séries. Frete e despesas adicionais ficam fora do reembolso. Ainda faltam troca com crédito, devolução para quarentena, entrega fracionada, regularização assistida de vendas tardias, aprovação delegada de desconto, fechamento de comissão, conciliação de cartões e integração fiscal. O comprovante é comercial.

## Ordens de serviço

A migration `Services` cria quatro tabelas no schema `service` e duas no catálogo, com RLS por empresa. Aplique também os privilégios acima. A API filtra as lojas permitidas. Sem `service_orders.view_all`, o usuário vê as ordens em que é atendente ou técnico responsável.

### Da entrada à entrega

Envie POST `/v1/service-orders` com os IDs do cliente e da loja. O exemplo usa identificadores ilustrativos. Substitua os IDs de cadastro pelos da empresa e gere um UUID v7 por OS.

```json
{
  "id": "019b07c1-35be-7219-b3b0-f97729bed063",
  "storeId": "019b07c1-35be-7219-b3b0-f97729bed064",
  "customerId": "019b07c1-35be-7219-b3b0-f97729bed065",
  "reportedIssue": "Notebook desliga depois de alguns minutos",
  "equipments": [
    { "equipmentType": "Notebook", "serialNumber": "NB-83", "accessories": "Carregador" }
  ]
}
```

Use GET na coleção, em `/board` para o quadro ou em `/{id}` para o detalhe. As ações abaixo são relativas a `/v1/service-orders/{id}`.

| Ação | Efeito |
| --- | --- |
| POST `assign` | Valida `technicianId` na empresa e na loja. Mantém os responsáveis definidos explicitamente por item. |
| POST `status` com `diagnosing` | Inicia o diagnóstico. PUT na ordem substitui o cadastro enquanto aberta ou em diagnóstico. |
| PUT `items` ou `equipments` | Substitui a coleção completa. Para cada peça ou serviço, envie `productId` e `quantity`. Informe variação, embalagem, lotes e técnico quando aplicáveis. Alterar um orçamento aprovado libera a reserva e exige novo aceite. |
| POST `status` com `awaiting_approval` | Registra a versão do orçamento. Consulte GET `quotes` para recuperar o histórico. |
| POST `approval` | Envie `approved`, `revision`, `approvedByName` e `channel`. O aceite reserva peças. A recusa fica registrada sem reserva. |
| POST `status` com `in_progress` | Inicia o trabalho. A OS sem orçamento pode ir direto da abertura ou diagnóstico para execução, reservando as peças nesse momento. Use `awaiting_parts` para pausar e `in_progress` para retomar. |
| POST `complete` | Registra `diagnosis` e `solution`, baixa as peças e inicia a garantia. Atualize os itens antes desta etapa. |
| POST `deliver` | Para total positivo, gera a venda e o financeiro com `payments` ou `paymentTermId`. A entrega não repete a baixa de estoque. Total zero dispensa cobrança. |
| POST `cancel` | Antes da entrega, exige `reason` e libera a reserva ou reverte a baixa da conclusão. |

### Histórico e documentos

- GET `/v1/service-assets?customerId=...` localiza os bens. Reutilize `assetId` no atendimento seguinte. Consulte GET `/v1/service-assets/{assetId}/history`. Veículos aceitam placa e quilometragem. Não envie senhas de equipamentos.
- Para retorno em garantia, informe `warrantyOf` com a OS entregue do mesmo cliente e bem, dentro da vigência. O prazo operacional padrão é de 30 dias a partir da conclusão. Configure `warrantyDays` ou use zero para desativar o cálculo. O vínculo não zera o preço automaticamente.
- Configure perguntas em `/v1/service-order-questions` e termos em `/v1/contract-templates` com `kind=service_order`. A ordem guarda cópias do questionário e do contrato. GET `/print` no ID da OS prepara a impressão sem notas internas ou custos. O modelo aceita, por exemplo, `{{cliente.nome}}`, `{{os.codigo}}` e `{{os.total}}`.
- POST `/attachments` e PUT `/signature` no ID da OS recebem formulário multipart com `file` PNG ou JPEG de até 5.000.000 bytes. A assinatura é uma imagem vinculada à revisão. GET `/attachments` lista os registros e GET `/attachments/{id}` recupera o arquivo.
- GET `/v1/reports/technician-commissions` usa `dateFrom` e `dateTo` pela entrega e apura comissão proporcional ao recebimento. O relatório de vendedores exclui vendas de OS.

### Sincronização

Na abertura offline, envie `offlineAt` com fuso e preserve o UUID da ordem. Repetir o mesmo pedido com o mesmo operador retorna a ordem existente. Alterar o conteúdo com o mesmo ID retorna 409. Em cada ação offline, envie outro UUID v7 estável em `id`, a `revision` conhecida e `offlineAt`. A operação exige `service_orders.offline`.

Se a central já cancelou ou entregou a OS ou a revisão divergir, a ação tardia fica disponível para conferência com HTTP 202 e `reconciliationRequired=true`. Não marque a ação como aplicada. A conferência usa GET `/v1/service-orders/{id}/conflicts` com `service_orders.audit`. A pendência não movimenta estoque nem gera cobranças.

O feed inclui `service_order` e `service_order_question`. Em 410, reconstrua o espelho preservando a fila local. Após reatribuição, remova do espelho a OS que perder visibilidade. Ainda faltam a resolução assistida de conflitos, os testes completos nos aparelhos desconectados e a emissão fiscal.

## Fundação fiscal

O motor C# começa com banco novo e funciona sem Lazarus, ACBr ou importação de dados do emissor anterior. A migration `FiscalFoundation` cria quatro tabelas com RLS forçado por tenant e empresa. A API verifica a permissão e o acesso à loja antes de cada operação. Execute os GRANTs do início deste documento.

**Simulação local por padrão.** As reservas servem aos testes do novo motor. O adaptador opcional gera XML 4.00 com ambiente de homologação. A transmissão à SEFAZ exige enfileiramento explícito e Worker de homologação habilitado. Use dados sintéticos.

### Estabelecimento

Use a base `/v1/fiscal/establishments/{storeId}`. O GET exige `fiscal.read` e retorna perfil, metadados do certificado e séries. O PUT exige `fiscal.manage`. Na criação envie `revision=0`. Nas edições envie a revisão devolvida pela API. Uma revisão antiga retorna 409.

Exemplo de corpo do PUT com CNPJ fictício. Substitua pelo CNPJ sem máscara do estabelecimento de teste, com a mesma raiz da empresa cadastrada.

```json
{
  "cnpj": "11222333000181",
  "state": "SP",
  "municipality": "3550308",
  "regime": "simples_nacional",
  "stateRegistration": null,
  "municipalRegistration": null,
  "serviceProvider": "national",
  "revision": 0
}
```

O perfil aceita `mei` e `simples_nacional`. O CNPJ fica fixo e identifica uma única loja na empresa. O município passa por validação de formato. Ainda falta conferir código, UF, inscrições e regime com o cadastro oficial e a competência. Para NFS-e, `national` registra a escolha do provedor. A numeração da DPS será tratada no adaptador próprio.

### Certificado de testes

Defina `Fiscal__KeyDirectory` com um caminho absoluto para um diretório existente e exclusivo do serviço. A ausência dessa configuração bloqueia o envio com 503. O Data Protection usa esse diretório para persistir as chaves. Restrinja o acesso, proteja as chaves em repouso e mantenha cópia recuperável separada do banco. A configuração atual não cifra os arquivos de chaves por conta própria. Perder o diretório impede recuperar os certificados armazenados.

PUT `/certificate` exige `fiscal.manage`. Envie multipart com `file` PKCS#12, `password` e Content-Length total de até 1 MiB. Desabilite captura do corpo no proxy e na telemetria. A API verifica chave privada RSA, validade, uso de assinatura quando declarado e correspondência exata do CNPJ no SAN. O material é reexportado, protegido por tenant, empresa, loja e CNPJ e substituído na mesma transação. A API não persiste a senha. A consulta só expõe impressão digital SHA-256 e datas de validade. A auditoria registra metadados.

O teste usa certificado autoassinado gerado em memória. A importação ainda não comprova cadeia ICP-Brasil, revogação ou política A1. Antes de usar certificados reais, implementar essas verificações e testar a restauração, a renovação e a assinatura em x64 e ARM64.

### Numeração de teste

- POST `/series` exige `fiscal.manage`. Exemplo para a central — `{"environment":"homologation","model":55,"series":1}`. Os modelos 55 e 65 têm contadores independentes. A faixa de teste adotada é 1 a 889 para séries. Produção está bloqueada também no banco.
- Para dedicar uma série do modelo 65 ao caixa offline, acrescente `terminalId` UUID v7. A API recusa reservas centrais nessa série e aceita números do terminal pela rota de contingência do modelo 65 em SP.
- POST `/series/{id}/reservations` exige `fiscal.issue` e recebe `documentId` UUID v7 estável. A primeira reserva retorna 201. A repetição na mesma série devolve 200 com o número original. A troca de série para o mesmo documento retorna 409. A sequência começa em 1 e não reinicia ao atingir o limite.
- A API serializa as escritas fiscais por estabelecimento dentro da transação PostgreSQL. O registro da reserva, o contador e a auditoria são confirmados juntos. Uma reserva guarda a revisão do perfil. A simulação de documentos usa essas reservas e conserva a memória tributária de cada item.

## Simulação tributária por item

A migration `TaxDetermination` cria `tax.rule_version` e `tax.calculation_item`. Aplique os privilégios do início do documento. Ambas usam RLS forçado. A conta da API tem apenas leitura e inserção nas tabelas. As escritas entram na auditoria da empresa. O perfil fiscal e o produto ou serviço devem existir na loja ou no catálogo da empresa.

**Uso interno com parâmetros de teste.** A simulação não gera lançamentos, reservas fiscais ou documentos. Não há alíquotas legais predefinidas. Os códigos e percentuais abaixo são fictícios e servem apenas para reproduzir a aritmética.

Todas as rotas usam a base `/v1/fiscal/establishments/{storeId}/tax`.

| Método e rota | Permissão | Resultado |
|---|---|---|
| POST `/rules` | `fiscal.manage` | Publica uma versão de teste com referência e vigência |
| GET `/rules` | `fiscal.read` | Lista as versões, incluindo futuras e encerradas |
| POST `/compare?compareTo=2027-01-01` | `fiscal.read` | Compara o mesmo item em duas competências sem gravar |
| POST `/simulate` | `fiscal.read` | Calcula sem gravar |
| POST `/calculations` | `fiscal.issue` | Calcula e guarda a memória de simulação |
| GET `/calculations/{id}` | `fiscal.read` | Lê os dados guardados, sem recalcular |

### Publicação de versões

Para evitar edições concorrentes, envie `POST /rules?expectedVersion=0` ao criar um cenário e use o número da última versão ao publicar a próxima. Sob o bloqueio transacional do estabelecimento a API compara esse número com o da versão mais recente do cenário, inclusive futura ou encerrada. Se houver divergência, retorna 409 com `stale_tax_rule`. Recarregue e revise os parâmetros. Clientes anteriores podem omitir a pré-condição. A validação de datas continua obrigatória.

Exemplo de POST `/rules` para um perfil de teste MEI em SP.

```json
{
  "scenario": {
    "regime": "mei",
    "state": "SP",
    "destination": "SP",
    "operation": "sale",
    "recipient": "consumer",
    "classification": "19059090",
    "origin": 0,
    "cest": null,
    "municipality": null
  },
  "validFrom": "2026-01-01",
  "validUntil": null,
  "reference": "Teste aritmético sem valor fiscal",
  "cfop": "5102",
  "components": [
    { "tax": "pis", "code": "99", "rate": 5, "reduction": 10, "includeFreight": true }
  ]
}
```

A correspondência é exata. Os valores nulos também participam da chave. A operação `sale` utiliza NCM, origem e CEST do produto. Na operação `service`, use o código cadastrado em `serviceCode` como classificação, informe o município do cenário com sete dígitos e omita CFOP, origem e CEST. Os destinatários previstos são `consumer` e `taxpayer`. Para venda de mercadorias há também `exempt` para contribuinte isento de inscrição.

Publique em ordem cronológica para o mesmo cenário. O início inclui a data e o fim a exclui. Uma nova versão sucede uma regra aberta no dia de início da nova versão. Se houver fim explícito, a versão seguinte só pode começar nessa data ou depois dela. Sobreposição ou início repetido retorna 409. O término da versão mais recente não reativa a anterior.

### Cálculo e histórico

Exemplo de POST `/simulate` ou `/calculations`. Substitua `productId` pelo ID do produto de teste com a classificação acima. Use um UUID v7 por item em `id`. O campo opcional `variantId` seleciona uma variação. Sem ele, o sistema usa a padrão.

```json
{
  "id": "019b07c1-35be-7219-b3b0-f97729bed081",
  "productId": "019b07c1-35be-7219-b3b0-f97729bed082",
  "competence": "2026-12-31",
  "operation": "sale",
  "destination": "SP",
  "recipient": "consumer",
  "amounts": { "quantity": 10, "unitPrice": 10, "discount": 5, "freight": 2 }
}
```

O algoritmo `ad-valorem-v1` arredonda o bruto do item, subtrai o desconto e inclui frete apenas nos componentes configurados. Calcula a dedução percentual, subtrai a dedução e aplica a alíquota à base. Bruto, dedução e resultado usam duas casas decimais com empate afastado de zero. No exemplo, o bruto é 100,00. Após desconto e frete restam 97,00. A dedução de 9,70 leva à base de 87,30 e o resultado arredondado é 4,37.

O primeiro registro responde 201. Repetir o mesmo conteúdo e ID devolve 200 com o retrato original. Mudar a entrada mantendo o ID gera 409. A memória preserva perfil fiscal e revisão, classificação, descrição, unidade, variação, parâmetros, versão e resultados. A competência seleciona a regra. Para uma nova simulação, o perfil e o catálogo são os atuais. Para consultar um cálculo anterior, use seu ID.

Sem regra vigente ou classificação suficiente, a resposta 422 identifica o item, o campo e o motivo. Confira a situação da regra antes de reenviar. Nenhum componente é calculado implicitamente.

### Diagnóstico de cobertura do catálogo

`GET /tax/coverage?from=2027-01-01&to=2027-03-31&destination=SP&recipient=consumer` na rota do estabelecimento. Exige fiscal.read e products.read. Intervalo inclusivo de 1 a 366 dias. O cenário usa venda, perfil atual do emitente, destino e destinatário. O denominador inclui todos os produtos ativos da empresa, exceto serviços, sem o limite de seleção do lote. A consulta lê as regras da loja e percorre o catálogo a cada página. Catálogo vazio retorna percent nulo.

O numerador exige NCM de oito dígitos, CEST de sete quando informado, origem válida, unidade existente, variação padrão ativa e regra exata durante todo o intervalo. A versão seguinte encerra sua antecessora aberta. O fim explícito é exclusivo. A lista mostra a primeira pendência de cada produto. missingFrom e missingThrough delimitam a primeira falta de vigência dentro da consulta. nextStart informa a próxima data cadastrada quando houver. different_cest indica que existem regras para a mesma classificação e origem com outro CEST. Não verifica tabelas legais nem decide qual código deve ser usado.

Parâmetros opcionais: q busca nome, SKU, NCM ou CEST. status aceita pending para todas as pendências ou uma chave de counts. page começa em zero, com 25 itens por página. matched e more refletem os filtros da lista. total, covered, percent e counts permanecem relativos ao catálogo completo.

#### Correções pelo diagnóstico

O resumo expiring e o filtro status=expiring consideram produtos cobertos no intervalo que ficarão sem regra nos 30 dias seguintes à data final. expiresOn é o primeiro dia descoberto. Versões contíguas mantêm a cobertura. O retorno inclui o perfil fiscal mínimo e as últimas regras necessárias para renovar os cenários da página.

- `POST /tax/coverage/{id}/classification` recebe productVersion (version da linha), ncm, cest (sete dígitos ou null explícito) e origin (0 a 8). Exige fiscal.read, products.read e products.update. Atualiza somente os três campos no produto da empresa. O interceptor registra os valores anteriores e novos na revisão e publica a alteração no fluxo de sincronização.
- `POST /tax/coverage/{id}/rules` recebe productVersion, expectedVersion e policy com o contrato de publicação. Exige fiscal.read, products.read e fiscal.manage. O servidor confere a classificação do produto e a versão do cenário antes de publicar. O registro imutável da regra é referenciado na auditoria. O efeito vale para o cenário inteiro naquele estabelecimento.

Conflitos de produto ou regra retornam 409. Consulte novamente o diagnóstico antes de confirmar. O histórico de versões aceita apenas acréscimos cronológicos. Não há inserção retroativa antes de uma versão futura.

#### Correção de classificações em lote

`POST /tax/coverage/classifications` sob o estabelecimento exige fiscal.read, products.read e products.update. O corpo é uma lista de 1 a 100 produtos distintos. Use o campo version de cada linha do diagnóstico como productVersion. Exemplo fictício de remoção explícita do CEST.

```json
[
  {
    "productId": "019b07c1-35be-7219-b3b0-f97729bed082",
    "classification": { "productVersion": 45, "ncm": "19059090", "cest": null, "origin": 0 }
  }
]
```

Envie a classificação final completa de cada item. A API verifica todas as versões sob o bloqueio do catálogo da empresa antes de alterar os produtos. Formato inválido ou duplicação retorna 422, produto indisponível retorna 404 e divergência de versão retorna 409 com stale_product e productIds. Nessas condições nenhum item é gravado. O sucesso retorna updated e unchanged. Produtos sem alteração não geram escrita. A mesma transação mantém uma revisão com os valores anteriores e novos e as mudanças para sincronização. A regra tributária e os cálculos anteriores não são alterados.

### Simulação de vendas em lote

`POST /tax/batch` sob a rota do estabelecimento exige fiscal.read e products.read. O exemplo usa um identificador fictício.

```json
{
  "from": "2026-12-31", "to": "2027-01-01",
  "destination": "SP", "recipient": "consumer",
  "allProducts": false,
  "items": [{"productId": "019b07c1-35be-7219-b3b0-f97729bed082", "quantity": 2.5}]
}
```

Com allProducts verdadeiro envie items vazio. O servidor aplica uma unidade a cada produto ativo da empresa, excluindo serviços. Acima de 1.000 produtos retorna 422 sem truncar. A seleção explícita aceita até 1.000 IDs distintos e quantidade positiva com até quatro casas decimais. Usa o mesmo cadastro e preço de venda nas duas datas, variação padrão e nenhum adicional. A competência final deve ser posterior à inicial. Não cria cálculos ou documentos.

O retorno contém report e revision. Cada linha soma os componentes parametrizados após o arredondamento de cada tributo. A diferença é a soma final menos a inicial. Somente linhas com regra válida nas duas datas compõem os totais. Valores ausentes não equivalem a zero. Cobertura indica regra encontrada, sem atestar completude ou validade fiscal. Os valores simulados não representam necessariamente imposto a recolher.

Repita o POST com o mesmo corpo e parâmetros de consulta format (pdf ou xlsx) e revision recebida. Uma alteração do resultado gera 409 com batch_changed. A planilha preserva nomes completos e o PDF abrevia nomes e SKUs longos.

#### Impacto por tributo no lote

Cada valor disponível em before ou after contém components, um mapa de tributo para valor simulado já arredondado por item. A chave com valor zero indica presença do tributo. A ausência da chave indica que a regra não inclui o componente. Quando uma competência não tem regra, o produto inteiro fica fora do consolidado.

Em report.impacts, retained, added e removed contam produtos com o componente nas duas datas, apenas na final ou apenas na inicial. A contribuição de cada tributo é a soma final menos a soma inicial nos produtos comparáveis. Assim, uma inclusão contribui com o valor final e uma remoção com o valor inicial negativo. A soma das contribuições confere com report.delta. A contribuição mede a variação da soma configurada, sem atribuir alíquota zero a um tributo ausente.

### Consulta da memória gravada

Rotas sob a mesma base fiscal de tributos, com fiscal.read e isolamento por estabelecimento.

- `GET /calculations` retorna até 20 registros em `items` com createdAt e snapshot, do mais recente ao mais antigo. Use page a partir de zero e more para avançar. Filtros opcionais combináveis incluem q (trecho do nome ou SKU arquivado), from e to (competências inclusivas) e tax (identificador do componente).
- `GET /calculations/{id}/compare/{other}` compara os resultados gravados sem consultar o catálogo ou as regras atuais. A diferença é o segundo resultado menos o primeiro. Não pressupõe itens, quantidades ou condições iguais.
- `GET /calculations/{id}/export?format=pdf` ou `format=xlsx` baixa uma memória individual sem valor fiscal. O PDF usa fontes padrão com caracteres ocidentais. A planilha mantém texto Unicode, códigos como texto e valores decimais como números.

### Comparação de vigências

Envie o corpo de `/simulate` para `POST /compare?compareTo=2027-01-01`, usando o exemplo com competência inicial em 2026-12-31. Cadastre primeiro regras sintéticas que cubram ambas as datas. O parâmetro compareTo deve ser posterior à competência inicial. O perfil do emitente, o cadastro atual do item e os valores de entrada são os mesmos nos dois cálculos. A consulta varia somente a data de seleção das regras. Ela não reconstrói mudanças históricas do cadastro nem simula uma troca de regime.

A resposta inclui as políticas e versões em `beforeRule` e `afterRule`. A lista `changes` vem em ordem de identificador do tributo. Cada linha apresenta os dois resultados e as diferenças de base e valor, calculadas como resultado posterior menos anterior após arredondar cada cenário. Por exemplo, 8,73 menos 4,37 resulta em 4,36. O estado `changed` ou `unchanged` compara os resultados do componente. Para `added` ou `removed`, o lado ausente e as diferenças são nulos. IBS estadual, IBS municipal e CBS aparecem separadamente quando configurados.

Uma regra posterior expirada gera 422 com `tax_rule_missing` e campo `compareTo`. Não há retorno à versão anterior, gravação de memória, emissão de documento ou validação de alíquotas legais.

### Limites e homologação

O cálculo percentual simples aceita identificadores `icms`, `ipi`, `pis`, `cofins`, `iss`, `ibs_state`, `ibs_city` e `cbs`. Para IBS e CBS, informe também `taxClass` com seis dígitos. A validação estrutural não comprova a combinação fiscal dos códigos. A API não verifica se a lista de tributos está completa.

Ainda faltam a homologação por operação, a validação das tabelas oficiais por vigência, as fórmulas específicas de ST, FCP, DIFAL, retenções e IS, as devoluções, os regimes de transição e a integração com a emissão. Consulte o [plano de determinação tributária](../../docs/architecture/16-tax.md), o [Portal da NF-e](https://www.nfe.fazenda.gov.br/portal/principal.aspx) e a [documentação da NFS-e](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/documentacao-atual).

## Ciclo de documentos em simulação local

A migration `LocalIssuance` cria `simulation.document` e `simulation.document_event`. Use os GRANTs acima. O perfil de aplicação pode acrescentar eventos e atualizar apenas o estado, a revisão, o XML, seu resumo e o protocolo. O retrato inicial e o histórico ficam preservados.

**Use somente dados e certificados de teste.** Todos os resultados trazem contexto de simulação. Na ação genérica `sign` sem o campo opcional `nfe`, o arquivo contém um envelope próprio `Simulation` com marca `TEST_ONLY` e o retrato JSON assinado. Ele não segue os leiautes oficiais de NF-e, NFC-e ou NFS-e. Os protocolos começam por `SIM-` e não têm valor fiscal. Não há conexão com autorizadores externos.

### Preparar a solicitação

Use a base `/v1/fiscal/establishments/{storeId}/simulation/documents`. Cadastre o perfil do estabelecimento e as regras tributárias dos itens. Para mercadorias, crie uma série central de teste. Para a assinatura, importe o certificado sintético conforme a seção de certificados.

POST na coleção exige `fiscal.issue`. Substitua os identificadores abaixo por UUIDs da empresa de teste. Gere um novo UUID v7 para o documento e guarde-o antes de enviar.

```json
{
  "id": "019b07c1-35be-7219-b3b0-f97729bed091",
  "model": "65",
  "saleId": "019b07c1-35be-7219-b3b0-f97729bed092",
  "seriesId": "019b07c1-35be-7219-b3b0-f97729bed093",
  "destination": "SP",
  "recipient": "consumer"
}
```

- Informe exatamente uma origem, `saleId` da venda concluída ou `serviceOrderId` da OS entregue e faturada. Ambas resolvem a mesma venda. A API não repete movimentos financeiros ou de estoque.
- Modelos `"55"` e `"65"` incluem apenas as mercadorias. Para serviços use `"nfse"`, remova `seriesId` e informe `municipality` com sete dígitos e provedor nacional no perfil. O simulador não reserva numeração de DPS. É possível emitir uma simulação de mercadorias e outra de serviços para uma venda mista.
- A competência é a data da venda. Descrição, quantidade, preço e descontos vêm dos itens vendidos. O cálculo usa a classificação e o perfil disponíveis ao solicitar a simulação, com a regra vigente na competência. Alterações posteriores não modificam o retrato. O frete é rateado entre mercadorias pelo valor líquido. Despesas adicionais são aceitas apenas no adaptador de teste do modelo 55. Devoluções e frete em venda exclusiva de serviços estão fora deste fluxo.
- A reserva de número, a gravação dos cálculos e o primeiro evento fazem parte da mesma transação. Uma falha desfaz as novas gravações. Uma reserva anterior compatível é reutilizada. Em reenvio, preserve o ID e o conteúdo para recuperar o estado sem duplicar documentos. A primeira resposta é 201 e a repetição é 200. Outro documento ativo para a mesma venda e categoria retorna 409.

### Operar e recuperar

GET na coleção lista até 100 documentos recentes e aceita `?status=uncertain` ou outro estado. GET `/{id}` recupera o retrato e o histórico. GET `/{id}/xml` devolve o arquivo após conferir seu SHA-256. Consultas exigem `fiscal.read`.

Use POST `/{id}/events` com um novo UUID v7 em `id` para cada ação. Por exemplo, envie `{"id":"019b07c1-35be-7219-b3b0-f97729bed094","action":"sign"}`. Repita com o mesmo usuário, ID e conteúdo em caso de perda da resposta HTTP. Ações exigem `fiscal.issue`, exceto `cancel` e `abandon`, que exigem `fiscal.manage`.

| Estado atual | Ação | Resultado |
|---|---|---|
| requested | sign sem nfe | Assina a simulação com RSA-SHA256 e grava o XML em queued |
| requested | sign com nfe | Assina o leiaute 4.00, valida o XSD e a assinatura e grava o XML em validated |
| queued | submit | Simula autorização e registra protocolo em authorized |
| queued | reject | Exige reason e registra rejected |
| queued | lose_response | Simula aceite com perda da resposta e registra uncertain |
| uncertain | lookup | Recupera o protocolo simulado em authorized sem novo envio |
| authorized | cancel | Exige reason e registra cancelled, preservando arquivo e protocolo |
| requested, queued ou validated | abandon | Exige reason e registra abandoned |

A simulação de perda pressupõe que houve aceite. O estado uncertain impede reenvio, abandono e cancelamento até a consulta. Após rejeição, cancelamento ou abandono, uma nova simulação recebe outro ID e, para mercadorias, outro número. O estado queued é persistido e o avanço é manual.

Para homologação externa ainda faltam validação tributária por cenário, validação da cadeia e política do certificado, teste real do Worker com os autorizadores, eventos oficiais e integração offline nos aparelhos. Para serviços, use a rota específica de DPS descrita na seção de NFS-e Nacional para gerar a declaração no leiaute 1.02.

### NF-e e NFC-e 4.00 com validação local

Para testar a geração de XML dos modelos 55 e 65, inclua o campo `nfe` no POST de solicitação descrito acima. O campo faz parte da solicitação original. Preserve o mesmo conteúdo nos reenvios. O exemplo abaixo mostra o trecho que deve ser acrescentado para o modelo 55.

```json
{
  "nfe": {
    "issuerAddress": {
      "name": "Rua Teste", "number": "1", "district": "Centro",
      "city": "Sao Paulo", "municipality": "3550308", "zip": "01001000"
    },
    "customerAddress": {
      "name": "Rua Exemplo", "number": "2", "district": "Centro",
      "city": "Sao Paulo", "municipality": "3550308", "zip": "01001000"
    }
  }
}
```

O modelo 55 exige CPF ou CNPJ válido no retrato da venda e endereço do destinatário. O modelo 65 admite consumidor sem identificação se o endereço do cliente também for omitido. A NFC-e inclui URL de consulta e conteúdo do QR Code versão 3 de homologação da UF emitente.

O cenário implementado é restrito a estes dados de teste.

- Perfil MEI ou Simples Nacional em qualquer uma das 27 UFs, CNPJ numérico, inscrição estadual e município correspondente ao endereço. A série é central e o ambiente é sempre `tpAmb=2`.
- Venda presencial no canal `counter`, com data da solicitação no fuso local igual à data da venda. Apenas mercadorias com fator de embalagem 1 e preço positivo. O modelo 65 permanece restrito à operação interna com consumidor final, sem CNPJ, frete ou despesas adicionais. Dinheiro, PIX e cartões podem ser combinados conforme a seção seguinte. OS e vendas offline ficam fora deste adaptador.
- Regra sintética com ICMS, PIS e COFINS a zero e sem deduções. O grupo de ICMS admite CSOSN 102, 103, 300, 400 ou 500. PIS e COFINS admitem CST de 04 a 09. O grupo de IBS e CBS é opcional na simulação. O enquadramento tributário deve ser validado pelo responsável fiscal antes de qualquer uso real.

Envie o evento `sign` no ID. A API utiliza o número reservado, o código numérico gerado na solicitação, os valores do retrato, os dados de classificação e o certificado de teste do estabelecimento. O adaptador gera a chave de 44 dígitos com módulo 11 e assina `infNFe` por referência ao ID. RSA-SHA1 e SHA-1 ficam restritos à assinatura do XML e à assinatura do QR Code v3 offline. O resumo do arquivo armazenado continua em SHA-256.

O adaptador carrega os XSD incorporados ao [Unimake.DFe 20261214.1700.25](https://www.nuget.org/packages/Unimake.DFe/20261214.1700.25) sem resolver recursos externos. A montagem do XML usa LINQ to XML e a assinatura usa SignedXml do .NET. A verificação criptográfica é repetida sobre a serialização final. Os testes usam certificado sintético e verificam que alterar o valor total invalida a assinatura.

- Em caso de sucesso, GET `/{id}/xml` retorna o arquivo. O estado `validated` indica apenas validação estrutural e criptográfica local. O evento `submit` é bloqueado e não há protocolo de autorização.
- Um erro XSD devolve 422 `nfe_schema_invalid` sem publicar o arquivo. O documento permanece em `requested`. Se for necessário corrigir a solicitação original, use `abandon` com motivo e crie outra solicitação com novo UUID. A reserva anterior permanece no histórico.

Consulte os [esquemas do Portal Nacional](https://www.nfe.fazenda.gov.br/portal/listaConteudo.aspx?tipoConteudo=BMPFMBoln3w%3D) e os [endereços da SEFAZ-SP](https://portal.fazenda.sp.gov.br/servicos/nfce/Paginas/WebServices.aspx) ao atualizar a versão.

### Cobertura territorial e pagamentos do XML

A UF do perfil define o prefixo da chave, o campo `cUF` e a UF do emitente. A UF do destinatário vem de `destination`. O município do emitente deve coincidir com o do perfil. O adaptador confere o formato e o prefixo de UF dos códigos municipais de sete dígitos. A existência de cada município e a correspondência entre CEP e logradouro continuam pendentes. Consulte a [tabela de códigos do IBGE](https://www.ibge.gov.br/explica/codigos-dos-municipios.php).

A data de emissão é calculada no fuso do emitente. O adaptador diferencia o oeste do Amazonas e Fernando de Noronha. A API comercial ainda usa São Paulo como data padrão. Perto da meia-noite, informe a data local correta em `issueDate` ao criar a venda. O erro 422 `unsupported_nfe_issueDate` evita reservar um número quando a data da venda diverge da solicitação local.

Para o modelo 65, as URLs de consulta e QR Code de homologação vêm dos recursos por UF do Unimake.DFe, com o endereço curto já utilizado em SP. Os testes assinam e validam localmente os modelos 55 e 65 nas 27 UFs com dados sintéticos. Não acessam os portais. Confira a disponibilidade e as regras estaduais antes da homologação externa.

### Informações complementares de pagamento

Use a coleção `payments` da venda concluída para obter os IDs. No POST da solicitação fiscal, adicione `payments` dentro de `nfe`, ao lado de `issuerAddress`. Cada `paymentId` identifica a linha paga na venda e é diferente de `paymentMethodId`, que identifica o cadastro do meio. A ordem dos complementos é livre. Os valores, as parcelas, a autorização e a bandeira vêm da venda.

| Tipo na venda | Dados adicionais em nfe.payments | XML de teste |
|---|---|---|
| cash | Omitir a linha | 01 com valor recebido e troco no grupo de pagamentos |
| pix | pixType static | 20 |
| pix | pixType dynamic e integration | 17 |
| credit_card | integration | 03, com indPag igual a 1 quando parcelado |
| debit_card | integration | 04 |

Exemplo dos complementos para uma venda com dinheiro, PIX estático e cartão de crédito integrado. Substitua os IDs e o CNPJ pelos dados sintéticos do seu cenário.

```json
{
  "payments": [
    { "paymentId": "019b07c1-35be-7219-b3b0-f97729bed101", "pixType": "static" },
    { "paymentId": "019b07c1-35be-7219-b3b0-f97729bed102", "integration": 1, "acquirerCnpj": "11222333000181" }
  ]
}
```

- Para integração 1, informe `acquirerCnpj` e registre `authorizationCode` no pagamento da venda. A integração 2 representa operação não integrada. A API nunca deduz a modalidade de PIX pelo TXID.
- Quando informada, `cardBrand` deve conter o código de dois dígitos. O adaptador não mapeia nomes comerciais. Apenas crédito admite múltiplas parcelas neste XML. O valor integral do crédito é apresentado uma vez.
- A soma recebida menos o troco deve coincidir com o total. A API rejeita complementos duplicados, faltantes ou estranhos à venda com 422 `unsupported_nfe_payment` antes da reserva. Ao corrigir dados, preserve a conciliação com a venda.
- O retrato guarda os dados de pagamento usados no XML. Solicitações anteriores sem esse grupo conservam a regra original de pagamento integral em dinheiro.

### NF-e interestadual e identificação do destinatário

No modelo 55, use `destination` para a UF do cliente e `recipient` para seu enquadramento. O documento do cliente vem do retrato da venda. O município em `nfe.customerAddress` precisa pertencer à UF indicada. Para destino diferente da origem, o XML recebe `idDest=2` e o adaptador exige CFOP iniciado por 6. Para operações internas, usa `idDest=1` e CFOP iniciado por 5.

| recipient | indIEDest | nfe.stateRegistration | nfe.finalConsumer |
|---|---|---|---|
| taxpayer | 1 | IE numérica obrigatória | Obrigatório, true ou false |
| exempt | 2 | Omitir | Obrigatório, true ou false |
| consumer | 9 | Omitir | true por padrão |

O indicador de inscrição estadual é separado do uso final da mercadoria. O teste confere a forma da IE. A situação cadastral e a admissibilidade da isenção na UF ainda precisam de verificação externa.

Exemplo de campos a combinar com o ID do documento, a venda, a série e o endereço do emitente de SP. Os valores são sintéticos.

```json
{
  "model": "55",
  "destination": "MG",
  "recipient": "taxpayer",
  "nfe": {
    "stateRegistration": "123456789",
    "finalConsumer": false,
    "freightMode": 0,
    "customerAddress": {
      "name": "Rua Teste", "number": "1", "district": "Centro",
      "city": "Belo Horizonte", "municipality": "3106200", "zip": "30110001"
    }
  }
}
```

### Frete, despesas e retenção anterior

Em operações interestaduais ou com frete positivo, informe `nfe.freightMode` de 0 a 4. O valor 9 fica reservado à venda interna sem transporte. Os valores monetários vêm da venda e não são reenviados na solicitação fiscal.

O motor distribui `freightAmount` e `otherAmount` em separado, proporcionalmente ao líquido dos itens, com arredondamento acumulado a centavos. Em dois itens de R$ 10,00, um frete de R$ 1,01 gera R$ 0,51 e R$ 0,50. Uma despesa de R$ 0,03 gera R$ 0,02 e R$ 0,01. Os itens fecham em R$ 10,53 e R$ 10,51.

Cada componente da regra declara `includeFreight`. Para calcular um item com despesa adicional, declare também `includeOther` como true ou false em cada componente. A omissão retorna 422 `tax_rule_incomplete`. A simulação por item recebe a despesa em `amounts.other`. O retrato com despesa usa `ad-valorem-v2`. Os cálculos anteriores permanecem intactos.

Para CSOSN 500, forneça `nfe.retained` com um registro por item sujeito à retenção anterior. Use o ID da linha da venda em `saleItemId`, a base em `basis`, o percentual em `rate`, o valor do substituto em `substituteAmount` e o ICMS retido em `retainedAmount`. A API verifica o vínculo e a precisão e grava os valores informados. Divergência entre a regra 500 e a presença do registro retorna 422 `retained_tax_mismatch`. O fluxo não determina a ST devida na saída.

### IBS e CBS no XML de teste

Para o cenário sintético de tributação integral, inclua juntos `ibs_state`, `ibs_city` e `cbs` em todos os itens. Use CST `000`, mesma classificação de seis dígitos, base comum, sem dedução e alíquotas com até quatro casas. O XML apresenta as parcelas estadual e municipal, a CBS e os totais somados a partir dos itens. Neste cenário os tributos já integram o preço e não são adicionados novamente ao pagamento.

Os testes locais conferem estrutura, assinatura e aritmética. A validade fiscal da classificação, as exceções por regime, a vigência das regras de transição, o DIFAL e o FCP continuam pendentes. A validação local não autoriza emissão. Consulte os [manuais e notas técnicas do Portal Nacional](https://www.nfe.fazenda.gov.br/portal/principal.aspx) antes da homologação por operação.

### Devoluções com referência por item

A migration `FiscalReturns` cria `simulation.return_document` com RLS forçado e acrescenta `invoice_snapshot` ao recebimento. Aplique também os GRANTs acima. O papel da API só consulta e insere no arquivo de devoluções.

Use `/v1/fiscal/establishments/{storeId}/simulation/returns` com o estabelecimento da operação comercial. A simulação gera NF-e modelo 55, finalidade 4, em ambiente 2. O XML passa pela assinatura A1, validação XSD e verificação local da assinatura. O estado `validated` não representa autorização. A simulação por si só não agenda envio.

1. **Venda**. Assine primeiro a nota original 55 ou 65 com cliente identificado e endereço. Registre a devolução comercial em `POST /v1/sales-orders/{saleId}/returns`. Use o ID desse estorno em `saleReturnId`. A API recupera descrição, classificação e tributos da nota validada. A nota referenciada fica bloqueada para abandono.
2. **Compra**. Importe o XML de teste por `POST /v1/purchase-receipts/import-nfe`, confirme e devolva integralmente o recebimento. Consulte `GET /v1/purchase-returns` e use o ID da devolução em `purchaseReturnId`. Informe também `issuerAddress` no formato usado em `nfe.issuerAddress`. A importação guarda os dados fiscais reconhecidos. A edição manual do rascunho invalida esse vínculo.
3. **Emissão**. Faça POST na rota de devoluções com um UUID v7 novo em `id`, uma série central 55 em `seriesId` e exatamente uma das origens acima. Em operações interestaduais, informe `freightMode` de 0 a 4. Não reserve o número antes. A API reserva, assina e arquiva na mesma transação.
4. **Consulta**. Use GET em `/{id}` para obter o histórico congelado e em `/{id}/xml` para obter o arquivo após conferência do SHA-256. Exige `fiscal.read` para consulta e `fiscal.issue` para emissão. Compras exigem também `purchase_receipts.read` e `products.view_cost`.

A primeira emissão retorna 201. Repetir o mesmo pedido pelo mesmo usuário devolve 200 com o arquivo já registrado. Reutilizar o ID com dados diferentes ou emitir outra nota para o mesmo estorno retorna 409. Cada item inclui a chave e o número da linha original em `DFeReferenciado`. Consulte a [nota técnica do Portal da NF-e, regra VC02-14](https://www.nfe.fazenda.gov.br/PORTAL/exibirArquivo.aspx?AspxAutoDetectCookieSupport=1&conteudo=pD4YrecPV6s%3D#page=71) e confira a versão e a vigência aplicáveis antes da homologação externa.

O caixa, os títulos e o estoque mudam apenas na operação comercial. Se a etapa fiscal falhar, corrija a causa e repita apenas a emissão. O estorno de venda guarda a quantidade já devolvida antes de cada parcela. O rateio subtrai os valores acumulados arredondados em centavos. Assim, três unidades de R$ 29,99 ao todo geram R$ 10,00, R$ 9,99 e R$ 10,00, mesmo com emissão fora de ordem. Frete e outras despesas entram proporcionalmente na nota e não ampliam o estorno comercial.

**Limites do cenário local**. O mapeamento de teste assume revenda com CFOP original 5102 ou 6102, entrada de venda 1202 ou 2202 e saída de compra 5202 ou 6202. Os códigos e regimes precisam de revisão fiscal antes de uso real. Compras admitem apenas importações novas de homologação com ICMSSN102, PISNT e COFINSNT, unidade compatível, fator 1 e sem frete, seguro ou despesas adicionais. O importador não autentica a assinatura do fornecedor. Vendas antigas sem quantidade acumulada, NFC-e anônima, mudança de regime e rateios incompatíveis com as validações do emissor ficam bloqueados. Não há devolução parcial de compra, NFS-e ou cancelamento da devolução nesta etapa.

### Worker de homologação da NF-e por UF

O envio externo fica desligado por padrão. O Worker cobre NF-e 55 de venda e devolução de venda com original autorizado pela mesma fila. A comunicação usa SOAP 1.2, certificado A1 do estabelecimento e lote síncrono unitário. Use apenas emitente de teste habilitado e documentos preparados para homologação. O modelo 65 tem fluxo próprio em SP, descrito abaixo. NFS-e, compras importadas, contingência de NF-e e produção ficam fora deste fluxo.

A UF do emitente determina o serviço de status, autorização e consulta de protocolo. O destinatário pode estar em outra UF. O catálogo segue a [relação de serviços de homologação](https://hom.nfe.fazenda.gov.br/portal/WebServices.aspx?AspxAutoDetectCookieSupport=1) e a [distribuição por autorizador](https://www.nfe.fazenda.gov.br/portal/disponibilidade.aspx?AspxAutoDetectCookieSupport=1) consultadas em 17/12/2026.

| Autorizador normal | UFs de emissão |
|---|---|
| Próprio de cada estado | AM, BA, GO, MG, MS, MT, PE, PR, RS, SP |
| SVAN | MA |
| SVRS | AC, AL, AP, CE, DF, ES, PA, PB, PI, RJ, RN, RO, RR, SC, SE, TO |

O cadastro do emitente, o código da chave, o campo `ide/cUF` e o endereço do emitente no XML devem corresponder. Um pedido guarda o autorizador escolhido. Uma alteração posterior do perfil não redireciona consultas de pedidos existentes. O Worker filtra a fila e o cache de status pela UF e pelo autorizador, inclusive quando dois estados usam a mesma Sefaz virtual. A resposta precisa trazer a UF esperada. Uma falha não desvia o envio para outro autorizador.

Para atualizar o catálogo, revise `NfeJurisdiction` e os endereços HTTPS de `NfeHomologation`. A alteração da distribuição das UFs exige migration para a restrição `ck_dispatch` e análise dos pedidos antigos. Os endereços são fixos e não aceitam substituição por parâmetro HTTP.

#### Preparação

Aplique as migrations até `NfceInvalidation` e atualize as permissões de `fiscal.dispatch` e `fiscal.invalidation` para a API. Para a execução fiscal, use um login próprio sem superusuário, propriedade das tabelas ou BYPASSRLS. Exemplo de permissões para um processo dedicado com o envio de e-mails desativado.

```sql
GRANT USAGE ON SCHEMA fiscal, simulation, audit TO decisao_fiscal_worker;
GRANT SELECT, INSERT ON audit.revision TO decisao_fiscal_worker;
GRANT SELECT ON fiscal.credential, fiscal.dispatch, fiscal.invalidation TO decisao_fiscal_worker;
GRANT SELECT (tenant_id, company_id, store_id, id, series, terminal_id, model, environment, last_number)
    ON fiscal.number_series TO decisao_fiscal_worker;
GRANT UPDATE (status, started_at, code, protocol, reply_xml)
    ON fiscal.invalidation TO decisao_fiscal_worker;
GRANT SELECT (tenant_id, company_id, store_id, id, status, signed_xml)
    ON simulation.document TO decisao_fiscal_worker;
GRANT SELECT (tenant_id, company_id, store_id, id, signed_xml)
    ON simulation.return_document TO decisao_fiscal_worker;
GRANT UPDATE (status, attempts, next_attempt, code, protocol, protocol_xml, checked_at, service_code,
    cancel_status, cancel_attempts, cancel_next, cancel_code, cancel_protocol, cancel_reply)
    ON fiscal.dispatch TO decisao_fiscal_worker;
```

Configure `ConnectionStrings__App` no Worker. Execute uma instância por estabelecimento e defina `Fiscal__TenantId`, `Fiscal__CompanyId` e `Fiscal__StoreId` com os UUIDs internos. Use um UUID estável e exclusivo em `Fiscal__WorkerId` para a auditoria. Monte em `Fiscal__KeyDirectory` o diretório persistente de proteção fiscal da API, em caminho absoluto, com leitura restrita. O Worker não gera novas chaves. 

A migration `MultiStateAuthorization` atribui `SP` aos pedidos anteriores e exige um autorizador explícito nos novos registros. Pare o Worker antes da atualização e publique a API e o Worker compatíveis com a nova coluna. O retorno ao esquema anterior falha se houver pedidos de outras UFs.

- Para manter os testes locais, deixe `Fiscal__EnableHomologation` e `Fiscal__EnableSpHomologation` desligados.
- Para habilitar uma UF, configure `Fiscal__IssuerState` com a sigla em maiúsculas, por exemplo `RJ`. Confira certificado, permissões e pedidos pendentes antes de definir `Fiscal__EnableHomologation=true`. Essa opção habilita tráfego externo real de homologação, inclusive para pedidos já enfileirados.
- A opção anterior `Fiscal__EnableSpHomologation=true` isolada mantém o consumo restrito a SP. Desative-a ao migrar para outra UF. Ativar ambas as opções com UF diferente de SP impede a inicialização do Worker fiscal.
- Um Worker configurado para outra UF deixa o pedido intacto. Após mudança de UF, confira os pedidos da UF anterior antes de encerrar a instância correspondente.

#### Operação

Use a rota `/v1/fiscal/establishments/{storeId}/homologation/dispatches/{id}`. O ID é o do documento assinado na simulação. A API não recebe XML nem endereço de serviço no pedido de envio.

- POST com `fiscal.issue` cria o pedido (202) ou retorna o existente (200). Assinar sozinho não enfileira. Um documento enfileirado fica bloqueado para abandono local.
- GET com `fiscal.read` retorna `issuerState` (UF), `authorizer`, estado do pedido, chave, tentativas, código de resposta, protocolo, última verificação de serviço e próxima execução. O estado local `validated` permanece separado do resultado externo.
- GET com sufixo `/protocol` devolve o grupo XML `protNFe` arquivado ou 404 enquanto indisponível.

| Estado | Comportamento |
|---|---|
| `pending` | Confere o arquivo e o certificado. Consulta a disponibilidade antes de autorizar, reaproveitando o último resultado do estabelecimento por até três minutos. |
| `lookup` | O Worker grava esse estado antes da chamada de autorização. Após interrupção, perda de resposta ou duplicidade, consulta a chave sem repetir o POST de autorização. |
| `authorized` | Resposta de autorização com ambiente, UF, chave, protocolo e digest da assinatura conferidos. |
| `rejected` | Rejeição reconhecida. Sem reenvio automático. |
| `review` | Exige conferência manual. Inclui resposta desconhecida, consumo indevido, arquivo inconsistente ou limite de tentativas. |

O PostgreSQL usa RLS, bloqueio com `SKIP LOCKED` e reserva de dois minutos por tentativa. Cada chamada HTTP tem limite de 25 segundos. As esperas crescem de um minuto a uma hora, com até oito ciclos por pedido. O Worker libera a transação antes da chamada HTTP e descarta respostas tardias de uma tentativa vencida. Uma queda entre a gravação de `lookup` e a transmissão também leva à consulta. Se a nota continuar ausente, investigue a chave no ambiente de homologação antes de decidir qualquer nova emissão. A reabertura exige ação do gestor. O cancelamento por evento está limitado à NFC-e paulista em homologação. A distribuição de XML processado continua pendente.

Os testes de integração usam PostgreSQL e respostas SOAP sintéticas. Ainda é necessário validar a conexão mTLS, os serviços externos e as regras fiscais com credenciais de homologação antes de adotar o fluxo operacionalmente.

#### Inutilização da numeração de NFC-e em SP

A migration Code First `NfceInvalidation` cria `fiscal.invalidation` com RLS obrigatória por contratante e empresa. A API e o Worker delimitam cada operação pelo estabelecimento. Aplique a migration e os GRANTs deste guia antes de atualizar os serviços. Use o Worker de SP, modelo 65, com A1 de teste. A integração usa o [endereço de homologação da SEFAZ-SP](https://portal.fazenda.sp.gov.br/servicos/nfce/Paginas/WebServices.aspx). O [artigo 15 da Portaria CAT 12/2015](https://legislacao.fazenda.sp.gov.br/Paginas/pcat122015.aspx) estabelece o prazo até o décimo dia do mês subsequente à quebra de sequência. O acompanhamento desse prazo cabe ao responsável fiscal. A aplicação só transmite mediante pedido explícito.

As rotas abaixo usam o prefixo `/v1/fiscal/establishments/{storeId}/series/{seriesId}`.

1. Consulte `GET /gaps` com `fiscal.read`. Cada página examina até 1.000 números, mesmo se a lista de pendências vier vazia. Enquanto houver `next`, use `GET /gaps?after={next}`. Os números usados por documentos ativos são omitidos.
2. Confira cada reserva com o operador antes de encerrá-la. Uma reserva central sem documento aparece como `reserved`. Um documento abandonado localmente sem envio aparece como `abandoned`. Pode haver uma venda em preparação. A API só aceita os UUIDs dessas reservas na ordem dos números. A data da reserva no horário de São Paulo determina o ano. Separe faixas com anos distintos.
3. Uma lacuna de terminal aparece como `awaiting_terminal`. Sincronize o aparelho. A série inteira permanece protegida mesmo com o dispositivo revogado. Uma lacuna central sem histórico aparece como `missing` e exige investigação. Ambos os casos bloqueiam o pedido.
4. Com `fiscal.manage`, envie `POST /invalidations` para uma série central. Use um UUID v7 novo, o ano, uma faixa consecutiva de até 1.000 números já alocados, a justificativa de 15 a 255 caracteres e os valores de `documentId` retornados pelo GET. Exemplo com dados fictícios

   ```json
   {
     "id": "019b07c1-35be-7219-b3b0-f97729bed119",
     "year": 2026,
     "first": 21,
     "last": 22,
     "reason": "Reservas encerradas sem emissão fiscal",
     "reservations": [
       "019b07c1-35be-7219-b3b0-f97729bed117",
       "019b07c1-35be-7219-b3b0-f97729bed118"
     ]
   }
   ```

5. O HTTP 202 confirma o agendamento e bloqueia a faixa. Se a resposta da API se perder, repita o corpo com o mesmo ID e operador. O HTTP 200 identifica o pedido já registrado. Outro conteúdo para o mesmo ID ou uma faixa sobreposta recebe 409.
6. Acompanhe `GET /invalidations/{requestId}` com `fiscal.read`. O pedido inclui o XML assinado, o hash, o operador e, quando disponíveis, o retorno e o protocolo. O Worker transmite uma vez. Só registra `invalidated` após conferir o código 102, o ambiente, a UF, o CNPJ, o modelo, o ano, a série, os limites da faixa, a data de recebimento e o protocolo.

| Estado | Conduta |
|---|---|
| `pending` | Aguarde o Worker. |
| `sending` | Transmissão iniciada. Uma interrupção que dure dois minutos leva o pedido a revisão quando o Worker retomar o processamento. |
| `invalidated` | Guarde o XML e o protocolo. A série continua a partir do último número reservado. |
| `rejected` | Confira a rejeição e o histórico antes de qualquer intervenção. |
| `review` | Confira o resultado no autorizador, inclusive se a resposta se perdeu. A inutilização não possui uma chave individual de nota para consulta automática. |

O fluxo mantém a faixa bloqueada inclusive em revisão ou rejeição e não oferece desbloqueio ou reenvio automático. A transmissão externa ainda exige teste de homologação. Os testes de integração usam PostgreSQL, certificado sintético e respostas SOAP simuladas.

#### Cancelamento comum de NFC-e em SP

Este fluxo usa o evento 110111 em homologação. Aplique a migration EF Core `NfceCancellation` antes de atualizar a API e o Worker. Ela acrescenta os dados do cancelamento à tabela `fiscal.dispatch` com a política RLS existente. Atualize os GRANTs de coluna da API e do Worker indicados neste guia. Mantenha um Worker configurado para o modelo 65. O cancelamento comum segue o [artigo 14 da Portaria CAT 12/2015](https://legislacao.fazenda.sp.gov.br/Paginas/pcat122015.aspx) e usa o [serviço de eventos de homologação da SEFAZ-SP](https://portal.fazenda.sp.gov.br/servicos/nfce/Paginas/WebServices.aspx).

1. Confira a chave e a venda. O perfil exige uma NFC-e autorizada, venda concluída sem devolução, confirmação de que a mercadoria não saiu e prazo inferior a 30 minutos desde `dhRecbto` do protocolo original. Um protocolo sem horário válido exige análise. A API e o Worker verificam o prazo antes do primeiro envio.
2. Com `fiscal.manage` e `sales.cancel`, envie `POST /v1/fiscal/establishments/{storeId}/homologation/dispatches/{documentId}/cancellation`. Gere um UUID v7 e informe uma justificativa de 15 a 255 caracteres. Use apenas dados de teste.

   ```json
   {"id":"019b07c1-35be-7219-b3b0-f97729bed115","reason":"Venda duplicada sem saída de mercadoria","goodsNotDispatched":true}
   ```

3. O HTTP 202 indica agendamento. Se a resposta se perder, repita o mesmo pedido com o mesmo operador e ID. O HTTP 200 reconhece a solicitação anterior. Outro ID para a mesma nota recebe 409. O evento assinado com A1 e validado por XSD fica arquivado. O histórico do documento guarda a ação `cancel_sp65`.
4. Com `fiscal.read`, consulte a mesma URL por GET. O estado `pending` aguarda transmissão. Em `lookup`, a fila consulta a chave após interrupção ou resposta inconclusiva. Até oito tentativas compartilham o mesmo registro. O Worker nunca retransmite o evento após iniciar a primeira tentativa. Em `review` ou `rejected`, confira o código e preserve os arquivos. A lista `GET /v1/fiscal/establishments/{storeId}/homologation/nfce/issues` inclui essas pendências em `cancelStatus`, `cancelCode` e `cancelAttempts`.
5. Confirme `cancelled` e o protocolo do evento. A rota de autorização preserva o protocolo original em `/protocol` e deixa de fornecer o DANFE em `/receipt`. Atualize a situação no desktop ou no celular conectado. Uma cópia offline pode exibir o estado anterior até a consulta.
6. Faça o estorno comercial separadamente com `POST /v1/sales-orders/{saleId}/cancel` e corpo `{"reason":"Venda duplicada sem saída de mercadoria"}`. Confira caixa, financeiro e estoque. Se o estorno falhar por caixa fechado ou conciliação, trate a pendência comercial. O cancelamento fiscal confirmado permanece registrado. Não crie outra nota para repetir o estorno.

O escopo exclui cancelamento por substituição, extemporâneo, NF-e 55, NFS-e e produção. Os testes usam A1 sintético e respostas SOAP simuladas. Ainda é necessária validação externa com o autorizador.

#### Revisão da autorização de NFC-e em SP

A central fiscal usa as rotas abaixo com o prefixo `/v1/fiscal/establishments/{storeId}/homologation`. Elas acessam exclusivamente o ambiente de homologação.

1. Com `fiscal.read`, consulte `GET /nfce/issues`. A resposta traz até 100 documentos em consulta, revisão ou rejeição. Use `?after={next}` para continuar enquanto houver cursor. Confira a venda, a chave, o código e o estado atual em `GET /dispatches/{id}`.
2. Enquanto o estado for `lookup`, aguarde o Worker. Quando for `review` e `canRecheck` for verdadeiro, um usuário com `fiscal.manage` pode solicitar uma rodada adicional pelo endpoint `POST /dispatches/{id}/recheck`. Informe um UUID v7 novo para a solicitação e justifique a conferência em 10 a 500 caracteres. Exemplo de corpo em homologação

   ```json
   {"id":"019b07c1-35be-7219-b3b0-f97729bed109","reason":"Conferência após restabelecimento da comunicação com o autorizador"}
   ```

3. O HTTP 202 confirma o agendamento. Se a resposta se perder, o mesmo operador pode repetir o corpo com o mesmo ID. O HTTP 200 confirma a solicitação anterior, mesmo após a conclusão. Um ID reutilizado com outros dados ou um segundo pedido para a mesma nota retorna 409. O histórico em `GET /v1/fiscal/establishments/{storeId}/simulation/documents/{id}` registra o evento `recheck_sp65`, o operador e a justificativa.
4. Acompanhe `GET /dispatches/{id}`. O contador de tentativas pertence à rodada atual. A rodada extra permite até oito consultas pela chave e nunca envia outra autorização. Só imprima como autorizada após conferir o protocolo e o XML em `GET /dispatches/{id}/receipt`.

O perfil permite uma rodada extra por documento nos casos 103, 105, 204, 217, 539, 999 ou `exchange_failed`. Rejeições, código 656, inconsistências do arquivo ou certificado e demais casos continuam bloqueados. Se a situação permanecer indefinida, preserve o XML e a numeração para análise. A consulta não altera a venda, o estoque ou o caixa.

Durante a sincronização, os PDVs voltam a verificar a situação na API a cada 15 minutos enquanto a revisão admitir nova consulta. O operador também pode atualizar a situação no aplicativo. Essa leitura do PDV não agenda chamadas à SEFAZ.

### NFC-e 65 e contingência offline em São Paulo

O projeto `src/Decisao.Nfce` compila para .NET 10 e 11. A biblioteca fornece o emissor, o arquivo SQLite, a impressão em HTML e a entrega ao servidor. O contrato está em `tests/Decisao.Tests/OfflineNfceTests.cs`. Os testes executam o código C# com vendas dos canais `desktop` e `mobile`. O Avalonia usa a biblioteca em um perfil opcional de homologação. O Expo implementa o mesmo subconjunto em TypeScript. Consulte o [roteiro do aplicativo](../../mobile/README.md#nfc-e-no-expo-em-homologação-sp). O formato antigo que transmite apenas a chave e o QR Code é insuficiente para este fluxo.

#### Ambiente e série

Use somente dados sintéticos e certificado de teste. Aplique as migrations até `NfceInvalidation`. A migration `NfceDispatch` mantém as verificações da NF-e e acrescenta o autorizador `SP65` para chaves paulistas de homologação processadas pela aplicação, com emissão normal ou offline. Antes de voltar ao esquema anterior, confira se há pedidos 65, pois a restrição anterior os impede.

Use a base `/v1/fiscal/establishments/{storeId}`. Configure perfil SP, IE, A1, regras tributárias e uma série 65 de homologação para cada caixa com `terminalId` UUID v7. Use séries diferentes para emissão central e offline. Nunca copie a mesma série para dois caixas. O UUID identifica o terminal e não funciona como segredo de acesso.

| Etapa | Procedimento |
|---|---|
| Preparação conectada | GET `/series/{seriesId}/offline-profile` com `fiscal.read`, `fiscal.issue` e `sales.offline`. Guarde a revisão, o identificador do certificado, a série e o maior número observado. O endpoint não fornece o A1. |
| Venda offline | Persista o UUID da venda e a data com fuso. Chame `OfflineRegister.Issue` com o instantâneo da venda, endereço, início da contingência, justificativa e certificado local. Use o mesmo A1 provisionado na API. |
| Impressão | Depois do commit, `ContingencyDanfe.Html(note)` gera um DANFE experimental em HTML para bobina de 80 mm. A impressão usa o QR arquivado e traz os avisos de contingência e homologação. |
| Reconexão | Sincronize primeiro a venda em `POST /v1/sales-orders`. Para cada venda confirmada na lista `Pending()`, execute `TransferAsync(client, saleId)` com o cliente HTTP autenticado da mesma empresa. |
| Entrega | POST `/homologation/nfce/contingencies` exige `fiscal.issue`, `sales.offline` e o operador original. A API arquiva, reserva o número e enfileira na mesma transação. Retorna 201 na primeira entrega e 200 na repetição idêntica. |
| Autorização | GET `/homologation/dispatches/{id}` informa o estado externo. Consulte `/protocol` após autorização. GET `/simulation/documents/{id}/xml` devolve o XML original. |

Os PDVs de homologação usam Pix estático e cartões em maquininha independente. Confirme o recebimento externamente. O perfil local não consulta o banco nem executa TEF. Só o crédito admite parcelamento. O troco exige dinheiro com a opção de troco ativa. Cada pagamento leva um UUID v7 estável na venda. Os complementos fiscais usam esse UUID em `payments` na contingência ou `nfe.payments` na emissão central.

Para testar uma venda de R$ 19,00, registre R$ 5,00 em dinheiro com R$ 10,00 recebidos, R$ 4,00 em Pix, R$ 4,00 no débito e R$ 6,00 em duas parcelas no crédito. Confira R$ 24,00 recebidos no XML, R$ 5,00 de troco e aumento de R$ 5,00 no caixa físico. Repita o envio com os mesmos IDs e confira que o saldo permanece igual.

O terminal C# assina e valida o XML completo com `tpEmis=9` antes de imprimir. O QR Code v3 offline contém dia, valor, identificação opcional do consumidor e assinatura A1. Esta implementação não pede CSC para o QR v3. Consulte o [manual do DANFE NFC-e e QR Code, tabela 7](https://www.nfe.fazenda.gov.br/portal/exibirArquivo.aspx?AspxAutoDetectCookieSupport=1&conteudo=Dw3K4SSf2zg%3D) e as [orientações de contingência da SEFAZ-SP](https://portal.fazenda.sp.gov.br/servicos/nfce/Paginas/Conting%C3%AAncia.aspx).

O arquivo SQLite usa uma transação de escrita imediata para calcular o próximo número e persistir o XML. A repetição da mesma venda e do mesmo conteúdo recupera o arquivo. O perfil remoto fornece apenas o maior número já recebido. Após perda do banco local, não reinicie o caixa com esse número sem conciliar documentos ainda não enviados. Proteja o arquivo e seus backups com controle de acesso e criptografia do dispositivo. O SQLite deste protótipo não cifra os dados. Mantenha a chave privada e a senha fora do arquivo e dos logs.

A API usa os dados comerciais sincronizados e as regras fiscais do servidor para reproduzir o XML com a versão fixada do emissor e o mesmo certificado. Só aceita igualdade byte a byte e preserva a entrada original. Divergências de cadastro, certificado, revisão, horário, série, valores ou assinatura exigem revisão. Preserve o arquivo local. Não gere outra chave para contornar o erro. Antes de renovar o certificado, alterar regras ou atualizar o emissor, concilie pendências de todos os dispositivos.

A entrega pode ocorrer fora de ordem. O terminal só marca a transferência depois de conferir ID da nota, ID da venda, estado local e SHA-256. Em perda de resposta, repita a entrega do mesmo arquivo. A partir da confirmação, apenas o Worker consulta ou transmite à SEFAZ. O estado `validated` confirma a validação local e não equivale à autorização fiscal.

#### PDV Avalonia em homologação

O desktop referencia a biblioteca do repositório pelo projeto Decisao.Desktop.Core. Preserve a estrutura das pastas ao compilar. O aplicativo continua em .NET 10. Use uma base local de testes dedicada à API C# com URL terminada em `/v1`. O perfil vale para um estabelecimento por arquivo SQLite da empresa. Não copie a base entre terminais nem restaure uma cópia antiga para continuar numerando.

1. Sincronize produtos e abra o caixa com o operador que realizará e enviará as vendas. Confira as permissões de vendas, `products.read`, `fiscal.read`, `fiscal.issue` e `sales.offline`.
2. Em **Configurações → NFC-e**, guarde o mesmo A1 de teste cadastrado na API. Abra **NFC-e SP • Homologação com a API C#** e copie o UUID do terminal.
3. Cadastre em `POST /series` duas séries de modelo 65 com números distintos e ambiente `homologation`. Na exclusiva informe o UUID em `terminalId`. Na central omita esse campo. Preencha no PDV os UUIDs das séries e o endereço do emitente. A API fornece o código do município.
4. Clique em **Ativar ou atualizar homologação**, marque a emissão por venda e salve. O preparo verifica estabelecimento, terminal e A1. Envia até 250 UUIDs de produto por chamada a `POST /homologation/nfce/catalog`. Só substitui o catálogo ao concluir todos os lotes. Atualize diariamente pelo horário de São Paulo e após alterações fiscais ou comerciais.
5. Teste uma venda com pagamentos combinados. Com conexão, o desktop sincroniza a venda, solicita a emissão na série central, assina no servidor e solicita o envio. Sem conexão, o PDV precisa de catálogo do dia, itens compatíveis e A1 disponível. Falha na emissão local desfaz toda a transação. Uma falha de rede após escolher o fluxo online mantém a solicitação na fila central.

Na contingência, venda, baixa, número, XML, linhas de impressão e fila são gravados na mesma transação SQLite. Após o commit, use **Notas NFC-e** para reimprimir mesmo depois de reiniciar. A fila bloqueia descarte e conserva a identidade do documento nas tentativas. O aceite da entrega mantém a nota pendente até o resultado do autorizador. Após autorização, a API fornece o XML e o protocolo em `GET /homologation/dispatches/{id}/receipt`. O aplicativo confere venda, documento, chave, protocolo e SHA-256 antes de atualizar a impressão.

Se houver divergência de cadastro, certificado ou caixa, preserve a base e verifique o conflito antes de repetir o envio. A reemissão pelo fluxo anterior fica bloqueada para esses documentos. A conciliação de rejeições requer intervenção. Para autorizações incertas, siga a seção de revisão da autorização de NFC-e em SP. As bases sem perfil continuam usando o contrato anterior. Os testes em `desktop/tests/Decisao.Desktop.Tests/SignedNfceTests.cs` usam SQLite real e HTTP simulado. Os testes da API usam PostgreSQL e autorizador simulado.

#### Worker e limites

- Para NFC-e normal em SP, use uma série central 65, o evento `sign` e POST `/homologation/dispatches/{id}`. Para contingência, a entrega do arquivo já cria o pedido.
- O Worker padrão continua no modelo 55. Para testes externos de NFC-e, configure uma instância separada com os mesmos controles de escopo e chaves, `Fiscal__IssuerState=SP`, `Fiscal__Model=65`, `Fiscal__EnableSpHomologation=false` e `Fiscal__EnableHomologation=true`. Essa configuração habilita tráfego externo real, inclusive para notas pendentes. Os [serviços NFC-e de São Paulo](https://portal.fazenda.sp.gov.br/servicos/nfce/Paginas/WebServices.aspx) são separados dos de NF-e.
- O emissor offline inicial atende vendas internas com itens de fator 1, consumidor anônimo ou CPF e grupos tributários simples sem valores destacados. A diferença de até cinco minutos entre a venda e a emissão é um limite técnico deste protótipo. Não representa prazo legal.
- A homologação externa, o controle dos prazos fiscais, a custódia e a renovação do A1 nos dispositivos, a política de contingência por UF e os testes de impressão física seguem pendentes.

### Pós-autorização da NF-e de venda em homologação

A base é `/v1/fiscal/establishments/{storeId}/homologation/dispatches/{id}`. Os sufixos abaixo atendem documentos de venda. Não habilitam transmissão em produção.

| Operação | Permissão | Resultado |
|---|---|---|
| GET `/processed` | `fiscal.read` | NF-e 55 assinada e protocolo em `nfeProc` 4.00. A API confere chave, ambiente, protocolo e resumo do arquivo. |
| POST `/recheck` | `fiscal.manage` | Uma rodada adicional de consulta por chave quando `canRecheck` for verdadeiro. Use UUID v7 em `id` e justificativa em `reason`. |
| POST `/invoice-events` | `fiscal.manage` | Evento de NF-e 55 em SP. Cancelar exige também `sales.cancel`. |
| GET na base | `fiscal.read` | Campo `events` por revisão decrescente. Consulte o protocolo do evento separadamente do protocolo de autorização. |

Envie `id` UUID v7, `action` igual a `correct` ou `cancel`, e `reason` com pelo menos 15 caracteres. Para cancelamento, envie também `goodsNotDispatched: true`. A API de teste limita o cancelamento a 24 horas após autorização e a justificativa a 255 caracteres. Para CC-e, aceita texto consolidado de até 1000 caracteres e até 20 sequências aceitas. Repetir a mesma operação com o mesmo ID e autor recupera o pedido. Alterar o conteúdo mantendo o ID gera conflito.

Os eventos 110110 e 110111 usam o A1 do estabelecimento, o ambiente 2 e a instância do Worker de NF-e SP. A API registra o envelope assinado em `simulation.document_event`. As revisões são imutáveis e o escopo inclui contratante, empresa e estabelecimento. O Worker reserva a revisão sob o bloqueio fiscal da loja. Antes de transmitir, confirma em banco a transição de `pending` para `lookup`. Uma perda de resposta só permite consultas por chave. O limite é de oito tentativas com intervalos de dois minutos. O resultado pode ser `accepted`, `rejected` ou `review`. Eventos sem resultado confirmado impedem nova solicitação. Uma revisão requer intervenção manual.

O cancelamento aceito muda o documento local e preserva o protocolo original. O estorno comercial continua separado. Não há migração adicional. Atualize a API e o Worker juntos. As verificações locais usam PostgreSQL, certificado sintético e serviços simulados. A validação com o autorizador externo permanece pendente.

### NFS-e Nacional e assinatura local da DPS 1.02

Use somente dados sintéticos e A1 de teste. A assinatura local valida a Declaração de Prestação de Serviços (DPS) no ambiente 2. A assinatura por si só não transmite à Sefin, não cria uma NFS-e autorizada e não emite protocolo. O projeto usa os esquemas nacionais 1.02 incorporados à dependência Unimake. Consulte a [documentação técnica do sistema nacional](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/documentacao-atual/).

1. Cadastre o prestador como `national`. Confira o CNPJ, a UF, o código IBGE do município, o regime e a inscrição municipal quando aplicável. Configure uma regra de serviço e um código nacional de seis dígitos. Finalize uma venda ou entregue uma OS com venda vinculada.
2. Use `POST /v1/fiscal/establishments/{storeId}/simulation/documents` com `model` igual a `nfse`. Envie UUID v7 em `id`, um de `saleId` ou `serviceOrderId`, a UF em `destination`, o código IBGE da prestação em `municipality` e o destinatário em `recipient`. Não informe série de mercadorias. A operação grava os serviços e seus cálculos em um retrato separado.
3. Com `fiscal.issue`, `sales.read` e acesso à venda, envie `POST /v1/fiscal/establishments/{storeId}/simulation/documents/{id}/dps`. Use o ID do documento na URL e um novo UUID v7 de operação no corpo. Não use a ação genérica `sign` antes desse pedido.

```json
{
  "id": "019bf1ee-6914-7bc9-bad4-96fa761887f4",
  "series": 12,
  "number": 345,
  "assessmentMode": 1
}
```

O exemplo ilustra ME/EPP com apuração federal e municipal pelo Simples Nacional. Para MEI, omita `assessmentMode` ou envie nulo. A simulação aceita série de 1 a 89999, número de 1 a 15 dígitos positivos e um código de serviço por declaração. O operador informa a numeração de teste. A empresa não pode repetir o mesmo identificador de DPS. Repita o mesmo corpo e o mesmo ID de operação após perda de resposta.

A API verifica a venda, a competência arquivada, o valor bruto e os descontos. Gera a DPS com o CNPJ do prestador e o documento do tomador quando informado na venda. Valida o XML antes e depois da assinatura do elemento `infDPS`, verifica a assinatura e grava o resumo e o evento `sign_dps`. O estado `dps_signed` permite baixar o arquivo por `GET /v1/fiscal/establishments/{storeId}/simulation/documents/{id}/xml`. A gravação não altera saldos, recebimentos ou estoque.

Escopo de teste limitado a serviço tributável sem retenção do ISS, sem regime especial, com desconto tratado como incondicional. O código valida a correspondência do prefixo do município com a UF. Não consulta o cadastro nacional, a adesão municipal ou a situação tributária real. O gerador não cobre retenções federais, IBS/CBS, exportações ou múltiplos códigos. Validar o XSD não substitui a verificação das regras de negócio pelo autorizador.

### NFS-e nacional em produção restrita

A integração com a [Sefin Nacional](https://www.gov.br/nfse/pt-br/biblioteca/documentacao-tecnica/apis-prod-restrita-e-producao) fica desligada por padrão. Configure uma instância separada do Worker com o escopo da empresa e estabelecimento, UF do prestador, acesso ao banco e às chaves do A1 de teste. Use `Fiscal__Model=nfse`, `Fiscal__EnableHomologation=true`, `Fiscal__EnableSpHomologation=false` e `Fiscal__EnableSefinRestricted=true`. Habilite também `Fiscal__EnableSefinRestricted=true` na API para admitir solicitações. Desligar apenas a opção da API mantém o processamento da fila existente.

Em `/v1/fiscal/establishments/{storeId}/homologation/nfse/{id}`, use o ID do documento local. Todas as operações exigem acesso à venda e `sales.read`.

- `POST` com `fiscal.issue` passa a DPS assinada para `nfse_pending`. A venda precisa estar concluída e sem devoluções. A partir do pedido ficam bloqueados estornos e devoluções, inclusive em revisão. A confirmação do cancelamento fiscal remove esse bloqueio.
- `GET` com `fiscal.read` consulta a situação local. O Worker grava `nfse_lookup` antes de transmitir. Se houver interrupção, inclusive antes de sair o pedido, o Worker apenas consulta por identificador da DPS e chave da nota. Não há reenvio automático.
- Em `nfse_review`, investigue o motivo. Com `fiscal.manage`, use `POST /recheck` com `id` UUIDv7 e `reason` de 10 a 500 caracteres para solicitar um único ciclo adicional de consulta.
- Em `nfse_authorized`, use `GET /xml` com `fiscal.read` para obter a nota. A API verifica o resumo do arquivo. A DPS original permanece disponível pela rota de simulação.

Os testes usam respostas simuladas. Antes do uso operacional, valide o contrato em homologação. A conferência da assinatura XML verifica integridade e não valida de forma independente a cadeia ICP-Brasil do signatário.

#### Cancelamento em produção restrita

Para uma nota em `nfse_authorized`, use `POST /cancellation` sob a mesma rota da NFS-e. Além de acesso à venda, são necessárias as permissões `sales.read`, `sales.cancel` e `fiscal.manage`. Informe `id` UUIDv7, `code` (1 para erro na emissão, 2 para serviço não prestado ou 9 para outros) e `reason` com 15 a 255 caracteres. Em caso de perda da resposta da API, repita o mesmo corpo e identificador.

A API assina o pedido de evento 101101 com o A1 e valida o XML pelo esquema 1.02. O Worker registra a tentativa antes de transmitir. Em caso de dúvida, consulta o evento pela chave, tipo e sequência 1. O estado `nfse_cancel_review` permite um ciclo adicional por `POST /recheck`, independente da revisão da emissão. Uma rejeição ou um pedido sem confirmação mantém o bloqueio. Esta versão não substitui pedidos rejeitados nem trata cancelamento por análise fiscal.

O Worker verifica a assinatura do evento e a correspondência com o pedido. Em `nfse_cancelled`, use `GET /cancellation/xml` para o evento e `GET /xml` para a nota original. O cancelamento não movimenta caixa ou estoque. As regras comerciais continuam valendo para estornos e devoluções. Os testes usam um simulador local, sem transmissão à Sefin.

#### Substituição por correção de descrição

Em produção restrita, use `POST /replacement` na rota da NFS-e autorizada. Exige acesso à venda e as permissões `sales.read`, `sales.cancel`, `fiscal.issue` e `fiscal.manage`. Informe `id` UUIDv7, `originalKey` com a chave vigente, `series` e `number` da nova DPS, `description` corrigida (1 a 2000 caracteres) e `reason` (15 a 255 caracteres). Repita o mesmo corpo com o mesmo ID para recuperar a resposta da API.

O escopo é uma substituição por documento, motivo 99. A nova DPS incorpora a chave original e preserva a competência, o tomador, o prestador, os valores e a tributação. A API valida a assinatura e o esquema 1.02. A operação mantém a venda bloqueada para estorno e devolução e não gera novos lançamentos.

O Worker busca a nova nota pela DPS em caso de resposta perdida. Após arquivar a autorização, consulta o evento 105102 da chave anterior, sequência 1. A troca da nota vigente exige um evento assinado que confirme ambas as chaves e o motivo. As revisões da emissão substituta e do vínculo permitem, cada uma, um ciclo adicional de consulta por `POST /recheck`. Não há reenvio automático.

Após a confirmação, `GET /xml` devolve a substituta e a rota de simulação da DPS devolve a declaração vigente. Use `GET /original/xml`, `GET /original-dps/xml` e `GET /replacement/xml` para obter a nota anterior, a declaração anterior e o evento. O cancelamento da substituta exige o campo `key` com a nova chave. Testes com simulador cobrem perda de resposta, divergência entre chaves e recuperação. O contrato ainda precisa ser confirmado no ambiente oficial.

#### DANFSe local para conferência em produção restrita

Na rota da NFS-e, use `GET /danfse.pdf` para a nota vigente e `GET /original/danfse.pdf` para a anterior após a substituição confirmada. A interface envia `?key=` com a chave exibida. Uma chave divergente retorna 409. As duas rotas exigem `fiscal.read`, `sales.read` e acesso à venda. A resposta usa `application/pdf` e `private, no-store`.

O PDF A4 é gerado em memória com os dados do XML arquivado após conferência do resumo e da chave. O código QR contém a URL nacional de consulta com a chave de acesso. A geração não chama a Sefin. A situação impressa corresponde à última confirmação local. Em caso de dúvida, consulte o evento antes de imprimir novamente.

A cópia de teste usa fontes padrão PDF com codificação Windows-1252. Quando faltam campos obrigatórios ou há caracteres incompatíveis, a API retorna `danfse_unavailable` em vez de alterar os dados. O traço indica um valor ausente no XML. O leiaute é simplificado e não foi homologado como reprodução integral do modelo nacional. O PDF não substitui o XML assinado.

#### E-mail da NFS-e em produção restrita

Recurso desligado por padrão. Use apenas dados sintéticos em ambiente isolado. Configure a fila de e-mail descrita acima, inclusive chaves compartilhadas, Worker e SMTP. Na API e no Worker, use `Mail__EnableRestrictedNfse=true` e o mesmo `Mail__RestrictedRecipient` com uma única caixa de teste controlada. A caixa é global para essa instalação. Não habilite em instâncias com dados reais. Atualize os Workers antes da API. Desligar a opção na API impede novos pedidos. No Worker, opção desligada ou endereço divergente conta como falha de processamento.

Sob `/v1/fiscal/establishments/{storeId}/homologation/nfse/{id}`, use `POST /mail` com `id` UUIDv7 da operação, `key` da nota autorizada vigente e `recipient` igual ao endereço configurado. O usuário precisa de acesso à venda, `sales.read`, `fiscal.read` e `fiscal.manage`. A solicitação grava o evento e a mensagem protegida na mesma transação. A cópia reflete o XML e o DANFSe no momento do pedido. Cancelamentos e substituições posteriores não revogam mensagens já enfileiradas.

Repita o mesmo ID e corpo se perder a resposta. Um pedido pendente ou aceito bloqueia novos pedidos para a mesma chave. Após seis falhas, confira o SMTP antes de solicitar nova operação. Não reative o registro anterior se houver novo envio. Como em outros usos da fila, uma falha após o aceite e antes da confirmação local pode gerar duplicidade.

`GET /mail` retorna as últimas 20 solicitações do documento, com chave, horário, tentativas, próxima tentativa e aceite SMTP, sem anexos ou destinatário. Os estados são `pending`, `retry`, `accepted`, `failed` e `unknown`. O aceite SMTP não comprova entrega ao destinatário. O histórico permanece consultável mesmo após cancelamento. Os testes usam transporte simulado.

### Monitoramento fiscal das vendas

`GET /v1/fiscal/establishments/{storeId}/monitor` reúne NF-e, NFC-e e NFS-e de venda no estabelecimento selecionado. Requer `fiscal.read` e `sales.read`. Sem `sales.view_all`, a consulta considera apenas vendas do próprio vendedor. A consulta é local e não transmite documentos. Documentos de devolução e inutilizações ficam fora desse painel.

- Use `model` com `55`, `65` ou `nfse`. Sem o parâmetro, a consulta inclui todos os modelos.
- Use `filter` com `pending`, `review`, `rejected`, `authorized`, `cancellation` ou `cancelled`. A etapa identifica emissão, correção, substituição, cancelamento ou simulação local. Um cancelamento pendente também aparece nas pendências. Uma autorização simulada não entra no total de autorizações externas.
- Com `fiscal.manage`, os filtros adicionais `mail`, `mail_waiting`, `mail_failed` e `mail_accepted` consideram o pedido de e-mail mais recente da chave vigente. O aceite SMTP não comprova entrega ao destinatário.
- A resposta contém `totals`, `items` e `next`. Os totais abrangem o modelo selecionado antes do filtro de situação e da paginação. São até 50 documentos por página, em ordem decrescente de UUID. Use o cursor `next` como `before` na página seguinte. Os grupos se sobrepõem e não devem ser somados.

#### Alertas automáticos da Central Fiscal

O monitor calcula os alertas na leitura, sem criar novos pedidos. Os filtros abaixo também aparecem em `totals`. Os indicadores de cada linha são `overdue`, `repeated`, `mailOverdue` e `mailRepeated`.

- `overdue` indica tarefa fiscal pendente ou em consulta há pelo menos 15 minutos além do horário previsto. A consulta considera o agendamento da fila, inclusive a espera de dois minutos para consultar eventos e a Sefin. Rascunhos e DPS apenas assinadas não contam como fila atrasada.
- `repeated` indica pelo menos três tentativas fiscais sem conclusão ou limite de consultas da Sefin atingido. Pode incluir indisponibilidade do autorizador ou falta de confirmação. Confira o código e a etapa antes de agir.
- `mail_overdue` usa o mesmo limite de atraso para o próximo envio. `mail_repeated` identifica de três a cinco falhas. Na sexta falha, o pedido passa para `mail_failed`. Os indicadores de e-mail exigem gestão fiscal.
- O alerta de rejeições usa `rejected`. Um documento pode acionar mais de um alerta. Os indicadores são recalculados em cada consulta e somem quando a condição deixa de existir.

Os alertas são exibidos na interface enquanto a Central Fiscal está aberta. O envio opcional de avisos pelo Worker funciona independentemente da tela e não retransmite documentos.

#### Notificações fiscais em segundo plano

O Worker consulta as mesmas regras do monitor ao iniciar e a cada cinco minutos. A leitura inclui as vendas de todo o estabelecimento configurado. A Central Fiscal pode estar fechada. O envio fica desligado por padrão. Para testar, use um ambiente isolado, dados sintéticos e uma caixa de teste autorizada a acompanhar todo o estabelecimento.

Configure o SMTP e as chaves de proteção da fila de e-mail conforme a seção de e-mail. Exemplo de variáveis adicionais do Worker com identificadores ilustrativos e domínio reservado para testes.

```dotenv
Mail__Enabled=true
FiscalAlerts__Enabled=true
FiscalAlerts__WorkerId=01960000-0000-7000-8000-000000000001
FiscalAlerts__Targets__0__TenantId=01960000-0000-7000-8000-000000000002
FiscalAlerts__Targets__0__CompanyId=01960000-0000-7000-8000-000000000003
FiscalAlerts__Targets__0__StoreId=01960000-0000-7000-8000-000000000004
FiscalAlerts__Targets__0__Recipient=fiscal@example.invalid
FiscalAlerts__Targets__0__MinimumPriority=warning
```

Use os IDs reais do ambiente de teste. Para outra empresa ou loja, repita o bloco de destino com o índice seguinte. Cadastre um único bloco de destinos por combinação de tenant, empresa e estabelecimento. A configuração é lida ao iniciar. Use os mesmos destinos em todos os Workers que consomem a fila compartilhada. A validação rejeita escopos duplicados, endereços inválidos e prioridades desconhecidas. O envio verifica novamente o destinatário, o escopo e a prioridade antes de chamar o SMTP.

- `warning` inclui todos os avisos. O A1 que vence em até 30 dias, as tentativas fiscais sem resolução e as falhas repetidas de e-mail geram prioridade normal.
- `critical` inclui apenas A1 ausente ou fora da validade, rejeições, filas fiscais ou de e-mail atrasadas e e-mails fiscais com tentativas esgotadas. O SMTP recebe prioridade alta. A ordem de processamento da fila permanece a mesma.

O aviso informa a categoria, a contagem, o instante UTC e os IDs da empresa e da loja. Não há anexos, chaves de notas, valores ou dados dos clientes. A contagem reflete o momento da verificação. Confira a situação atual na Central Fiscal. O Worker não envia uma mensagem de resolução.

O bloqueio transacional por estabelecimento e a chave estável da fila limitam a inclusão a um pedido por destinatário, categoria, estabelecimento e dia UTC. Mudanças de contagem e reabertura da mesma condição no mesmo dia não geram outro pedido. Outra categoria pode gerar um aviso imediatamente na próxima verificação. Mantenha os registros da fila durante o dia UTC, mesmo após a limpeza do conteúdo. Uma condição persistente pode gerar novo aviso no dia seguinte.

O SMTP usa a fila existente com até seis tentativas. Ainda pode haver duplicidade se o processo parar entre o aceite SMTP e a confirmação no banco. Uma indisponibilidade do próprio Worker, banco ou SMTP pode impedir os avisos. Monitore esses serviços também por um canal independente. Os testes usam a fila local com PostgreSQL e transporte simulado.

#### Administração dos alertas por estabelecimento

Aplique primeiro a migração EF `20261218180000_FiscalAlertPreferences`. Ela acrescenta `alert_preferences` opcional ao emitente, sob as mesmas políticas de isolamento. Sem personalização, a loja continua com o destinatário principal, prioridade do servidor, todas as categorias e horário livre. A versão das preferências é independente da revisão cadastral do emitente.

Para usar a tela, replique os blocos `FiscalAlerts__Targets` na API e em todos os Workers. Cada bloco permite uma caixa principal e até nove alternativas. Exemplo de caixa adicional para o primeiro bloco.

```dotenv
FiscalAlerts__Targets__0__AdditionalRecipients__0=supervisao@example.invalid
```

Somente as caixas autorizadas pelo servidor podem ser escolhidas. O Worker precisa estar habilitado para enviar mensagens. Uma alteração de lista no servidor requer reinicialização. Se uma caixa selecionada perder a autorização, a regra fica suspensa até a correção. A alteração feita na tela é lida diretamente do banco sem reiniciar o serviço.

Use `GET` e `PUT /v1/fiscal/establishments/{storeId}/alert-settings` com acesso à loja e permissões `fiscal.read`, `fiscal.manage`, `sales.read` e `sales.view_all`. O GET fornece `policy`, `rules`, `allowed` e `timeZone`. Envie no PUT o objeto `policy` com a revisão recebida. Uma edição concorrente gera 409. Os campos `startMinute` e `endMinute` são minutos desde a meia-noite de Brasília, múltiplos de cinco. Início incluso e fim exclusivo. Horários iguais permitem o dia todo. Uma janela pode cruzar a meia-noite.

O Worker aplica a política na verificação e antes do SMTP. Fora da janela, uma mensagem já enfileirada volta a ser avaliada após um minuto, sem gastar tentativa. Se a configuração bloquear o aviso, a fila limpa o conteúdo e registra `next_attempt='infinity'` sem preencher `sent_at`. A supressão preserva o limite diário. Não é possível interromper uma mensagem já entregue ao SMTP. O ajuste de prioridade afeta a seleção e a sinalização dos avisos, sem mudar a ordem da fila.

#### Histórico administrativo dos alertas

Aplique a migração EF `20261218190000_FiscalAlertHistory` e os GRANTs de `fiscal.alert_record` e das quatro colunas de `identity.mail_outbox` antes de atualizar a API e o Worker. A conexão usada na varredura também precisa inserir registros em `fiscal.alert_record`. A tabela tem RLS por contratante e empresa. A aplicação restringe a loja e exige fiscal.read, fiscal.manage, sales.read e sales.view_all.

- `GET /fiscal/establishments/{storeId}/alert-history` retorna até 50 itens por página. Use `next` como `before` na página seguinte. O filtro opcional `filter` aceita pending, retry, failed, accepted, suppressed, settings ou unknown. O estado e o total de tentativas vêm da fila atual. A remoção de uma linha da fila deixa a situação desconhecida.
- `POST /fiscal/establishments/{storeId}/alert-history/{id}/retry` recebe `id` UUID v7 da operação e `reason` com 10 a 500 caracteres. Repita o mesmo pedido após perda de resposta. O retorno 202 indica inclusão na fila e 200 indica repetição já registrada. Só o aviso original mais recente daquela categoria e caixa pode iniciar um ciclo adicional após seis falhas. O aviso conserva a contagem e o instante da observação. Verifique a ocorrência e o SMTP antes de solicitar. Há risco de duplicidade após falha na confirmação.

A API valida novamente o destino e as preferências. O Worker aplica a janela de envio e a política vigente antes do SMTP. O aceite pelo servidor não garante recebimento. O histórico começa com a atualização dos serviços, sem reconstrução retroativa. Ele guarda as caixas, o responsável, as justificativas e as configurações anteriores e novas. Restrinja o acesso aos backups e evite dados pessoais nas justificativas. Não copia anexos ou conteúdo da fila.

#### Indicadores de documentos de venda

Use `GET /fiscal/establishments/{storeId}/indicators?from=2026-12-01&to=2026-12-18` com datas inclusivas no fuso America/Sao_Paulo. O período vai de 1 a 90 dias. O parâmetro opcional `model` aceita 55, 65 ou nfse. Exige fiscal.read e sales.read. Sem sales.view_all o resultado considera apenas vendas do próprio usuário.

A série diária agrupa documentos pela criação e consulta a situação atual no monitor. Dias vazios retornam zeros. Atraso pode coincidir com outra categoria. A contagem independe das caixas de e-mail e das tentativas de envio. Uma mudança de estado pode alterar a distribuição de dias anteriores. O painel não mede quantas transições ocorreram em cada dia.

### Classificações por Excel

Em Central Fiscal → Cobertura, selecione de 1 a 100 produtos e exporte o modelo em Classificações por Excel. Preencha apenas Novo NCM (8 dígitos), Novo CEST (7 dígitos ou REMOVER) e Nova origem (0 a 8). Preserve o formato texto e deixe em branco para manter o valor atual. Use uma única aba, sem fórmulas, em .xlsx de até 1 MiB.

O POST em `/tax/coverage/excel/export` recebe uma lista de IDs. O POST em `/tax/coverage/excel/preview` recebe o arquivo binário com Content-Length e retorna erros por linha, alterações e quantidade sem alteração. A validação de formato não confirma enquadramento tributário. Corrija os erros antes da revisão. A planilha define a seleção para a confirmação em `/tax/coverage/classifications`, com controle de versão e auditoria. Os três fluxos exigem fiscal.read, products.read e products.update no contexto autorizado.

### Referências de classificação por estabelecimento

Aplique a migration EF `20261219120000_TaxReferences` antes da API. O JSONB opcional em fiscal.issuer herda o escopo e as políticas do emitente. GET /tax/references exige fiscal.read. POST exige fiscal.manage e substitui a revisão inteira com trava da empresa e controle de concorrência (409). O registro de auditoria identifica loja e revisão. A atualização exige confirmação do gestor. A origem de arquivos enviados é declarada pelo usuário.

Em Cobertura → Referências NCM e CEST, cadastre NCM com oito dígitos e CEST vazio. Depois cadastre os vínculos do CEST de sete dígitos com cada NCM ou prefixo aplicável. Informe descrição, segmento, ato e datas inclusivas. Consulte a [Receita Federal](https://www.gov.br/receitafederal/pt-br/assuntos/aduana-e-comercio-exterior/classificacao-fiscal-de-mercadorias/download-ncm-nomenclatura-comum-do-mercosul) e o [Convênio ICMS 142/18](https://www.confaz.fazenda.gov.br/legislacao/convenios/2018/CV142_18) com suas alterações. Confira manualmente exceções e descrição. Use vínculos exatos quando o prefixo incluir itens excluídos.

Até 20 mil entradas por loja. Ative somente após revisar a cobertura. A validação usa o dia de São Paulo nas correções individuais, em lote e na prévia do Excel para alterações. CEST continua opcional. Sem ativação preserva-se a validação de formato. O produto alterado é compartilhado na empresa, mas as referências usadas são as da loja selecionada. O cadastro não altera a emissão nem reclassifica produtos retroativamente.

### Atualização assistida das referências

Em Referências NCM e CEST → Atualizar tabelas, consulte o [JSON vigente do Siscomex](https://portalunico.siscomex.gov.br/classif/api/publico/nomenclatura/download/json?perfil=PUBLICO) ou envie o arquivo UTF-8. Para CEST, prepare o modelo TSV com as colunas NCM, CEST, Descricao, Ato, Inicio e Fim, separadas por tabulações. Use uma linha por vínculo vigente revisado, datas DD/MM/AAAA e Fim vazio para prazo indeterminado. Não inclua tabulações ou quebras de linha nos campos.

POST /tax/references/preview?kind=siscomex consulta o endereço fixo. Use kind=ncm ou kind=cest com corpo binário e Content-Length até 12 MiB. Exige fiscal.read, fiscal.manage e products.read. A prévia considera produtos ativos da empresa e exibe até 100. O gestor confirma pelo POST de referências com a revisão lida. Uma nova vigência encerra a anterior na véspera. Com a mesma data inicial a entrada é corrigida. Retrocessos e sobreposições bloqueiam o lote. Ausências exigem conferência manual e não provocam exclusões. Não há agendamento ou alteração dos produtos.

### Monitoramento diário de referências

Aplique primeiro a migration EF `20261219140000_ReferenceHistory`. O histórico JSONB em fiscal.issuer segue o isolamento do emitente. Conceda ao Worker leitura do emitente e dos produtos e atualização da coluna classification_history. Configure a seção abaixo com os identificadores do ambiente e uma identidade de serviço para auditoria. Repita Targets com índices consecutivos para outros estabelecimentos.

```text
ReferenceMonitor__Enabled=true
ReferenceMonitor__WorkerId=<uuid>
ReferenceMonitor__Targets__0__TenantId=<uuid>
ReferenceMonitor__Targets__0__CompanyId=<uuid>
ReferenceMonitor__Targets__0__StoreId=<uuid>
```

Desativado por padrão. Ao iniciar e na primeira verificação horária de cada dia de São Paulo, o Worker obtém uma cópia do JSON NCM do Siscomex para os alvos. Falhas permitem nova tentativa horária. O histórico evita duplicar resultados diários entre instâncias. A consulta exige HTTPS de saída. Ausência no arquivo não confirma revogação. Para CEST a análise local usa o vínculo mais recente já iniciado por par NCM/CEST, vencido ou com término nos próximos 30 dias. Não há consulta ao CONFAZ.

Consulte Cobertura → Referências NCM e CEST. GET /tax/references/history exige fiscal.read e products.read. Os 60 eventos mais recentes incluem revisões salvas e verificações, com total de produtos ativos afetados e amostra de até 20 SKUs. Os alertas aparecem na tela. Para receber e-mails, habilite as categorias abaixo. Para revisar mudanças use Atualizar tabelas de referência. O monitor não edita o catálogo.

### E-mail de referências tributárias

Configure ReferenceMonitor, FiscalAlerts e Mail para o mesmo estabelecimento. Nas preferências de alertas, selecione destinatários autorizados e as categorias desejadas. As três começam desmarcadas e respeitam a janela de envio e a prioridade mínima.

- reference_products é crítico quando há produtos afetados.
- reference_changes é um aviso quando há divergências de NCM ou vencimentos de CEST sem produtos afetados.
- reference_unavailable avisa sobre falha de consulta da NCM. A análise local de CEST pode gerar outro alerta.

O Worker consulta a última verificação do dia de São Paulo. O limite é um aviso por categoria, destinatário e estabelecimento por dia. Ao preparar a mensagem, o Worker confere novamente as preferências e a verificação. Uma atualização posterior do cadastro, uma nova verificação ou a mudança de dia invalida o aviso pendente. O resumo contém contagens, sem SKUs ou nomes de produtos. Confira o histórico de alertas para acompanhar a fila.

### Painel de conformidade

Na Central Fiscal → Cobertura, consulte um período, destino e destinatário. O GET /tax/coverage retorna compliance com totais do catálogo ativo da empresa. Cada produto entra em um único grupo. Crítico indica pendência de cadastro, cobertura incompleta ou divergência de referência. Atenção indica cobertura integral que termina nos 30 dias após o período, sem pendência crítica. Regular inclui os demais. A validação de referências segue a ativação da loja e considera o último dia do período (fim inclusivo). Não representa certificação fiscal.

Use status=critical, attention, regular, reference_issue ou reference_expired para filtrar os resultados paginados. A busca não altera os totais. O gráfico mostra produtos afetados nas últimas sete verificações bem-sucedidas do monitor da loja, independente do cenário selecionado. Para correções em lote confira a seleção acumulada entre filtros.

### Histórico diário de conformidade

Aplique a migration EF `20261219160000_ComplianceHistory` antes da API e do Worker. A coluna JSONB compliance_history herda o escopo do emitente. O Worker precisa atualizar a coluna e consultar regras, produtos, unidades e variantes. O ReferenceMonitor existente registra uma medição por estabelecimento por dia de São Paulo, mesmo quando o download NCM falha. O cálculo usa os dados locais de venda interna a consumidor final na data da execução. Não há preenchimento retroativo.

Central Fiscal → Cobertura → Histórico de conformidade consulta GET /tax/coverage/history com fiscal.read e products.read. Filtros opcionais from e to inclusivos. Use excel=true para XLSX. Últimas 90 medições, percentual de regulares sobre produtos ativos, até 20 SKUs de exemplo por movimento. Novos críticos incluem novas entradas críticas. Resolvidos continuam ativos e deixaram de ser críticos, inclusive por mudança para atenção. Os movimentos usam a medição anterior mesmo fora do filtro. A primeira medição e mudanças de UF, regime ou ativação das referências reiniciam a comparação. Dias sem produtos não têm percentual.

### Operações pendentes de estoque na web

Em Saldos → Reservas ativas, use Consumir reserva para revisar a quantidade em unidades de estoque. Nas transferências entre lojas, use Expedir transferência e registre o recebimento ou extravio por linha. Confira a sequência de lotes e séries antes de confirmar. O extravio exige justificativa e permissão de ajuste.

O documento informa pendingLots na ordem de alocação. Cada item pode informar expectedPending em unidades de estoque. O servidor compara o saldo sob a trava da empresa e responde 409 se ele mudou. Reenviar a mesma operação na tela de revisão preserva o UUID. Após fechar ou recarregar a página, consulte o documento antes de iniciar outra operação.

### Séries com lote e alertas de estoque

Aplique a migration EF `20261219180000_SerialBatch` antes de atualizar a API e o Worker. O novo campo opcional batch_code em inventory.lot herda as políticas de isolamento. A entrada de um produto serializado admite batchCode e expirationDate por série. A tela aplica um lote e validade ao grupo de séries informado na entrada. Cada série continua única por variação. Consulte GET /stock/lots?batchCode=B1 para localizar o grupo. A série mantém o lote de origem em transferências.

Em Notificações fiscais por e-mail, selecione a categoria opcional de validade do estoque e prioridade de aviso. Exige também stock.read e products.read para configuração. Use o emitente e os destinatários autorizados de FiscalAlerts, com Mail habilitado. O Worker precisa de leitura em lotes, saldos por lote, depósitos, variações e produtos. Em expiryWindows, cada entrada informa scope (product ou category), id e days de 0 a 365. Até 200 exceções por estabelecimento. O produto prevalece sobre a categoria direta e depois se aplica o padrão de 30 dias. A listagem visual de lotes mantém sua sinalização padrão.

O resumo diário de São Paulo conta uma vez cada lote ou série com saldo positivo no estabelecimento, inclusive vencidos. A fila protege o conteúdo e reconfere o saldo e a política no envio. O e-mail não contém SKUs ou números de série. Valide SMTP em homologação antes de ativar.

### Compartilhamento de pessoas entre duas empresas

O proprietário das duas empresas ativas no mesmo tenant pode chamar `POST /v1/partners/share/{document}` com o documento normalizado da outra empresa. Ambos os cadastros precisam estar vazios, inclusive a lixeira. A repetição do mesmo vínculo retorna 204. Vínculo incompatível ou cadastro existente retorna 409. A operação não migra cadastros existentes nem desfaz vínculos.

A tabela `catalog.partner_catalog` usa chave por tenant e empresa e índice por tenant e catálogo. RLS limita a leitura dos vínculos ao tenant e a inclusão à empresa em contexto. Não há política de atualização ou remoção. Empresas sem vínculo permanecem independentes.

Criação e edição propagam identidade, registros, endereços e contatos na mesma transação, com revisão e sincronização por empresa. O ID é comum. Cliente e fornecedor são papéis inicialmente copiados. Depois, papéis, crédito, condição, código, notas, etiquetas e ativação são locais. Para retirar uma pessoa de uso, inative na empresa. Exclusão de pessoa compartilhada retorna 409.

### Fechamento gerencial por empresa

`GET /v1/ledger/periods/2026-12` lista revisões em ordem decrescente. Uma lista vazia indica competência aberta e revisão zero. Use POST no mesmo caminho com `/close` ou `/reopen` e corpo como `{"id":"019b76da-a800-7000-8000-000000000001","expectedRevision":0,"reason":"Conferência concluída"}`. Gere um UUID v7 por ação e repita o mesmo corpo quando perder a resposta. A reabertura precisa de nova operação e revisão atual. Exige acesso a todas as lojas e a permissão correspondente, `ledger.close` ou `ledger.reopen`.

`ledger.period` guarda transições imutáveis por tenant, empresa e operação. Índice único por tenant, empresa, mês e revisão. RLS forçado para consulta e inclusão no escopo atual. O histórico é auditado e consultado online. O papel de serviço precisa de `USAGE` no schema ledger e `SELECT, INSERT` na tabela period. O gatilho em finance.ledger_pair impede novos pares no mês fechado e devolve `409 period_closed` na API. A operação inteira é revertida. O cliente deve preservar a fila e a data original para revisão. O uso contábil oficial segue pendente de validação.

#### Ajuste autorizado de venda offline

O cliente conserva o corpo original na fila após `409 period_closed`. Com acesso a todas as lojas e `ledger.adjust`, o responsável pode consultar `GET /v1/ledger/late-sales/{saleId}` e autorizar por `POST /v1/ledger/late-sales/approve`. Envie `id` da autorização (UUID v7), `sellerId`, `sale` com o corpo original, `postingDate` em competência posterior aberta até hoje, `amount` igual ao total dos pagamentos, `reason` e `expectedRevision` (zero na primeira autorização). Para dinheiro, indique `cashAccountId` da loja. O reenvio pelo vendedor aplica o ajuste na mesma transação da venda, sem somar à sessão corrente. A emissão e os vencimentos preservam a referência original. O reconhecimento, a baixa imediata e o custo usam a data autorizada. A autorização isolada não efetiva a venda.

A tabela `ledger.late_sale_approval` mantém o histórico imutável por tenant, empresa e operação. Índice único por venda e revisão no mesmo escopo, referências compostas à loja e à conta. O RLS forçado limita SELECT e INSERT à empresa atual. Conceder esses dois privilégios ao papel da API. A revisão é auditada no servidor e não é replicada para as filas comerciais. A venda efetivada segue o feed habitual.

### T13 • Empresarial mensal

A [D31](../../docs/architecture/07-saas.md) acrescenta `canSubscribe`, `payerId`, `monthlyPrice` e, após contratação, `monthlyStartsAt` a `GET /v1/billing/plan`. Ao terminar a avaliação ou contratar diretamente, o contrato mensal deixa `trialStatus` em `unavailable`. Somente o proprietário ativo em todas as empresas confirma na pagadora. Em `POST /v1/billing/plan/monthly`, envie `operationId` (UUID estável), `companyId` igual a `payerId`, `expectedPrice` numérico (499.00) e `trialEndsAt` com o instante retornado durante a avaliação ativa ou nulo fora dela. Na pagadora, o proprietário de todas as empresas também recebe `latestInvoice` com identificação da última fatura, intervalo, total, baixa e reembolso acumulado quando já houver emissão. Guarde o pedido para repetir após perda de resposta. A resposta identifica operação, confirmação, início e preço. Em conflito 409, recarregue a oferta.

Conceder SELECT e INSERT em `saas.monthly_contract` e `saas.monthly_period` à API. Para a rotina periódica, configurar uma identidade técnica em `Billing__Monthly__ActorId` e conexão em `ConnectionStrings__App`. Executar `dotnet Decisao.Api.dll billing-monthly` no diretório publicado com agendador dedicado. Restringir EXECUTE em `saas.monthly_due()` à rotina, cujo papel precisa ler contratos e períodos, gravar períodos, faturas e auditoria. A função lista apenas pares de tenant e pagadora com ciclo iniciado e sem fatura correspondente. Seu proprietário precisa consultar as tabelas sob RLS forçado. A rotina revalida sob bloqueio do tenant e recupera ciclos em atraso. Não aciona provedor financeiro.

### T13 • Execução periódica do faturamento

Escolha uma forma de execução no diretório publicado. Ambas usam `ConnectionStrings__App` de um processo dedicado e `Billing__Monthly__ActorId` com UUID técnico não vazio. Configure a conexão com o papel de faturamento descrito acima, separado do papel HTTP. A execução não precisa de credenciais de pagamento e não abre porta web.

- `dotnet Decisao.Api.dll billing-monthly` executa uma rodada. Retorna erro se houver falha parcial após processar as outras pagadoras.
- `dotnet Decisao.Api.dll billing-monthly-worker` inicia uma rodada imediatamente e aguarda um minuto após cada término. A inicialização normal da API não ativa o serviço.

Monitorar a mensagem de conclusão de cada rodada, a contagem de faturas e falhas e a ausência de novas conclusões. Em falha de banco, verificar conectividade, permissões e migrations antes de repetir. O bloqueio transacional e a chave por contrato e ciclo preservam as emissões concluídas. O serviço tenta novamente na próxima rodada e aceita encerramento pelo host. [Testes do serviço](tests/Decisao.Tests/MonthlyWorkerTests.cs).

### T13 • Cancelamento mensal

Na pagadora, o proprietário de todas as empresas recebe `cancellationOffer` na consulta do plano quando há contrato mensal sem cancelamento. Após revisar o término, envie o objeto completo (`operationId` original, `companyId` e `expectedEnd`) em `POST /v1/billing/plan/monthly/cancel`. Repetir a operação devolve as mesmas datas. Se o ciclo mudou, o erro 409 exige nova revisão. Após o cancelamento a consulta informa `cancelledAt` e `accessEndsAt`. O fim da avaliação continua gratuito. Após o primeiro ciclo começar, o encerramento ocorre no fim do ciclo em curso. Conceder SELECT e INSERT à API em `saas.monthly_cancellation` e apenas SELECT nessa tabela ao faturamento periódico. A [D32](../../docs/architecture/07-saas.md) não altera o histórico de pagamentos.

### T13 • Retomada e nova contratação

Pela [D33](../../docs/architecture/07-saas.md), envie o objeto inteiro da oferta, preservando também `revision`. Para desfazer o cancelamento, envie `restoreOffer` da consulta em `POST /v1/billing/plan/monthly/restore` após revisar o preço e a data original. Não há fatura adicional. No fim do acesso a oferta expira e a resposta 409 exige nova consulta. Se `canSubscribe` estiver disponível novamente, confirme a preço vigente com outro `operationId` e o `previousOperationId` retornado. Não reutilize o identificador anterior. Conceder SELECT e INSERT à API em `saas.monthly_restore` e SELECT ao faturamento. A migration precisa de acesso aos registros históricos sob RLS forçado para associar períodos e cancelamentos à contratação original.

### T13 • Acesso durante a carência

`GET /v1/billing/access` retorna `status` igual a `current`, `grace` ou `read_only` para a assinatura da sessão. Com mensalidade pendente, `dueAt` identifica o vencimento mais antigo e `readOnlyAt` o fim exclusivo da carência, sete dias depois. A consulta do plano inclui `access`. Apenas o proprietário de todas as empresas na pagadora recebe `outstandingInvoice` com a referência e o valor dessa fatura. O aviso da web consulta a situação a cada minuto. A API confere a cada gravação.

Conceder EXECUTE em `saas.oldest_unpaid_monthly()` ao papel da API. A função não aceita argumentos. Seu proprietário precisa ler períodos e baixas do tenant sob RLS forçado. A API permanece sem BYPASSRLS. Distribuir primeiro as versões do mobile e do desktop que mantêm HTTP 423 com `billing_read_only` na fila. Não converter a recusa em descarte ou conflito permanente. Ver [D34 e exceções de acesso](../../docs/architecture/07-saas.md).

### T13 • Conciliação de avisos anteriores à baixa

A [D35](../../docs/architecture/07-saas.md) permite consultar avisos sem baixa na pagadora configurada. Somente em uma instância isolada de homologação com o receptor sandbox ativo, configure `Billing__MercadoPago__Reconciliation__Enabled=true` e os UUIDs internos `Billing__MercadoPago__Reconciliation__TenantId` e `Billing__MercadoPago__Reconciliation__CompanyId`. A primeira rodada ocorre após cinco minutos. Para desativar, remova a ativação e reinicie a instância. A validação automatizada usa o [provedor simulado](tests/Decisao.Tests/PaymentNotificationTests.cs).

### T13 • Reserva de vaga e pagamento simulado

Para os novos cadastros, a [D30](../../docs/architecture/07-saas.md) define Essencial gratuito com duas vagas e uma loja. O proprietário consulta `GET /v1/billing/plan` e confirma a avaliação por `POST /v1/billing/plan/trial` com corpo `{}`. As respostas incluem `plan`, `maxUsers`, `maxStores` (nulo ou ausente para lojas ilimitadas), `trialDays`, `trialStatus` (`available`, `active` ou `expired`) e datas quando houver avaliação. Repetir a confirmação não renova o prazo. A página de configurações mantém o fluxo de assinaturas anteriores quando o contrato Essencial não existe.

Conceder ao papel da API SELECT e INSERT em `saas.subscription` e `saas.business_trial`. O proprietário da função de limite de lojas precisa ler o total de lojas do tenant sob RLS forçado. O papel da API continua sem BYPASSRLS. Limites de novas lojas e usuários retornam 409 com `store_limit_reached` ou `user_limit_reached`. O provisionamento de outros planos e a conversão para plano pago permanecem separados da avaliação.

Pela [D28](../../docs/architecture/06-identity.md), as rotas administrativas usam contas próprias com senha e TOTP. Conceder ao papel da API USAGE no schema `platform`, SELECT, INSERT e UPDATE em `platform.account`, SELECT, INSERT e UPDATE em `platform.session` e SELECT e INSERT em `platform.audit`. O papel de provisionamento também precisa de INSERT em `platform.account`. Preservar o chaveiro do ASP.NET Data Protection em armazenamento protegido e compartilhado entre as réplicas para manter os segredos do segundo fator legíveis após reinícios.

Em ambiente confiável, com a configuração normal da nova API e migrations aplicadas, fornecer `PLATFORM_ADMIN_NAME`, `PLATFORM_ADMIN_EMAIL` e `PLATFORM_ADMIN_PASSWORD` (12 a 256 caracteres) somente ao processo de provisionamento. Executar `dotnet Decisao.Api.dll platform-admin-create` na pasta publicada. O comando cria um administrador e termina. Não guardar a senha no repositório, em argumentos ou logs. Finalizar o cadastro do autenticador no primeiro login.

O [painel](../../admin/README.md) usa POST em `/v1/platform/auth/signin`, `verify`, `refresh` e `signout` e GET em `/v1/platform/auth/me`. A senha retorna apenas o desafio. A sessão só é emitida após validação do código. O token de empresa não autoriza ações da plataforma e o token administrativo não concede acesso às rotas de empresas.

Na [recuperação da plataforma](../../docs/architecture/06-identity.md), `POST /v1/platform/auth/recover` recebe `challenge` e `code` após a senha e devolve outro desafio de configuração. Enviar o novo código TOTP a `/v1/platform/auth/verify`. Os dez `recoveryCodes` aparecem somente na resposta de emissão do conjunto. A redefinição assistida usa `POST /v1/platform/auth/reset-factor` com a sessão de outro administrador, `email` da conta afetada e `reason` de até 500 caracteres. Uma redefinição concluída retorna 204. A própria conta recebe 403 e a ausência de justificativa retorna 422.

O painel de identidade usa `GET /v1/platform/audit`. Os filtros opcionais `actorEmail`, `accountEmail` e `action` selecionam responsável, conta afetada e ação por igualdade. A resposta contém até 20 eventos em `items`. Envie `next` em `after` com os mesmos filtros. Cursor fora do filtro retorna 422. Conceder SELECT em `platform.audit` ao papel administrativo da API, mantendo RLS forçado. Omitir parâmetros de consulta nos logs dos proxies.

O administrador autenticado troca a própria senha com `PUT /v1/platform/auth/password`, enviando `currentPassword` e `newPassword`. O retorno 204 confirma a troca e a revogação das demais sessões e desafios. Senha atual inválida, senha repetida ou tamanho fora de 12 a 256 caracteres retorna 422. Vale o bloqueio temporário por falhas de autenticação.

Use `GET /v1/platform/accounts` para consultar operadores e POST no mesmo caminho para cadastrar outro administrador com `name`, `email` e `password` inicial de 12 a 256 caracteres. O cadastro exige INSERT em `platform.account` e registra o responsável. Conflito de e-mail retorna 409. POST em `/v1/platform/accounts/{id}/block` ou `/v1/platform/accounts/{id}/unblock` retorna 204, inclusive se a conta já estiver na situação solicitada. Alterar a própria situação retorna 403.

Em `/v1/billing/plan` e `/v1/billing/plan/trial`, `usage` contém os totais `activeUsers`, `reservedSeats` e `stores` do tenant. Para obter o agregado de lojas, conceder EXECUTE em `saas.tenant_store_count()` ao papel da API. O proprietário dessa função precisa ler o conjunto completo de lojas sob RLS forçado. A função retorna apenas a contagem e não recebe parâmetros.

`GET /v1/billing/refund-reviews` permite ao proprietário da pagadora consultar pendências agrupadas por fatura, com o maior acumulado e a hora do último aviso. O acesso não concede poderes para contratar nem para encerrar avisos.

Na [API administrativa](src/Decisao.Api/Billing/PlatformRefunds.cs), consulte `GET /v1/platform/tenants/{tenant}/companies/{company}/invoices/{invoice}/refund-reviews` com os três UUIDs. Compare `approvedPaymentId` aos identificadores em `pending`. Para encerrar uma divergência confirmada, envie POST no mesmo caminho com o sufixo `/dismiss`. Informe `paymentId`, `cumulativeAmount` em reais e `reason` com até 500 caracteres, sem dados pessoais ou credenciais. O encerramento retorna 204. Uma justificativa vazia retorna 422. A ausência de baixa, um acumulado desatualizado ou a tentativa de encerrar o aviso do próprio pagamento retorna 409.

Na virada do ciclo, a D23 preserva acessos e exige nova confirmação para contratar adicionais na pagadora. A [migration de aceite](src/Decisao.Infrastructure/Migrations/20261220115510_PreserveInvitationSeat.cs) mantém a reserva até o fim da transação de aceite. Os [testes de vagas](tests/Decisao.Tests/AnnualSeatTests.cs) cobrem uso acima do limite, confirmação pelo preço do novo ciclo e aceite sem vaga livre.

`GET /v1/billing/annual-seats/history` lista as contratações da pagadora, inclusive de ciclos encerrados, para o proprietário ativo de todas as empresas do tenant. Retorna até dez `items` por página em ordem decrescente de ativação e UUID da operação. Envie `next` como `after` até receber `next` nulo. Um UUID fora do histórico retorna 422. Cada item traz a memória de cálculo, `operationId`, `invoiceId`, `paidAt` e `status` (`open`, `paid`, `partially_refunded`, `refunded` ou `no_charge`), o acumulado decimal `refundedAmount` e `refundedAt` quando houver estorno integral. O campo `pendingRefundAmount` mostra o maior acumulado sem baixa correspondente ou nulo quando não há pendência.

`TenantBilling` é interno. O teste `RaceForLastSeatAndDeduplicateProviderApproval` usa conexões concorrentes e aprovações simuladas após a fronteira de verificação. O serviço não recebe notificações públicas, não movimenta dinheiro e não ativa limites em cadastros existentes. Faltam o ciclo da assinatura, o catálogo de planos, a verificação do provedor e o histórico completo de eventos. O identificador estável do ocupante deve ser resolvido pelo servidor.

| Tabela no schema saas | Escopo, chave e política |
|---|---|
| subscription | Uma assinatura por tenant, com referência à versão do plano e limite. Leitura e inclusão no tenant. |
| seat_reservation | Tenant e ocupante, índice de vencimento por tenant. Leitura e inclusão no tenant, renovação restrita a expires_at. |
| invoice | Tenant, empresa pagadora e ID. Leitura e inclusão na empresa. |
| payment | Tenant, empresa pagadora e ID. Uma baixa integral por fatura e unicidade externa de pagamento e evento inicial para o provedor único. Leitura e inclusão na empresa. |
| payment_refund | Tenant, empresa pagadora e ID interno da baixa formam a chave e referência ao pagamento. Índice único do evento. RLS forçado e somente SELECT e INSERT na empresa. Estorno integral auditado sem espelho offline. |
| refund_credit | Chave por tenant, pagadora, baixa e acumulado. Referência à baixa na mesma empresa e índice único do evento. Crédito incremental auditado, RLS forçado, apenas SELECT e INSERT na pagadora, sem espelho offline. |
| refund_notice | Chave por tenant, pagadora, fatura, pagamento externo e acumulado. Referência à fatura e índice único do evento. Aviso auditado com RLS forçado, apenas SELECT e INSERT na pagadora, sem espelho offline. |
| refund_dismissal | A chave e referência ao aviso incluem tenant, pagadora, fatura, pagamento externo e acumulado. RLS forçado com SELECT na empresa e INSERT vinculado ao ator administrativo da transação. Registro auditado sem espelho offline. |

A projeção adicional `saas.seat_claim` acompanha a mesma transação das alterações auditadas de usuário e convite. Chave por tenant, empresa, tipo da origem e ID. Índice por tenant, chave derivada do e-mail normalizado e vencimento. O RLS permite contagem por tenant e escrita por gatilho na empresa atual. A migration exige visibilidade de todos os vínculos para preencher os cadastros anteriores. O papel de serviço precisa de SELECT e INSERT na projeção, UPDATE de expires_at e leitura de subscription e seat_reservation. Sem assinatura configurada, o fluxo anterior permanece sem limite. Com assinatura, o limite excedido retorna 409 user_limit_reached e a transação não envia convite. Não há sincronização desta projeção interna para os aplicativos.

As oito tabelas têm RLS forçado e gravações auditadas. Não integram o espelho comercial dos aparelhos. O papel descartável dos testes recebe SELECT e INSERT nas oito tabelas e UPDATE apenas da expiração da vaga. O provisionamento de planos e faturas em produção exige separar os privilégios da plataforma.

### Vagas anuais proporcionais

A [regra D22](../../docs/architecture/07-saas.md) usa o ciclo anual imutável e a empresa pagadora provisionados pela plataforma. A [migration](src/Decisao.Infrastructure/Migrations/20261219213140_AnnualSeatProration.cs) requer `btree_gist` para impedir ciclos sobrepostos. O proprietário da função `saas.additional_seats(date)` precisa conseguir ler adicionais, pagamentos e reembolsos de todas as pagadoras com RLS forçado. A API continua sem BYPASSRLS. Conceder ao papel da API `SELECT` em `saas.annual_seat_cycle`, `SELECT, INSERT` em `saas.seat_addon` e `EXECUTE` em `saas.additional_seats(date)` e `reporting.owns_all_companies(uuid)`. Restringir a inclusão de ciclos ao provisionamento auditado da plataforma. O teste usa papel próprio com permissão de criar dados sintéticos.

Em `/settings/billing`, a [tela](../../frontend/src/pages/settings/annual-seats.tsx) usa `GET /v1/billing/annual-seats/quote?quantity=2`. Apenas o proprietário ativo de todas as empresas do tenant na pagadora pode simular e confirmar. O POST em `/v1/billing/annual-seats` recebe um UUID estável `operationId` e os campos da simulação `quantity`, `annualUnitPrice`, `activationDate`, `renewalDate` e `expectedTotal` (valor de `total`). A resposta traz a memória de cálculo e o ID da fatura local, nulo se o total arredondar para zero. Um reenvio idêntico devolve o mesmo resultado. Simulação vencida ou reutilização divergente do ID retorna 409. Assinaturas existentes não recebem preço anual presumido. Não há envio ao provedor neste fluxo.

### Pesquisa de venda offline

Os clientes podem enviar `provisionalCode` na criação da venda offline, como `M014-000031` no mobile ou `D03-000124` no desktop. O campo é opcional para preservar o reenvio das filas anteriores. O UUID da operação continua sendo a identidade da venda.

Use `GET /v1/sales-orders?code=M014-000031` ou `GET /v1/sales-orders?code=PV-000001`. A pesquisa exata mantém os filtros de acesso, loja e vendedor. Códigos locais repetidos podem retornar mais de uma venda. Filtre por `storeId` para restringir à loja. Vendas enviadas sem código provisório continuam pesquisáveis pelo definitivo.

### Ranking de produtos

`GET /v1/reports/product-ranking` exige `reports.sales` e respeita a visibilidade de vendas, `storeId`, `sellerId`, `dateFrom` e `dateTo`. O período padrão é o mês atual. O relatório agrega vendas comerciais concluídas por ID do produto, desconta devoluções e ordena pela quantidade líquida em unidades base antes de paginar. Exibe o nome da última venda com quantidade remanescente pela sequência de numeração. O total considera os descontos dos itens e o rateio do desconto geral.

### Totais dos itens de vendas

`GET /v1/reports/sales-item-totals?profit=true&format=xlsx` aceita `json` (padrão), `csv`, `pdf` e `xlsx`. Exige `reports.sales` com os filtros de período, vendedor e loja do ranking. Solicitar lucro ou margem exige também `products.view_cost`. A apuração usa o valor dos itens após descontos e devoluções, sem multiplicar valores por forma de pagamento. Frete e acréscimos do cabeçalho ficam fora da métrica. Cada venda com itens remanescentes entra uma vez no ticket médio. A margem percentual usa o lucro agregado dividido pelas vendas líquidas. Sem receita, a margem fica ausente. O construtor usa `GET /v1/reports` para descobrir indicadores autorizados e envia `columns=grossMargin,netSales`, por exemplo. O servidor valida as chaves únicas e as permissões em cada consulta. A seleção define a ordem na tela, no CSV, PDF e Excel. Sem `columns`, a resposta padrão continua disponível. Com `groupBy=day` ou `groupBy=month`, o JSON contém `totals` e `groups` em ordem cronológica. Cada grupo tem `period` (AAAA-MM-DD ou AAAA-MM) e `values`. Os arquivos incluem a linha de total geral. O padrão é `groupBy=none`. Mais de 366 grupos com vendas retornam 422 com `report_group_limit`.

A [migration de versões privadas](src/Decisao.Infrastructure/Migrations/20261219203726_PrivateReportVersions.cs) exige `USAGE` no esquema `reporting` e `SELECT, INSERT` em `reporting.report_version` para o papel da API. O catálogo identifica o recurso por `privateVersions`. `GET /v1/reports/sales-item-totals/versions?page=1` lista até 25 versões privadas, com `items` e `hasMore`. O POST na mesma rota recebe `reportId`, `operationId`, `expectedRevision` (zero ao criar), `name`, `columns` como lista, `groupBy`, `dateFrom`, `dateTo` e `storeId` opcional. Em conflito, retorna 409 com `report_operation_conflict` ou `report_revision_conflict`. O [teste](tests/Decisao.Tests/SalesTests.cs) verifica reenvio simultâneo e isolamento inclusive com SQL direto.

A [migration de publicação](src/Decisao.Infrastructure/Migrations/20261219204502_ReportSharing.cs) exige um proprietário da função `reporting.owns_all_companies(uuid)` capaz de ler o conjunto completo de empresas e vínculos apesar do RLS. A função usa caminho de busca fixo e falha se a visibilidade estiver limitada. O papel de execução da API mantém RLS, recebe `EXECUTE` nessa função e `SELECT, INSERT, UPDATE (revoked_at)` em `reporting.report_share`. Não conceder BYPASSRLS à aplicação.

O POST em `/v1/reports/sales-item-totals/shares` recebe `id` estável, `reportId`, `revision` e `audience` (`company` ou `tenant`). GET na mesma rota lista modelos recebidos. DELETE em `/v1/reports/sales-item-totals/shares/{id}` revoga. Veja [D21](../../docs/architecture/DECISIONS.md) e o [teste de autorização](tests/Decisao.Tests/ReportSharingTests.cs).
