# Decisões de implementação

Decisões tomadas durante a implementação que não estavam na especificação ou que se afastam dela.
Cada item cita a seção afetada. Só entra aqui o que vale para o código em uso; as stacks e decisões
abandonadas (APIs Quarkus, Rust e Django, as versões anteriores da ASP.NET Core, frontend Metronic, PgBouncer, app desktop Lazarus) estão em
[DEPRECATED.md](DEPRECATED.md).

## API ASP.NET Core em Native AOT: sem EF Core, migrações em SQL (2026-12-16; 02, 09)

Quarta parte: o EF Core saiu da `backend/` e a API passou a ser publicada em Native AOT. Nada muda
no contrato `/v1` (279 testes passam). A imagem AOT passou no smoke (`docker-compose.smoke.yml`:
migração num banco vazio, signup, imagem no S3, PDF, e-mail pelo SMTP). Também foi feita uma
varredura das 138 rotas GET sem parâmetro, e nenhuma deu erro 500.

- **Migrações em SQL** (`Infrastructure/Persistence/Schema/*.sql`). Os arquivos ficam embutidos e
  o `SchemaMigrations` os aplica no início (`MIGRATE_AT_START`), na ordem dos nomes, cada um na sua
  transação e sob advisory lock (1000), para que uma réplica migre de cada vez.
  - Os 20 arquivos saíram do `dotnet ef migrations script`, sem o histórico e as transações.
  - Um banco feito por eles e um feito pelo EF dão o mesmo `pg_dump --schema-only`.
  - O histórico continua em `__ef_migrations_history`, com os mesmos ids. Assim, um banco migrado
    pelo EF segue de onde estava.
  - Para uma migração nova, cria-se `Schema/aaaaMMddHHmmss_Nome.sql`. Uma migração já aplicada
    nunca é editada.
- **O mapa das tabelas sai do esquema.** O `TablesTests` lê o `pg_catalog` do banco migrado
  (colunas, tipos, nulos, identidades, defaults, chave primária) e as propriedades das entidades.
  A ligação é por snake_case (`CostPrice` vira `cost_price`), e uma coluna sem propriedade (ou o
  contrário) reprova o teste. Com isso, uma migração nova que muda uma tabela exige
  `TABLES_WRITE=1`.
  - O teste também gera o `TenantTables.g.cs`. A lista manual não tinha `attachment`,
    `contract_template`, `service_order_answer`, `service_order_question` nem `sync_device`, que
    ficavam fora do guard do `TENANT_SQL_CHECK`.
- **`AppDb`** (scoped) agrupa a `Sql`, o `TenantContext` e a `AuditTrail` do escopo, no lugar do
  `AppDbContext`. Saíram os pacotes do EF, as configurações, o `ef.sh`, a ferramenta `dotnet-ef` e
  o passo do CI que conferia o modelo.
- **`PublishAot` no projeto.** Os analisadores de trim e AOT rodam em todo build, e os avisos
  `IL2026`, `IL3050` e afins são erros. O publish não emite nenhum aviso. O binário tem 67 MB, com
  as bibliotecas nativas (SkiaSharp, QuestPDF, libsodium) ao lado. O ICU continua, por causa do
  pt-BR.
- **Imagem `runtime-deps`.** O estágio de build instala `clang` e `zlib1g-dev` e compila na
  plataforma da imagem, porque o Native AOT não compila para outra arquitetura sem toolchain
  cruzada. Por isso saiu o `--platform=$BUILDPLATFORM`; a CI já constrói só `linux/arm64`, num
  runner ARM64. A imagem final usa `runtime-deps:11.0` com `libfontconfig1` e `curl`, e o
  entrypoint é o próprio binário.
- **Medição** (`bench/README-aspnet-aot-2026-12-16.md`, `paired.sh`, 15 endpoints). A imagem AOT
  atende **1,11×** as requisições da API de antes (EF Core, JIT). A troca do EF sozinha, ainda no
  JIT, dá 1,19×; chega a ~1,4× em vendas, títulos e produto.
  - O AOT custa ~7% em regime estável contra o mesmo código no JIT (0,93×, sem PGO dinâmico), e
    `OptimizationPreference=Speed` não mudou isso.
  - Em troca, o AOT parte em 0,2 s (o JIT leva 1 s; a API de antes, 2,5 s), não tem aquecimento
    (primeira listagem em 19 ms, contra ~100 ms), usa 20–30% menos memória de pico que o JIT
    (metade da de antes) e tem imagem 21% menor (114 MB, contra 145 MB).
  - O AOT foi mantido pela memória e pela partida, que pesam mais no servidor ARM pequeno e no
    deploy do que 7% de vazão numa carga que a API não atinge. Se a vazão passar a importar, o
    mesmo código publica no JIT (`-p:PublishAot=false` e a imagem `aspnet`).

## API ASP.NET Core rumo ao Native AOT: transação, auditoria e sync fora do EF (2026-12-16; 02)

Terceira parte: todas as features já liam e gravavam pela `Sql`; agora a infraestrutura também sai
do EF. Nada muda no contrato `/v1` (279 testes passam).

- **A `Sql` tem a própria conexão**, de um `NpgsqlDataSource` único (singleton). A conexão sai do
  pool só enquanto algo a segura: um comando, uma transação (`Sql.Begin`, com o nível de
  isolamento) ou um `Open`/`Close` de job que precisa da sessão (os advisory locks). Fora disso ela
  volta ao pool, como o EF fazia. Assim uma requisição que chama a ACBr ou o Mercado Pago entre
  duas consultas não prende uma conexão.
- **`Write.Commit` grava a auditoria**: a `audit_revision` na primeira gravação da requisição e os
  `audit_record` (inseridos ou, se a raiz já foi gravada, atualizados com o último snapshot), depois
  o `pg_notify` das tabelas sincronizadas e o commit. Saem o `AuditInterceptor`, o
  `TenantStampInterceptor` (a `Sql` carimba) e o `ChangeNotes` (a `Sql` marca as tabelas
  sincronizadas). O `TenantSqlGuard` vira só a verificação estática que a `Sql` e os relatórios
  chamam.
- **Relatórios, insights e health** usam a conexão da `Sql` (`Connection()` devolve um *hold*), sem
  `GetDbConnection`.

## API ASP.NET Core rumo ao Native AOT: SQL sem EF, começando pelo CRUD genérico (2026-12-16; 02)

Segunda parte da preparação para o Native AOT: a troca do EF Core começa pelo CRUD genérico. Nada
muda no contrato `/v1` (279 testes passam).

- **Npgsql direto, com mapeadores gerados, e não o Dapper.AOT.** O Dapper.AOT 1.1.0 gera os
  interceptadores no .NET 11, mas lê uma coluna `date` em `DateOnly` por `Convert.ChangeType` e
  quebra, porque o Npgsql informa `DateTime` como tipo da coluna. O `[TypeHandler]` que deveria
  resolver isso é ignorado pelo código gerado. O princípio é o mesmo, código gerado sem reflection,
  com controle total de `DateOnly`, arrays e jsonb.
- **O mapa das tabelas é gerado** (`Infrastructure/Persistence/Tables.g.cs`, `Table<T>.Map`). Cada
  entidade tem suas colunas (a chave primeiro), o `insert`, o `update` e o `delete` com parâmetros
  posicionais, o leitor da linha (`GetFieldValue<T>` por coluna), os binders com o `NpgsqlDbType` da
  coluna e a comparação das linhas (`Same`, para não gravar o que não mudou). `TablesTests` escreve o
  mapa (`TABLES_WRITE=1`) e reprova se ele estiver diferente; a fonte é o esquema do banco.
- **A camada `Sql`** (scoped) tem a conexão e a transação da requisição. Os valores interpolados
  num `FormattableString` viram parâmetros, nunca texto do SQL (`Raw` marca um fragmento feito pela
  API). As leituras pelo mapa (`List`, `First`, `Find`, `Exists`, `Count`, `Children`) põem o
  `tenant_id` da requisição. As gravações (`Insert`, `Update`, `Delete`, `Save`, `SaveChildren`, em
  lote numa ida ao banco) põem a empresa e os carimbos e recusam a linha de outra empresa. Todo
  comando passa pelo guard do `TENANT_SQL_CHECK` e marca as tabelas sincronizadas que grava.
- **O CRUD genérico é SQL.** `ListQuery` gera o `WHERE` e o `ORDER BY` com os mesmos operadores, sem
  árvores de expressão. Os recursos declaram os filhos em `Load` (uma consulta por tipo de filho,
  na ordem de antes) e `SaveChildren`, a visibilidade em `Scope`, e os filtros extras em
  `FilterList`, os quatro em SQL. Lixeira, revisões e restauração leem a auditoria por SQL. O PUT
  relê o registro como estava para comparar e gravar só o que mudou.

## API ASP.NET Core rumo ao Native AOT: JSON, OpenAPI e FastEndpoints (2026-12-16; 02)

Primeira parte da preparação da `backend/` para o Native AOT; a troca do EF Core veio nas partes
seguintes. Nada muda no contrato `/v1`: os 278 testes passam, e o documento OpenAPI
é o mesmo de antes (só trocou a numeração de três nomes repetidos, como `PartnerRequest2`).

- **JSON só por metadados gerados no build.** `Common/Json/ApiJsonContext.cs` (gerador do
  System.Text.Json) é o único resolver das opções da API, sem fallback por reflection: um tipo que
  falta lá dá `NotSupportedException`. `JsonMetadataTests` lista os pedidos e as respostas dos
  endpoints que faltam no contexto, e `SYSLIB1031` (dois tipos com o mesmo nome) é erro no build. As
  chamadas usam `JsonConventions.Serialize`, `Deserialize`, `ToNode` e `Result` (por `JsonTypeInfo`).
  As views fiscais, que eram objetos anônimos, usam `JsonConventions.Object(("chave", valor), ...)`.
- **O OpenAPI é um arquivo do build** (`Common/Http/openapi.json`, embutido e servido
  pré-comprimido por `OpenApiFile`). O FastEndpoints.Swagger (NSwag) e o `OpenApiConventions` saíram
  da API e ficaram nos testes: `OpenApiTests` gera o documento a partir dos endpoints e reprova se o
  arquivo estiver diferente. Depois de mudar um endpoint: `OPENAPI_WRITE=1 dotnet test --filter
  OpenApiTests`.
- **FastEndpoints sem varredura do assembly**: o `FastEndpoints.Generator` gera o `DiscoveredTypes`
  e os dados do binding dos pedidos (`AddFastEndpoints(DiscoveredTypes.All)`). O
  `GenerateSerializerContexts` do FastEndpoints 9.0.0 não foi usado porque gera código que não
  compila neste projeto (nomes sem namespace e `List<TResponse>` aberto).
- **O que ainda impede o AOT é o EF Core**: os 273 avisos do `dotnet publish -p:PublishAot=true` vêm
  do EF ou das árvores de expressão LINQ para o EF (o `ListQuery` incluído), e o binário nativo para
  na subida com "Model building is not supported when publishing with NativeAOT". Sem o banco, o
  binário nativo já serve health, OpenAPI, Scalar, as validações e os erros, e sobe em ~0,2 s
  (contra ~0,9 s com o JIT), com a mesma memória. A imagem Docker segue com o JIT até a troca do EF.

## Contingência off-line da NFC-e no PDV do desktop e do mobile (2026-12-15; 11 §14.6, 12 §4.5, 13 §4.6)

- **O certificado A1 também no caixa**, guardado selado pelo próprio app desktop (como a sessão),
  e não pela API: a API continua sem guardar o `.pfx` (11 §1). A nota em contingência tem de sair
  sem internet, com o QR code da versão 3 off-line assinado com a chave privada, e só o caixa pode
  assinar sem rede.
- **A ACBr monta e assina o XML na volta da conexão**: a API manda o mesmo corpo da NFC-e com o que
  o caixa decidiu (`infNFe.Id` com a chave, `cNF`, `cDV`, `tpEmis` 9, `dhEmi`, `dhCont`, `xJust` e o
  `infNFeSupl.qrCode` impresso), campos que a ACBr aceita em vez de gerar. O caixa não monta o XML.
  Isso deixa uma premissa para o teste no sandbox: a ACBr tem de autorizar com a chave pedida. A
  API confere a chave autorizada e avisa (`contingency_key`) se ela vier diferente.
- **Uma série por caixa**, dada pela API (`nfce_station`, a menor livre que não é a da API, de outro
  caixa ou de notas antigas): o caixa numera sem falar com ninguém e o número nunca colide.
  O próximo número vem da API a cada sincronização e o caixa nunca volta atrás do que usou.
- **Os endereços do QR code e da consulta vêm da última NFC-e autorizada** no ambiente (o XML da
  ACBr os traz), em vez de uma tabela por estado: o caixa só entra em contingência depois da primeira
  nota online.
- **A nota rejeitada em contingência volta com o mesmo número e a mesma chave**: foi o que o consumidor
  levou impresso. A API guarda a contingência no documento (`contingency` jsonb) e o "Emitir de novo"
  a reaproveita.
- **Também no mobile** (13 §4.6): o celular é um PDV como o caixa (o id do aparelho na sincronização
  é o id do PDV). O `.pfx` é aberto com o `node-forge` (o Hermes não tem Web Crypto) e só a chave
  privada fica, em PEM, no banco SQLCipher do aparelho, cuja chave está no SecureStore: o SecureStore
  sozinho não comporta o certificado (o limite de ~2 KB por valor no Android). Sem o certificado, a
  venda offline do celular emite a NFC-e online quando sincroniza, como antes.
- **A inutilização do número descartado é pedida pelo aparelho** (2026-12-16), na fila, quando ele
  descarta a venda (ou o pedido da nota): só ele sabe que o número impresso não vai chegar. A API não
  varre buracos da série do PDV, porque um número que ela não conhece pode ser de uma venda que ainda
  está na fila de um aparelho sem internet. O número de uma nota que a API tem nunca é inutilizado
  (`409 fiscal_number_used`), o que cobre a resposta perdida. Um pedido por número, sem juntar
  faixas: o descarte é raro e cada um sai na hora.

## NFC-e pela ACBr API (2026-12-15; 11 §14)

- **O mesmo `fiscal_document`** (`kind` `nfce`) e o mesmo job da NF-e, com o corpo montado pelo mesmo
  código (o modelo é um parâmetro): o que muda no modelo 65 (CFOP interno, `indPres`, frete em
  `vOutro`, `dest` opcional, texto de homologação no primeiro item) fica num lugar só.
- **Uma nota de mercadoria por venda**: NF-e ou NFC-e, não as duas (`409 fiscal_document_exists`).
- **Numeração e série próprias** (`nfce_series`, `nfce_next_number_*`), e a inutilização escolhe o
  modelo (`fiscal_event.model`), porque são faixas diferentes na SEFAZ.
- **QR code versão 3 por padrão**: sem CSC, a ACBr gera o QR v3 (NT 2025.001); o CSC é opcional e
  fica selado, para os estados que ainda pedem a versão 2.
- **A contingência off-line** veio depois, só no desktop (a seção acima).
- **Só nos canais presenciais** (`counter`, `pos`, `mobile`, `desktop`, `field`); o canal `field`
  vai com `indPres` 5.
- **No desktop, a NFC-e vai pela fila de envio** (12 §4.4), logo atrás da venda, e não por uma
  chamada direta: a venda feita sem internet tem a nota pedida quando a conexão volta, na ordem, sem
  outro mecanismo. O PDV espera a autorização por até 30 s e imprime o DANFE NFC-e com os dados do
  `print` da API; depois disso imprime o comprovante sem valor fiscal e a nota segue sozinha. Ligada
  por computador (`pos.nfce`), porque nem todo caixa da loja imprime.
- **No mobile, a venda online pede a NFC-e na tela de sucesso, e a offline pede pela fila** (13 §4.5):
  a venda do celular já sobe direto quando há conexão (13 §4.1), então a nota também. A fila só
  entra para a venda gravada no aparelho, como no desktop. O documento fica no `meta`, sem tabela
  nova: só a tela de sucesso o lê.
- **QR code impresso**: o QRCoder gera os módulos; o Windows os desenha no `PrintDocument` e o CUPS
  recebe o comprovante em PostScript, porque o texto puro do `lp` não desenha imagem e 42 colunas
  não cabem um QR em caracteres.
- **O cupom traz a NFC-e** (`print.nfce`): autorizada, o cupom da venda mostra a chave, a consulta e
  o QR, além do PDF da ACBr.

## Rastreamento por número de série ou lote/validade (2026-12-15; 03 §6; 04 §6.3)

- **Opcional por produto** (`products.tracking`: `none`, `serial`, `lot`), e só muda com o estoque
  zerado: assim o saldo do produto é sempre a soma dos seus lotes, sem lote "desconhecido".
- **Número de série é um lote de 1 unidade** (`stock_lots.kind`): uma tabela de lotes, um saldo
  por lote e depósito (`stock_lot_balances`) e o vínculo com o kardex (`stock_movement_lots`) servem
  aos dois. O caminho do lote (`GET /stock/lots/{id}/trace`) é o kardex filtrado pelo lote, ligado
  aos documentos e aos parceiros: o fornecedor do recebimento e o cliente da venda e da OS.
- **Lotes como `jsonb` nos itens** dos documentos (recebimento, venda, OS, transferência) em vez de
  tabelas filhas: viajam no mesmo corpo do item, e a verdade do estoque fica em
  `stock_movement_lots`. Opcionais no rascunho, exigidos ao mover o estoque.
- **`stock.MoveLines` continua o único caminho do estoque**: valida os lotes de cada linha e os move
  depois dos saldos, travando os lotes em ordem (como os saldos), na mesma transação.
- **Sem lotes, só onde não dá para exigir**: a venda offline, os estornos e os cancelamentos de
  documento concluído (que devolvem os lotes do movimento original quando os há).
- **Inventário sem rastreados**: contar por lote pediria uma contagem por código; o acerto deles é o
  ajuste com lotes. Fica para depois a contagem por lote.
- **Lista em ordem de validade (FEFO)**, para a tela e para quem escolhe o lote na saída.
- **Na API .NET também** (`backend/`): as mesmas tabelas (migração EF `StockTracking`), as mesmas
  regras em `StockService` (`Features/Stock/Lots.cs`, `StockLots.cs`) e as mesmas rotas
  (`LotViews.cs`), com o snapshot do contrato atualizado. As datas do lote entram como texto, para
  uma data inválida ser `422` no campo do lote, como na Go, e não o `400` da leitura do corpo.
- **No app mobile também** (07 §2.9): os lotes nas linhas da venda e nas peças da OS (digitados,
  lidos pela câmera ou escolhidos entre os da loja), o código lido que não é produto procurado como
  lote, os lotes no detalhe do produto e as telas de busca e do caminho do lote. Os lotes não entram
  na sincronização: são consultas online, e a venda offline segue sem eles, como a API já aceita.
- **No desktop também** (12 §4.1, §5.1): o PDV pede o lote ou a série ao entrar o produto rastreado
  (F7 depois), aceita o código da série lido no campo de busca, manda os lotes no item e os imprime
  no comprovante; a consulta e o caminho ficam em "Lotes e séries". Como a venda do desktop sobe
  sempre com `offlineAt`, a API a aceita sem lote: o PDV pede a confirmação do operador para fechar
  uma linha sem lote e recusa os lotes que não somam a quantidade (a API os recusaria na fila).
- **NF-e de saída** (11 §5): o grupo `rastro` (`nLote`, `qLote`, `dFab`, `dVal`) vai em cada item com
  os lotes que têm as duas datas (as do lote no estoque) e número de até 20 caracteres, como o
  layout 4.00 exige. Número de série não é lote para a SEFAZ (o `rastro` é para medicamentos,
  alimentos e afins), e um lote sem as duas datas ou com número mais longo também não cabe: esses
  vão no `infAdProd` do item ("Nº de série SN1, SN2", "Lote L3 (1) val. 31/03/2027"), para a nota
  dizer o que saiu sem ser rejeitada. Vale para a venda e para as peças da OS (Go e .NET).
- **NFC-e** (11 §14): monta o `rastro` e o `infAdProd` da mesma forma.

## API ASP.NET Core de volta (2026-12-14; 02)

A API ASP.NET Core voltou para `backend/` (da tag `archive/aspnet-api-2026-11-19`) e foi levada ao
**.NET 11** e à **paridade com a API Go**: serve as mesmas 483 rotas do contrato `/v1`, com as
mesmas respostas. A produção continua na Go (`api/`); a `backend/` é uma segunda implementação do
mesmo contrato, com banco, imagem e deploy próprios.

- **Stack**: FastEndpoints 9, EF Core 11 com Npgsql (snake_case), QuestPDF e SkiaSharp, xUnit com
  Testcontainers (PostgreSQL 18). O SDK é o do `backend/mise.toml`.
- **O contrato é o da Go.** `backend/tests/Decisao.Api.Tests/Contract/openapi.json` é o documento
  OpenAPI da API Go (`/openapi/v1.json`); os testes conferem cada resposta JSON contra ele
  (propriedades obrigatórias, tipos, enums, nada fora do schema) e que toda rota dele é servida.
  `Contract/pending.txt` (rotas ainda não servidas) está vazio; `Contract/known.txt` guarda as duas
  diferenças aceitas (`SessionView.ip` e `SessionView.userAgent` nulos). Uma rota nova na Go: copiar
  o documento para lá e portar a rota e os seus testes (`api/internal/e2e` → `Features/*Tests.cs`).
- **Banco próprio, sem row level security.** As migrations são do EF Core
  (`Infrastructure/Persistence/Migrations`), com o mesmo schema da Go (tabelas, colunas, checks e
  índices), aplicadas pela API ao subir. O isolamento é o filtro global do EF por `tenant_id`; nos
  testes, `TenantSqlGuard` reprova um comando numa tabela de empresa sem `tenant_id`. Os dois bancos
  não são trocáveis: cada API migra o seu.
- **O que entrou nesta volta** (o que a Go ganhou de 2026-11-19 a 2026-12-14): verificação em duas
  etapas, questionário e contratos da OS e da venda, chamados de suporte e contato do site, a
  sincronização do app (`/v1/sync`), parceiros, comissões, repasses, dashboard e relatórios da
  plataforma, anexos da OS, os pagamentos da entrega da OS, a lista nacional de serviços, a
  **emissão fiscal** pela ACBr API (NFS-e, NF-e, carta de correção, inutilização, a NFS-e das
  faturas da plataforma e o limite de notas do plano), a limpeza diária dos arquivos órfãos do
  storage e as correções da revisão de segurança (entre elas, na cobrança: um pagamento menor que a
  fatura não a quita, a assinatura do webhook vale por 5 minutos e sem o segredo o webhook fica
  desligado, e o id do pagamento só aceita dígitos).
- **Deploy** como o da Go, em `backend/`: a imagem `<DOCKER_USER>/api-dotnet` (`backend.yml`, com
  o smoke test da imagem antes do push), `docker-compose.prod.yml` (projeto `decisao-net`, container
  somente leitura e sem capabilities), `docker/update.sh` pelo cron (backup antes de cada imagem
  nova e volta sozinha para a imagem anterior) e `docker/backup.sh`.
- **Desempenho**: no benchmark de 2026-12-14 (`bench/README-go-vs-aspnet-2026-12-14.md`, as duas com
  os mesmos dados, 15 endpoints) a Go serviu 1,50× as requisições da .NET 11 (média geométrica; era
  1,45× com a .NET 10) e ganhou em 14 de 15, com 0,14 a 0,63× a CPU por requisição. `dashboard`
  (2,03×, era 1,19×) e `signin` (1,17×, era 0,90×) pioraram em relação à Go e não foram
  investigados.

## Desktop em C# e Avalonia (2026-12-10; 12)

O app desktop Lazarus (só Windows, 32 bits, instalador próprio) foi **arquivado** e refeito em
**C# (.NET 10) com Avalonia 12**, com as mesmas funções, para sair na **Microsoft Store** (MSIX) e
ter uma versão **Linux** (AppImage) para baixar. MVVM com o CommunityToolkit.Mvvm e o banco local no
**EF Core com SQLite** (as migrações do EF no lugar das numeradas à mão); o resto do desenho (o sync,
as regras offline, a fila) não muda, nem as rotas da API. Os computadores com o app Lazarus não
migram (não havia uso real): o app novo começa vazio. Como recuperar o Lazarus: DEPRECATED.md §5.
As releases do GitHub continuam em `decisao/atende-windows` (a página de downloads do site aponta
para lá), a partir da 0.3.0. Em 2026-12-11 entrou o **macOS**, distribuído pela **Mac App Store**
(App Sandbox, o segredo no Keychain pelo Security.framework, só Apple Silicon na loja).

## API Django arquivada (2026-12-05)

De 2026-11-19 a 2026-12-05 o repositório desenvolveu duas soluções do mesmo ERP lado a lado: a
**decisao.net** (API Go em `api/` e os clientes separados) e a **taligent.com.br** (`one/`, um
monólito Django + DRF com o mesmo contrato `/v1`). Em 2026-12-05 a API Django foi **arquivada** e
o repositório voltou a ser uma solução só, a decisao.net. Uma regra ou uma rota nova entra só na API
Go. Como recuperar a `one/`, a sua stack e as diferenças conhecidas: DEPRECATED.md §1.

## App mobile (2026-11-20; 07)

- **Pasta `mobile/`** (não `app/`), como as outras pastas, que dizem o que são.
- **Fala com a API Go**, ao lado da web, do painel e do site.
- **Expo SDK 58** (o estável de hoje), não o 53 do template: a atualização coube em ajustes de
  configuração e de tipos (07 §2.3), sem trocar a navegação, os componentes nem o tema.
- **Só pt-BR**, como o web: sem `en`, `fr` nem troca de idioma (07 §2.4).
- **Uma loja, sempre:** o web deixa ver "todas as lojas"; o app, onde se vende e se abre OS,
  pede uma quando a pessoa vê mais de uma (07 §7).
- **A marca é a do web:** o ícone e as cores saem do `frontend/public/favicon.svg` e do `primary`
  do web; nada da Creative Tim fica no app.
- **Lint do Expo** (`eslint-config-expo`, ESLint 9): o do template já não rodava.
- **Os saldos dos cards numa chamada:** `GET /stock/balances` aceita `productId` repetido (até
  100) em vez de uma chamada por produto ou de um campo de saldo na lista de produtos.
- **A venda no app é a do PDV do web**, com menos campos: desconto % por linha e geral, sem
  desconto em valor, frete, vendedor nem condição de pagamento; o preço só muda com
  `sales.discount_override` (no web, qualquer um digita e o servidor barra acima de 10%).
- **O carrinho fica no aparelho** (por empresa e loja) e some quando a pessoa sai; nada é concluído
  sem conexão.
- **O comprovante é um PDF de 80 mm** feito no aparelho com o layout do web, compartilhado; a
  impressão Bluetooth fica para depois.
- **Offline só de leitura e só do que já foi visto:** o detalhe do produto fica no aparelho por uma
  semana; a busca precisa de conexão. A F13 (13) troca isso pelo modelo do desktop: banco local,
  venda e OS offline para quem tem `sales.offline` e `service_orders.offline`; a F13.1 (APIs) está
  feita; a F13.2 e a F13.3 trouxeram o banco local às telas de leitura (estoque, clientes, OS), a
  fila de envio e a entrada sem conexão. A F13.4 e a F13.5 trouxeram a venda e a abertura de OS sem
  conexão; o resto da OS segue online.
- **A venda online não passa pela fila** (13 §4.1): sobe direto, com o id do app, e um erro da API
  aparece na tela; só sem conexão (ou com a conexão caindo no envio) ela fica no aparelho, e o mesmo
  id evita a venda dobrada. Assim a fila só guarda o que não tinha como subir.
- **Sair apaga o banco local** da empresa (e pergunta antes quando há itens que não chegaram); a
  sessão que vence sozinha não apaga, para a fila subir quando o usuário entrar de novo.
- **As OS no app são as do web**, com as mesmas transições; atribuir o técnico depois de aberta fica no web.
- **Fotos numa fila do aparelho:** a OS abre sem esperar as fotos, que sobem quando houver conexão;
  uma recusada pela API (OS cancelada) sai da fila, e sair do app a apaga.
- **A assinatura é opcional no app**, como na API: a obrigatória fica para as configurações da empresa.
- **O convite abre por cima de tudo:** o aceite aparece em qualquer estado da sessão (saído, conectado
  ou escolhendo empresa), com as regras do web, em vez de uma rota de cada navegador.
- **A biometria só destrava a sessão mantida:** é uma preferência do aparelho, pedida ao abrir o app
  (não ao voltar do segundo plano, por ora), e sair a desliga.
- **Ainda não:** ativar a verificação em duas etapas pelo app.

## Questionário e fotos da abertura da OS (2026-12-02; 04 §11.4.1)

- **Perguntas por empresa, com permissões próprias** (`service_order_questions.*`): o owner, o
  admin e o gerente cadastram; quem abre ou atende OS (vendedor, técnico) só lê. Os perfis das
  empresas que já existiam ganharam as permissões pela migration.
- **Três tipos:** texto livre, sim/não (guardado `Sim`/`Não`, para sair igual em toda tela e
  impressão) e escolha entre opções. Sem número, data ou múltipla escolha por enquanto.
- **A resposta guarda o texto e o tipo da pergunta**, para a OS continuar como foi respondida quando
  a pergunta muda. A pergunta respondida não é excluída (FK): é desativada.
- **Obrigatória só na abertura com conexão:** a OS aberta offline (`offlineAt`) não é recusada por
  falta de resposta, porque o desktop e o celular podem não ter as perguntas novas, e o desktop ainda
  não tem o questionário. Editar a OS não volta a exigir.
- **As fotos continuam em `/attachments`**, enviadas depois do `POST` (a web no mesmo clique, o
  celular pela fila), em vez de multipart na criação: a OS abre mesmo se uma foto falhar.

## Contratos da venda e da OS (2026-12-03; 04 §8.1)

- **Um contrato por tipo e por empresa** (`contract_template`, índice único em `kind`), sem
  versões nem um por loja; sem ele, o texto padrão da plataforma. Os textos padrão ficam no código
  (`api/internal/contracts/defaults.go`), não no banco, para
  melhorarem para todas as empresas que não personalizaram. Devem passar por uma revisão jurídica.
- **Preenchido pela API**, como o total por extenso: o `/print` traz o texto pronto, e todo cliente
  que o imprimir sai igual, sem repetir a formatação (CPF, endereço, valores) em cada um. O editor só substitui os exemplos na prévia.
- **Texto simples, não HTML:** `# título`, `**negrito**` e parágrafos. Imprime igual em qualquer
  cliente, não precisa de sanitização e cabe numa área de texto; tabelas, listas e imagens ficam
  de fora.
- **Campo desconhecido é recusado** (`422`) ao salvar, em vez de sair em branco na impressão; o
  campo sem valor no documento sai como uma linha para preencher à mão.
- **Sem cópia no documento:** a reimpressão usa o texto atual da empresa e os dados atuais do
  cliente. O contrato assinado é o papel (ou a sua foto em `/attachments`).
- **Permissões próprias** (`contract_templates.*`) para o owner, o admin e o gerente, dadas pela
  migration aos perfis que já existiam; ler o contrato pronto vem com a impressão (`sales.read`,
  `service_orders.read`).
- **A impressão da OS abre sozinha ao abrir a OS** na web, numa aba nova; a da venda, não (o
  contrato vem no A4, por padrão fora dos orçamentos).
- **Ainda não:** o contrato na impressão do celular e do desktop, e na OS aberta offline (o
  desktop e o celular não têm o texto da empresa no aparelho).

## Verificação em duas etapas dos usuários (2026-11-20; 02 §5.6)

- **Opcional, por usuário:** nenhuma empresa a exige por enquanto.
- **Aplicativo autenticador e códigos de recuperação:** o TOTP já usado pelos operadores, mais 10
  códigos de uso único, mostrados uma vez. Sem SMS nem e-mail como segundo fator.
- **Emergência:** um proprietário de qualquer empresa em que a pessoa é membro ativo pode desligar,
  e o suporte também (com motivo). A pessoa recebe e-mail, as sessões dela acabam e fica no
  histórico (do vínculo ou da plataforma).
- **Os dois passos:** a senha dá um desafio de 5 minutos (outra audiência do JWT), trocado pelos
  tokens com o código. Códigos errados contam no mesmo bloqueio das senhas erradas.

## Build do iOS (2026-12-15; 07 §3.2)

- **Nativo no GitHub Actions, sem EAS**, como o APK: `xcodebuild` num runner macOS, sem conta da
  Expo nem minutos de build de terceiros. Vai para o TestFlight; a publicação na App Store é feita
  à mão no App Store Connect.
- **Assinatura manual** com o certificado e o perfil nos secrets, não a automática: a automática
  criaria um certificado a cada build. Só o target do app é assinado.
- **`buildNumber` = número da execução do workflow**: cresce sempre, também quando a mesma versão
  é refeita, que o App Store Connect recusaria com o mesmo número.

## Entrar com o Google e com a Apple (2026-12-15; 02 §5.7)

- **Por usuário, não por empresa:** a conta é global (pode estar em várias empresas), como a
  verificação em duas etapas. O e-mail e a senha continuam valendo sempre.
- **Vínculo automático pelo e-mail verificado** no primeiro login social, com e-mail de aviso; um
  e-mail diferente se vincula em Minha conta, já com a sessão. **Sem cadastro pelo provedor:** a conta
  nasce no cadastro da empresa ou no convite, que pedem dados que o provedor não dá.
- **ID token conferido na API** (JWKS do provedor), sem o fluxo de código OAuth no servidor: a
  mesma rota serve o web e o app, e a API não guarda segredo de cliente.
- **A verificação em duas etapas continua** depois do login social: o provedor prova o e-mail, não
  substitui o segundo fator que a pessoa ligou.
- **Desativar a pedido:** o proprietário (pela tela de Usuários) e o suporte (pelo painel, com
  motivo) desligam; isso desvincula as contas e encerra as sessões. Quem desligou fica gravado
  (`owner` ou `platform`): o proprietário não reativa o que o suporte desligou, nem o de quem está em
  outras empresas, porque a decisão vale para a conta toda.
- **Apple só no web e no iOS:** no Android do app, só o Google (a Apple não tem folha nativa lá).

## Chamados de suporte (2026-11-19; 04 §15)

- **Quem vê:** o usuário vê os seus; `support.manage` (dono e administrador, uma permissão nova
  dada aos administradores das empresas existentes por migração) vê todos os da empresa.
- **Situações:** `waiting_support`, `waiting_user` e `closed`: a vez de quem responde, sem um
  "em andamento" que ninguém atualiza. Só o operador encerra; a resposta do usuário reabre até 7
  dias depois (depois, `409 ticket_closed` e um chamado novo); a do suporte reabre sempre.
- **Arquivos:** até 5 por mensagem, imagens ou PDF pelo conteúdo, guardados como vieram (sem o
  processamento das imagens do catálogo) e lidos por links assinados. **10 MB no total por
  mensagem**, não por arquivo: o limite do corpo (`MAX_BODY_BYTES`, 11 MB) vale para todas as
  rotas, e subir só o das mensagens não tem como no fiber sem ler o corpo antes.
- **E-mails nos dois sentidos:** à equipe (`SUPPORT_EMAIL`) e ao usuário; responder ao e-mail
  não chega a lugar nenhum (o texto pede para usar o botão).
- **Tabelas globais** com `company_id`, como as faturas: o operador lê todas sem trocar de
  empresa, e a empresa filtra pela sua.

## Estrutura

- **Pastas na raiz** (01 §3): `api/` (API em Go), `admin/` (painel), `frontend/` (web) e `website/`
  (site institucional), cada uma um projeto independente com o seu workflow em `.github/workflows/`.
  O app mobile (07) fica em `mobile/` e o desktop (12) em `desktop/`. `examples/` guarda referências que não são build: o template
  do app mobile (`examples/mobile`), o template de origem do site (`examples/website`) e o serviço de
  documentos fiscais (`examples/dfe`, planejamento da emissão fiscal, fora da v1).
- O docker-compose de dev da API fica em `api/docker-compose.yml` (PostgreSQL 18, RustFS, a API e o
  pgAdmin), o de produção em `api/docker-compose.prod.yml`, e o CI em `.github/workflows/api.yml`.

## API em Go (02)

- **Go com fiber v3 (fasthttp), pgx/v5 (`pgxpool`), sqlc, shopspring/decimal e
  go-playground/validator**, em vez de um framework com ORM. O CRUD genérico
  (`internal/core/resource.go`) atende os cadastros, e as consultas fixas são SQL escrito à mão,
  geradas pelo sqlc em `internal/dbq`. Escolhida contra a API ASP.NET Core e a Rust no benchmark de
  2026-11-14 (1,45× e 1,7× as requisições, a menor CPU por requisição; DEPRECATED.md).
- **As empresas nas mesmas tabelas, filtradas por `tenant_id`** (02 §6), em vez de um schema por
  empresa: `tenant_id` em cada tabela de empresa, sem default (todo `insert`
  o informa), chaves e FKs compostas começando por ele, e toda consulta da API filtrando por ele. As
  migrations rodam uma vez, e não uma vez por empresa, e um prepared statement serve a todas. O
  isolamento fica no SQL da API, guardado nos testes: `core.TenantGuard` reprova o comando que cita
  uma tabela de empresa sem o filtro, e `isolation_test.go` chama cada rota com os ids de outra
  empresa. As leituras não abrem transação.
- **Migrations pelo Atlas, aplicadas pela própria API ao subir** (02 §18.1): `db/schema.sql` é a
  fonte da verdade, o Atlas escreve a migration pela diferença, e a API aplica as que faltam sob um
  advisory lock, recusando um `atlas.sum` que não confere. Sem serviço `migrate` à parte: um papel
  com login, dono do database, sem superusuário.
- **Row level security por baixo do filtro (2026-12-05; 02 §6.1)**, do jeito mais barato medido em
  `bench/README-rls.md`: a política estrita (`tenant_id = app.tenant_id`, cerca de 0,06 µs por
  linha lida, contra 0,15 µs da que também abria tudo com a empresa vazia); os contextos globais
  como o dono das tabelas, que não está sob ela (tabelas sem `force`), em vez de um segundo pool
  ou de `BYPASSRLS`; a troca de papel e de empresa no mesmo pipeline do primeiro comando (leitura) ou
  no `BEGIN` (escrita), só quando a conexão muda de empresa; e o `LEAKPROOF` das buscas, para elas
  ficarem nos índices trigram. A política e os grants saem de `db/security.sql`, aplicado pela API
  depois das migrations (o Atlas grátis não escreve políticas), e cobrem sozinhos uma tabela nova
  com `tenant_id`. O filtro explícito fica: ele usa o índice; a política só confere.
- **Sem row level security (2026-12-14; 02 §6.1)**, revertendo a decisão acima: a política custava
  pouco por linha, mas pedia um segundo papel (`decisao_tenant`), um passo de superusuário em cada
  banco (`db/privileged.sql`, o `LEAKPROOF` das buscas), o `set role`/`app.tenant_id` controlado por
  conexão do pool e o `security.sql` a cada subida. O isolamento é o filtro de cada comando, a guarda
  dos testes (`core.TenantGuard`) e as chaves que começam por `tenant_id`; a migration
  `20261214120000_drop_row_security` limpa um banco que tinha a política.
- **O servidor se atualiza sozinho, pelo cron** (01 §6, `docker/decisao-update.cron`, não um timer
  do systemd): `docker/update.sh` baixa a imagem que o CI publica e recria a API quando ela mudou,
  esperando o healthcheck; um `flock` impede duas execuções juntas. Sem acesso do CI
  ao servidor (nenhuma chave SSH nos segredos do GitHub) e sem um container com o socket do Docker
  (Watchtower e afins): o script usa o mesmo `docker compose` do deploy à mão. A volta a uma versão
  é por `API_IMAGE=…:<sha>` no `.env`.
- **Duas réplicas da API atrás do Caddy** (até 2026-12-14; abaixo): para trocar a imagem sem parada,
  não por vazão (uma réplica já usa todos os núcleos). O Caddy e não o Traefik (que descobre os
  containers pelo socket do Docker, que nenhum container recebe), o HAProxy (configuração mais
  longa) ou o nginx (sem healthcheck ativo na versão livre). Réplicas como serviços com nome
  (`api`, `api-2`, um bloco `x-api`) e não `--scale`: o Caddy só faz healthcheck ativo em
  upstreams fixos, não nos descobertos por DNS, e o `update.sh` troca um serviço por vez. O
  cache de acessos de cada réplica é limpo nas outras por `LISTEN/NOTIFY` do PostgreSQL, sem Redis.
  No SIGTERM, `SHUTDOWN_DELAY` com o `/health/ready` em `503` antes de fechar as conexões.
- **Um processo da API, sem proxy, atrás do Cloudflare (2026-12-14; 01 §6)**: o compose de produção
  sobe só o PostgreSQL e a API, que serve o TLS ela mesma (o certificado de origem do Cloudflare e o
  Authenticated Origin Pulls). Saem o Caddy, a `api-2`, o `SHUTDOWN_DELAY`, o `/health/ready` em
  `503` na saída e o `LISTEN/NOTIFY` do cache de acessos; a troca de imagem passa a ter alguns
  segundos fora do ar (o Cloudflare responde `502`), aceitos em troca de menos peças no servidor.
  Também saem o rate limit em memória das rotas de autenticação (fica nas regras do Cloudflare) e a
  lista `API_DOMAIN` (só o Cloudflare chega à API).
- **O Atlas gratuito, sem `atlas login`** (02 §18.1): as extensões e as funções, que o Atlas só
  compara com login, saíram do `schema.sql` e do baseline para `db/prelude.sql`, escrito à mão e
  idempotente, que a API aplica antes das migrations a cada subida. O Atlas compara só as tabelas,
  num PostgreSQL embutido com o prelude aplicado e escopado a `public` (`go run ./cmd/dev atlas`,
  sem Docker). Fica sem o `migrate lint`, que exige o login: a migration gerada é revisada à mão, e o
  `TestTheMigrationsMakeTheSchema` reprova o que difere do `schema.sql`.
- **Um pool só para todas as empresas** (`DATABASE_MAX_CONNECTIONS`, padrão 20): o total de conexões
  no PostgreSQL não cresce com o número de empresas, por isso a API não usa um pooler na frente.
- **Exclusão das empresas sem uso:** sem nenhum acesso por 90 dias (`TENANT_INACTIVE_DAYS`), a
  empresa recebe dois avisos por e-mail (14 e 7 dias antes) e é excluída (a linha de `company`, que
  leva as das tabelas de empresa pelas FKs em cascata, as linhas globais dela e os arquivos); os usuários ficam.
- **`PUT` com o id de um registro de outra empresa** cria um registro novo (`201`), pois os ids são
  únicos por empresa (as chaves começam por `tenant_id`).
- **Desempenho:** JSON escrito direto num buffer (`internal/core/jsonfast.go`), leituras sem
  transação, cache das assinaturas JWT válidas e `GOGC=200` com limite de memória
  (`cmd/decisao/gc.go`).
- **Health em `/health`, `/health/live` e `/health/ready`**, sem prefixo.
- **HTTPS na própria API, em HTTP/1.1** (02 §18.4): com `TLS_CERT_FILE` e `TLS_KEY_FILE`, a API
  serve TLS 1.2+ e HSTS e relê o certificado quando os arquivos mudam (a renovação não reinicia a
  API); sem elas, texto puro para um proxy na frente. Sem HTTP/2, que o fasthttp não tem (um proxy
  ou CDN na frente o fala com os clientes), e sem ACME embutido: o certificado vem de fora (certbot
  com deploy hook, certificado de origem da CDN).
- **Exclusão física + histórico** em vez de soft delete (02 §7): cada alteração grava `audit_revision`
  e o registro inteiro em `audit_record`. A lixeira lê as revisões de exclusão, e a restauração recria
  o registro com o mesmo id. Por isso a unicidade de negócio é `UNIQUE` comum.
- **`audit_revision.id` é BIGINT** (`identity`), a única chave não UUID do modelo além do id da
  empresa: o número da revisão é sequencial (03 §12).
- **O OpenAPI montado das rotas** (02 §15): o CRUD de cada `Spec` se descreve sozinho
  (`core/openapi.go`), e o resto (rotas fora do CRUD, o que um gancho acrescenta a um registro) fica
  em `internal/docs/custom.json`, escrito à mão; a API monta o documento ao subir, e o
  `contract_test.go` reprova uma rota servida e não documentada. Um campo novo num `Spec` entra no
  contrato sem mais nada.
- **O documento exato o bastante para gerar os tipos do frontend** (02 §15.3): cada registro tem o
  schema da resposta (todo campo `required`, `null` como a coluna de `db/schema.sql`) e o do corpo
  (`<Entity>Input`), e os testes de `internal/e2e` conferem cada resposta contra o documento
  (`internal/testcontract`). Assim o frontend usa `openapi.ts` gerado em vez de tipos escritos à mão,
  e uma mudança na API aparece no `npm run typecheck`. O `null` das respostas escritas à mão é o que
  os testes viram e o código diz; um caso que nenhum teste exercita pode faltar.
- **Erros em problem+json escritos pela API** (`core.ErrorHandler`, 02 §8.2): `type`, `title`,
  `status`, `code` (o código estável), `detail`, `errors` (do caminho do campo às mensagens em pt-BR)
  e `requestId`. Um campo a mais no corpo é ignorado, para o cliente poder devolver o que leu.
- **Rate limit na CDN, não na API** (02 §8.3): as regras ficam na CDN na frente do servidor, que já
  conhece o IP real do cliente. A API não tem rate
  limit próprio nem headers `RateLimit-*`; o bloqueio progressivo de conta (02 §5.2) continua na API.
- **Scalar em `/docs`**, que lê `/openapi/v1.json`, em dev e em produção.
- **`switch-tenant` abre uma sessão nova e revoga a atual** (02 §5.4), para o refresh token da
  empresa anterior não continuar valendo.
- **Versão dos termos:** o signup grava `company.terms_version` até existir versionamento dos termos
  de uso.

## Endpoints e contrato HTTP (02 §8)

- **Endpoints de cada cadastro:** `GET /`, `GET /count`, `GET /{id}`, `POST /`, `PUT /{id}` (atualiza
  ou cria com o id do path, mantendo o `createdBy` de quem criou), `DELETE /{id}`,
  `GET /{id}/revisions`, `GET /trash` e `POST /{id}/restore` (`409` se o registro já existe).
- **Listas:** `page` a partir de 0, `size` (padrão 20), `sort=name,-rgb` e filtros `campo=valor` ou
  `campo:operador=valor` (`eq`, `ne`, `contains`, `ncontains`, `startswith`, `endswith`, `in`, `null`,
  `nnull`, e `gt`, `gte`, `lt`, `lte` para números e datas), com a busca `q` nos campos de busca de
  cada recurso. O total vem em `X-Total-Count` e as páginas em `Link` (`first`, `last`, `previous`,
  `next`), expostos por CORS. `/count` ignora filtros. Campo ou operador inválido, `page` ou `size`
  inválido e id do caminho que não é UUID v7 respondem `400`.
- **Violação de restrição do banco responde `409 conflict`** (SQLSTATE 23*, `core.DBErr`), com um `detail` genérico; os conflitos
  de regra (`last_owner`, `invalid_status`, `insufficient_stock`) saem em problem+json.
- **problem+json** (02 §8.2): `type`, `title`, `status`, `code`, `detail` e `errors` por campo.
  Validação responde `422 validation_error`.
- **A API responde por qualquer `Host`** (desde 2026-12-14, 02 §3): a lista `API_DOMAIN` e o `403
  forbidden_host` saíram; quem limita os nomes é o Cloudflare, com o Authenticated Origin Pulls.
- **Página HTML só para o 404 de rota de um navegador** (`core/notfound.html`): os clientes da API
  recebem problem+json, e um registro inexistente nunca vira página.

## Autenticação (02 §5)

- **Access token JWT de 15 min** com `sub` (usuário), `upn` (e-mail), `tid` (empresa), `mid`
  (vínculo), `sid` (sessão), `groups` (códigos dos perfis), `jti` e `aud`. **Refresh token opaco** de
  30 dias (guardado como SHA-256) que gira a cada `/auth/refresh`. Reusar um refresh já girado revoga
  a família inteira (a sessão).
- **Senhas com Argon2id** (m=19456, t=2, p=1, formato PHC). Hashes bcrypt antigos ainda são aceitos e
  trocados por Argon2id no próximo signin. Política: 8 a 128 caracteres, com letra e número, diferente
  do e-mail. E-mail desconhecido também calcula um hash, para o tempo de resposta não revelar contas.
- **Bloqueio** depois de 5 senhas erradas, por 15 min (`401 account_locked`).
- **Vínculos na empresa:** `membership` (com `membership_role` e `membership_store`) e
  `role`/`role_permission` são tabelas de empresa e entram no histórico como os demais cadastros.
  `public.user_company` é um índice global dos vínculos, para o signin listar as empresas do usuário
  sem passar pelas tabelas de cada empresa.
- **Convites globais** em `invitation` (`public`), porque o link é aberto sem token e sem empresa. Só
  um proprietário convida ou promove outro proprietário, e a empresa nunca fica sem proprietário
  ativo (`409 last_owner`).
- **Catálogo de permissões** em `internal/auth/catalog` (`public.permission`) e perfis de sistema
  (`owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance`) semeados no signup.
  `owner` recebe todas as permissões em tempo de execução e não pode ser editado; perfis de sistema não
  podem ser excluídos nem ter o código trocado.
- **Permissões checadas no servidor**, com perfis, permissões e lojas do vínculo em cache de 60 s
  (`core/access.go`), invalidado em cada escrita de perfil ou vínculo: uma mudança vale na hora. Vínculo suspenso responde `403 membership_inactive` e tem
  as sessões daquela empresa revogadas.
- **Lixeira e restauração de perfis** pedem `roles.delete`, porque o catálogo não tem `roles.trash`.
- **Usuários não são excluídos (2026-11-16):** um vínculo só é bloqueado (`suspended`) e aprovado de novo
  (`active`); não há `DELETE /users/{id}`, lixeira, restauração nem a permissão `users.delete` (a migração
  `20261116210000_users_no_delete` a tira dos perfis). Assim o histórico de quem fez o quê nunca perde a
  pessoa, e a volta dela não depende de um novo convite.
- **E-mails pela `email_outbox`:** um job envia a cada 10 s (`for update skip locked`, até 5
  tentativas com espera crescente) e limpa tokens vencidos de hora em hora. Modelos `welcome`, `invite`
  e `reset_password` em português. Com `MAIL_MOCK=true` os e-mails só vão para o log.
- **IP das sessões como texto** (`varchar`), não `inet`.
- **Um usuário por signup**, que cria sempre uma empresa nova. Entrar numa empresa existente é só por
  convite.

## Arquivos e imagens (02 §9)

- **Storage S3 compatível** (RustFS, MinIO, Cloudflare R2, AWS S3) ou `MemoryStorage`
  (`STORAGE_BACKEND=memory`, para testes).
- **Avatar e logo** (`PUT/DELETE /auth/me/avatar`, `PUT/DELETE /companies/current/logo` com
  `company.update`), multipart com o campo `file`. O processamento (`core/images.go`) segue 02 §9.3:
  JPEG, PNG ou WebP pelo conteúdo, até 8000 px de lado e 24 megapixels, orientação EXIF, sem metadados, 1600 px e miniatura
  de 320 px, JPEG com qualidade 82 ou PNG com transparência. As respostas trazem
  `avatarUrl`/`avatarThumbUrl` e `logoUrl`/`logoThumbUrl`.
- **Chave do avatar sem empresa:** `users/{userId}/avatar/{uuid}.{ext}`, porque o usuário é global. O
  logo segue 02 §9.2: `{companyId}/company/logo/{uuid}.{ext}`. A miniatura é a mesma chave com
  `_thumb`.
- **Troca de imagem:** envia os objetos novos, grava a chave numa transação e só então apaga os
  antigos; se a transação falhar, apaga os novos. Uma falha ao apagar fica para a limpeza (02 §9.5),
  sem falhar a requisição.
- **Limite do corpo em 11 MB** (`MAX_BODY_BYTES`), acima de `MAX_UPLOAD_BYTES` (10 MB) mais o envelope
  multipart, para o `413` sair em problem+json.

## Regras de negócio herdadas

- `sales_order` é único por `code`: orçamentos (`ORC-`) e vendas (`PV-`) usam sequências próprias.
- Coluna `service_order_item.reserved_quantity`, para liberar a reserva de estoque da OS com
  exatidão.
- **Link de redefinição de senha:** `${WEB_URL}/auth/change-password?token=…` (06).
- **Valor por extenso:** "dois mil e quinhentos", "dois mil trezentos e cinquenta" (o "e" só entra
  antes do último grupo quando ele é menor que 100 ou é uma centena exata, sem vírgula entre os
  grupos).

## Painel administrativo (05)

- **MUI 6** (`@mui/material` 6.5, `@refinedev/mui` 6, MUI X DataGrid 7), por decisão do dono do
  projeto: a migração para o MUI 7 fica para quando o refine suportar.
- **Projeto em `admin/`**, independente, com **npm** (`package-lock.json`). O data provider
  (`src/dataProvider.ts`) segue o contrato de listas da API: paginação, ordenação e filtros no
  servidor, total lido de `X-Total-Count`.
- **Telas genéricas** em `src/crud/` (lista, formulário, detalhe e lixeira) montadas por uma
  `ResourceDef` de `src/resources/`; as páginas escritas à mão ficam em `src/pages/`.
- **Excluir** usa o `DeleteButton` do refine com confirmação simples; a API não recebe motivo.
- **`/auth/me` guardado por 1 minuto** no `authProvider` (05 §6), em vez de `staleTime` nas consultas
  do refine: o `useGetIdentity` de cada `useCan` refazia a consulta.
- **Guia do detalhe no `#`** (05 §7), gravada sem o router. A query string entra na chave da consulta
  do registro no refine; o `#` não entra.

## Cadastros (03 §4, §5, §8, §10; 04 §5, §8, §10)

- **Um pacote por cadastro** sobre o CRUD genérico. As tabelas ficam no singular (03 §0) e as
  referências são colunas de id (`unitId`, `categoryId`): o JSON leva ids, a existência é checada na
  validação (`422` com o campo) e garantida pela FK (`409` na exclusão de um registro em uso).
- **Filtros por tipo:** além dos de texto, booleanos, UUID, números e datas, com `gt/gte/lt/lte`, e a
  busca `q`. A sintaxe é a dos demais operadores (`salePrice:gte=10`).
- **Campos escondidos por permissão:** `costPrice`/`averageCost` voltam `null` sem
  `products.view_cost`, e o `PUT` de quem não tem a permissão mantém o custo gravado.
- **Somente leitura na API:** `averageCost`, `currentBalance`, `isSystem` do plano de contas e os
  caminhos de imagem (só pelos endpoints de imagem).
- **Galeria do produto** em `product_image`, fora do JSON do produto: `GET/POST /products/{id}/images`,
  `DELETE /{imageId}`, `PUT /images/order`. Excluir o produto exclui a galeria, mas os arquivos ficam
  no storage para a restauração devolver a imagem principal.
- **Reajuste em lote:** `fixed` soma o valor ao preço (pode ser negativo), `percent` multiplica; 2
  casas com arredondamento para cima na metade; um preço negativo recusa o lote inteiro.
- **Seed da empresa no signup** (`internal/auth/seeder.go`): perfis, unidades, contas `Caixa da loja`,
  `Conta bancária` e `Cartões a receber`, 7 formas de pagamento (taxas zeradas) ligadas às contas, 4
  condições, o plano de contas com raízes `1 Receitas` e `2 Despesas` (`is_system`, que não podem ser
  excluídas), as sequências de documentos, a loja `MATRIZ` e o depósito `Principal`.
- **Sem `citext`:** e-mails em minúsculas.
- **Consultas externas (`/utils`):** BrasilAPI para CEP, CNPJ e bancos; ViaCEP só como reserva do CEP;
  municípios direto da API de localidades do IBGE. As respostas são normalizadas para os nomes de
  campo da API (`zipCode`, `cityIbgeCode`, …). CEP e CNPJ são públicos, por causa do signup.

## Estoque e compras (03 §6, §7; 04 §6, §7, §11.2, §11.5)

- **Um só caminho para o saldo:** `stock.MoveLines` (`internal/stock/service.go`) grava todo
  `stock_movement` e atualiza `stock_balance` na transação do documento. A linha do saldo é criada com
  `insert … on conflict do nothing` e travada com `select … for update`; as linhas vão em ordem de
  produto, para dois documentos não se travarem em ordem trocada. O movimento ganha o id e o
  `occurred_at` (`clock_timestamp()`) **depois** do lock: dois documentos que esperam um pelo outro
  entram no histórico e no kardex na ordem em que mudaram o saldo, com os `balanceAfter` em sequência
  (`created_at` segue sendo a hora da transação).
- **Estoque negativo bloqueado** (`409 insufficient_stock` com `errors.items[i]`) salvo
  `settings.allowNegativeStock`, que vale para toda saída e reserva (venda, transferência, ajuste,
  peças da OS); o fechamento do inventário e a venda offline sempre podem deixar o saldo negativo (a
  contagem é a verdade; a venda já aconteceu).
- **Caixa para dinheiro:** `settings.requireCashSession` (padrão ligado) exige o caixa aberto do
  operador; desligado, a venda sem caixa lança o dinheiro na conta da forma de pagamento (sem conta,
  `422`), e com caixa aberto entra nele. O desktop segue exigindo o caixa (o PDV offline depende dele).
- **Documentos numerados:** `number`/`code` vêm de `document_sequence` (trava da linha) na criação
  (`core/document.go`); `status`, totais e datas são somente leitura; só o rascunho (`open` no
  inventário) é alterado ou excluído (`409 invalid_status`); as ações (`send`, `complete`, `confirm`,
  …) travam o documento até o commit.
- **Permissões de transferência e inventário:** uma só por recurso (`stock.transfer`,
  `stock.inventory`), para o CRUD e as ações.
- **Ajuste manual:** os movimentos de um ajuste compartilham um id (`sourceType = manual`, `sourceId`),
  que volta na resposta; `loss`/`internal_use` só saem e `initial` só entra; uma entrada sem
  `unitCost` usa o custo médio do depósito, ou o `costPrice`. Só movimentos manuais são estornados
  (`/movements/{id}/reverse`), uma vez; os de documentos saem com o cancelamento do documento.
- **Compras sem desconto geral:** o desconto do pedido e do recebimento é a soma dos descontos dos
  itens. O frete e os outros custos do pedido vão no primeiro recebimento gerado por `/receive`; o
  rateio é pelo valor do item, e o último item fica com os centavos do arredondamento. Custo da
  entrada = `(total do item + rateio) / quantidade`, em 4 casas.
- **Cancelar um recebimento confirmado** tira as mercadorias ao custo médio vigente (`409` se já foram
  usadas) e devolve as quantidades e o status do pedido. Um pedido com recebimento confirmado não é
  mais cancelado.
- **A chave da NF-e** (44 dígitos) é única entre os recebimentos não cancelados (índice parcial).
- **Importação da NF-e do fornecedor (2026-12-15, 04 §7.1):** a API lê o XML (não o navegador), para que
  a web, o app e a importação usem as mesmas regras e a chave e o fornecedor sejam conferidos no servidor.
  O vínculo item → produto é lembrado sem tabela nova: o recebimento guarda a descrição do item como na
  nota, e a próxima nota do mesmo fornecedor acha o produto pela descrição (além do GTIN e do código do
  fornecedor nos pedidos). A importação cria o recebimento em **rascunho**: a entrada no estoque e a
  conta a pagar continuam no confirmar. Os outros custos são `vNF − vProd + vDesc − vFrete`, para o total
  do recebimento bater com o da nota. A busca pela chave usa produção sempre e registra só a ciência da
  operação (11 §13).
- **Loja e depósito:** uma loja nova ganha o seu depósito padrão (`D01`, `D02`, …). Excluir a loja
  exclui os seus depósitos (a FK recusa se houver saldo ou documento).

## Vendas, caixa e financeiro (03 §8, §10; 04 §8, §10, §11.1, §11.3, §11.6)

- **Um só caminho para o dinheiro** (`internal/finance/service.go`): grava todo
  `financial_transaction`, travando a conta e guardando `balance_after`; a correção é sempre um estorno
  (`reversal_of`), uma vez só.
- **Vencidas calculadas na leitura**, sem job: `overdue` vem no JSON da parcela e é filtro de títulos
  e parcelas.
- **Parcelas:** o percentual de cada uma é arredondado para baixo e os centavos que sobram vão para a
  primeira (assim a sobra nunca é negativa).
- **Baixa:** `amount` é o principal (o desconto também abate o principal); juros, multa e desconto
  ficam na parcela e no lançamento, que o estorno usa para reabrir a parcela.
- **Venda concluída:** cada pagamento vira um título a receber da venda. Crediário e boleto
  (`generatesReceivable`) ficam em aberto, parcelados por `installments` (mensais a partir de
  `firstDueDate`, padrão +30 dias) ou pela condição da venda. As demais formas viram um título já
  baixado na conta da forma (dinheiro na conta da sessão), com vencimento em D+`daysToSettle`. A taxa
  da operadora é um lançamento `fee` (débito, "Taxas de cartão") na mesma conta.
- **Forma de pagamento sem conta** → `422`.
- **Desconto geral** em campo próprio (`generalDiscountAmount`), para o `PUT` de uma venda lida não
  somar o desconto dos itens de novo; o rateio fica em `apportionedDiscount`.
- **Configurações da empresa ainda inexistentes:** valem constantes da API: caixa obrigatório
  (`sales.RequireCashSession`), desconto sem aprovação até 10%
  (`sales.MaxDiscountPercentWithoutApproval`; acima disso, `sales.discount_override` e quem aprovou fica
  em `approvedDiscountBy`), orçamento por 15 dias, cancelamento até 7 dias depois da conclusão e
  estoque negativo proibido.
- **Cancelar venda concluída:** devolve o estoque (`sale_return`, ao custo da saída), estorna as baixas
  e as taxas imediatas e cancela os títulos; um crediário/boleto já baixado →
  `409 title_has_settlements`. Da mesma forma, o recebimento de compra cancela o seu título a pagar.
- **Caixa:** esperado = abertura + vendas em dinheiro (líquidas do troco, menos estornos) +
  suprimentos − sangrias; a diferença no fechamento vira `cash_closing_adjustment`. A venda trava a
  sessão em modo compartilhado (`for share`), para o fechamento não correr junto com ela.
- **Venda offline no caixa já fechado** (13 §3.3): entra na sessão que estava aberta no `offlineAt`,
  mesmo fechada, porque o dinheiro estava na gaveta quando ela foi contada. O esperado cresce, a
  diferença é refeita e o ajuste do fechamento é corrigido pelo mesmo valor (a conta fica com o
  contado); `lateEntry` na venda e `lateCash` na sessão mostram o que chegou depois. Recusar deixaria
  na fila um conflito sem solução (o dinheiro foi recebido); bloquear o fechamento até a fila esvaziar
  travaria o caixa por um celular perdido, então o fechamento só avisa (`pendingDevices`). Essa
  sessão é travada para alteração (`for update`), não compartilhada: duas vendas atrasadas mudam a
  mesma sessão.
- **Vender e abrir OS offline pede permissão** (`sales.offline`, `service_orders.offline`), conferida
  em todo `offlineAt`; os perfis que criavam vendas e OS a ganharam na migração, para o desktop seguir
  como estava.
- **Orçamentos vencidos** viram `expired` por um job de hora em hora (`sales.ExpireQuotes`, `UPDATE`
  direto, sem revisão); antes disso, confirmar ou concluir um orçamento vencido dá `409 quote_expired`.
- **Impressão** (`/sales-orders/{id}/print`): JSON com empresa, loja, cliente, venda, pagamentos e o
  total por extenso, para o layout dos clientes.

## Ordens de serviço (03 §9; 04 §9, §11.4)

- **Reserva das peças** marcada em `stockReserved`: entra ao ir para `in_progress`, fica em
  `awaiting_parts`, sai ao concluir (as peças saem do estoque, `service_order`) ou cancelar. Reabrir
  uma OS concluída devolve as peças (`service_order_return`, ao custo da saída) e reserva de novo;
  cancelar uma concluída também as devolve.
- **Recusa do orçamento** não muda o status: fica `awaiting_approval` com `approvalStatus = rejected`, e
  `/complete` conclui com o diagnóstico (a taxa, se houver, é item da OS).
- **O dinheiro da entrega** usa as mesmas regras da venda (`internal/sales/charges.go`); a categoria é
  "Prestação de serviços" quando os serviços valem ao menos as peças, senão "Vendas de mercadorias"
  (um título por pagamento). Os pagamentos da entrega não são guardados na OS: ficam nos títulos.
- **Visibilidade sem `view_all`:** o técnico atribuído e quem abriu a OS. A senha do equipamento só
  aparece para o técnico atribuído e para `view_all`.
- **Assinaturas** como imagens do storage (`customerSignaturePath`/`technicianSignaturePath`, com a URL
  no JSON); a assinatura obrigatória na entrega fica para as configurações da empresa.
- **Resumo do parceiro** em `/partners/{id}/summary`.
- **Anexos só nas OS, por ora (2026-11-20):** uma tabela `attachment` genérica (`entity_type`, `entity_id`) com as rotas em `/service-orders/{id}/attachments`; fotos (como as imagens do 02 §9.3) e PDF, até 30 por OS. Os links assinados vêm na lista, sem rota de download; o `DELETE` fica sob a OS (`/service-orders/{id}/attachments/{attachmentId}`), que já confere a visibilidade.

## Relatórios e dashboard (02 §17; 04 §12)

- **PDF gerado pela própria API** (`internal/reports/pdf.go`), sem biblioteca; JSON e CSV saem da mesma
  consulta.
- **Colunas de custo** ficam fora do JSON, do CSV e do PDF sem `products.view_cost`.
- **Valorização do estoque exige `products.view_cost`**, além de `reports.stock`.
- **Folha de contagem cega:** não imprime a quantidade esperada.
- **Comissão:** o percentual do item da venda; sem ele, o do membro. Técnicos ganham sobre os serviços
  das OS entregues, com o percentual do membro.
- **DRE por competência pelos títulos**, mais as transações com categoria que não são baixa (manuais e
  taxas de cartão). Compras de mercadorias (2.01) entram como custo, sem custo das mercadorias vendidas
  pelo estoque.
- **Fuso** `America/Sao_Paulo` fixo (UTC−3, sem horário de verão desde 2019), até existir
  `company.timezone`.
- **Dashboard:** saldos e títulos só para quem tem as permissões de leitura do financeiro; o resto
  segue a visibilidade das vendas e das OS.

## Desempenho e usabilidade

- **Busca sem acento com `public.search_text(v) = lower(unaccent(v))`**
  (no baseline, `db/migrations`), dos dois lados do `like`, e índices GIN trigram nas colunas
  pesquisadas das tabelas grandes (02 §8.1, 03 §1). A ordem importa: o banco usa ctype `C`, onde o
  `lower()` não muda letras acentuadas. Função própria, em vez de `ILIKE` com `f_unaccent`, porque o
  índice precisa da mesma expressão do `where`.
- **`count(*)` das listas mantido:** com a busca no índice, a contagem filtrada levou 0,6 ms e a sem
  filtro 29 ms numa tabela de 200 mil linhas. Não compensa uma estimativa nem tirar o total.
- **Frontend com data router** (`createBrowserRouter` com uma rota `*`), só para o `useBlocker` do aviso
  de alterações não salvas (06 §7). As rotas continuam em `<Routes>`, sem loaders nem actions.
- **Páginas do frontend sob demanda e chunk `vendor` restrito ao núcleo** (06 §8). Um `vendor` com todas
  as bibliotecas de UI deixou o primeiro carregamento maior, porque trazia o que só algumas páginas
  usam.
- **Barras de rolagem só durante a rolagem** nos dois clientes (05 §9, 06 §6): no frontend, um hook por
  área; no admin, um ouvinte de `scroll` no documento, porque os elementos que rolam são do MUI.
- **Marca:** os arquivos de `docs/branding` são a fonte; os apps guardam cópias em `public/`. O logotipo
  e o símbolo são SVG, os mesmos do site (`website/assets/cache/images/shared`): os anéis desenhados
  como círculos (espessura de 0,39 do raio) e o nome vetorizado do `logo@2x.png`. Nos apps, os SVG
  mantêm as telas dos PNG antigos (392×200 e 82×82), para que os tamanhos no CSS continuem valendo.
  O azul-marinho `#223170` está no símbolo, no `theme-color`, no manifesto e no painel do login do
  frontend.
- **Plataforma separada das empresas** (10, P2): contas próprias (`platform_account`), não um papel
  de `custom_user`, para que nenhum vínculo ou permissão de empresa chegue às rotas da plataforma, e
  tokens com outra audiência, assinados pelas mesmas chaves (uma chave a menos para guardar).
- **TOTP sem biblioteca**: a RFC 6238 cabe em 30 linhas sobre `crypto/hmac`; o segredo cifrado com
  AES-GCM, com a chave derivada da chave privada do JWT quando `PLATFORM_TOTP_KEY` falta.
- **A plataforma relê a conta e a sessão a cada pedido**, sem o cache de 60 s dos acessos das
  empresas: são poucos operadores, e um bloqueio precisa valer na hora.
- **Bloqueio da empresa reaproveita `status=suspended`**, que o acesso já tratava como inativo; o
  signin diferencia `company_blocked` e `account_blocked` para o usuário saber que é com o suporte. A
  conta bloqueada só é revelada a quem acerta a senha.
- **Admin sem refine** (05 §3): as telas de empresa foram para o frontend (P1), e o painel da
  plataforma são poucas telas próprias em MUI.
- **O teste dos bancos numerados parte da migração baseline**, não do `schema.sql` atual: uma
  migração posterior não idempotente (como a da plataforma) falhava sobre um banco já com as colunas.

- **Limites do plano conferidos na escrita** (10 §3.3): convites pendentes contam como usuários; a
  conferência trava a linha da assinatura, e o operador pode deixar uma empresa acima do limite (ela
  só não cresce). O plano padrão é único (índice parcial) e nunca fica sem substituto.
- **Somente leitura na autenticação**: `Access.ReadOnly` vem do mesmo cache de 60 s do acesso, e o
  `402` sai antes de qualquer handler; `/v1/auth` e `/v1/billing` ficam de fora para o dono sair
  da situação.

- **A situação da assinatura é derivada** (10 §3.4.1): `billing.Settle` a recalcula das faturas em aberto
  e do período pago, chamado pelo job e por toda ação de cobrança; nenhuma transição é escrita à mão.
- **Créditos como livro-razão** (`company_credit`: concessões positivas, usos negativos ligados à fatura),
  em vez de `remaining` por crédito: reprecificar ou cancelar uma fatura só apaga os usos dela.
- **Checkout Transparente, não Checkout Pro**: o dono paga sem sair da tela. O cartão vai nos campos do
  Payment Brick (tokenizado pelo Mercado Pago, fora do escopo PCI da API); a API cobra o total da fatura.
  Um segundo pagamento aprovado de uma fatura que já não está em aberto é reembolsado sozinho.
- **Confirmação sem webhook** (`confirm`, chamado pela tela enquanto o Pix espera): o Mercado Pago não
  alcança `localhost`, e o webhook pode atrasar; os dois leem o pagamento no Mercado Pago e são idempotentes.
- **Faturas sem FK para a empresa**, com `company_name`: sobrevivem à retenção para os relatórios.

## Pendente

- Funcionalidades da especificação ainda sem implementação: o código e o ativo da loja (a foto só na API, sem tela, como a das categorias), anexos (02 §9.4) e o fuso por empresa
  (as configurações da empresa, o token de aprovação de desconto, a limpeza de órfãos do storage, CNAE e site e a
  recorrência de títulos existem desde 2026-12-12), conciliação e
  a NFC-e e o regime normal na emissão fiscal (11 §12).
- O app mobile (07): no SDK 58, limpo, com a entrada, a consulta de estoque, a venda e as OS (07 §2.4 a §2.8), o convite pelo link e a biometria; faltam o EAS, os arquivos de verificação dos links e o teste em aparelho.
