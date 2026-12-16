# decisao.net • Fundação .NET 11

Primeira etapa da [migração](../docs/architecture/23-migration-plan.md), isolada em `backend-next/`. A solução não substitui os hosts de `api/`, `backend/` ou `core/`. Nenhuma migration deve ser aplicada a um banco do legado.

## O que está aqui

- API JIT com FastEndpoints em `GET /health/live` e verificação de conexão e tabela em `GET /health/ready`. Worker verifica a leitura de `audit.revision` ao iniciar e aguarda o encerramento. Ainda não processa filas.
- IDs monotônicos UUID v7 recuperados da [implementação histórica](https://github.com/elieserme/war/blob/f94625d84855034322ff6c8acead1c4bb331c523/backend/src/Decisao.Api/Common/Ids.cs). Domínio e configurações adaptados ao novo escopo composto.
- EF Core Code First, Npgsql e migration Foundation. Tabelas `saas.tenant`, `organization.company`, `organization.store`, `inventory.warehouse` e `audit.revision`. Documento normalizado único com validação estrutural. Validação dos dígitos e cadastro completo ficam para o onboarding.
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

A suíte verifica UUID v7, contexto ausente, A/B/A e duas empresas no mesmo contratante, SQL direto, filtros desativados, FKs compostas, auditoria, rollback e políticas nas cinco tabelas. Aplica a migration duas vezes e compara o modelo ao snapshot.

## Subir os hosts em desenvolvimento

Crie um banco vazio isolado. Configure `DECISAO_MIGRATIONS` para a conta de migração apenas na etapa EF. Para revisar o SQL antes de aplicá-lo, execute a primeira linha. A segunda aplica a migration no banco escolhido.

```sh
dotnet ef migrations script --idempotent --project src/Decisao.Infrastructure --configuration Release --no-build -o /tmp/decisao-foundation.sql
dotnet ef database update --project src/Decisao.Infrastructure --configuration Release --no-build
```

Crie separadamente um login de aplicação sem propriedade das tabelas, sem superusuário e sem BYPASSRLS. Para as sondas atuais, os privilégios mínimos do papel de exemplo são os seguintes.

```sql
GRANT USAGE ON SCHEMA organization, audit TO decisao_app;
GRANT SELECT ON organization.store, audit.revision TO decisao_app;
```

Forneça `ConnectionStrings__App` aos hosts pelo ambiente. Não use credenciais de migration na aplicação. Execute em terminais distintos.

```sh
dotnet run --no-build -c Release --project src/Decisao.Api -- --urls http://127.0.0.1:5077
dotnet run --no-build -c Release --project src/Decisao.Worker
```

## Limites da primeira etapa

`CompanySession.RunAsync` recebe um escopo já autorizado, cria um contexto novo, abre transação, configura o escopo e confirma as alterações do callback em uma única gravação. Materialize as leituras dentro do callback. Evite gravações intermediárias. O contexto não autoriza a identidade do usuário. A associação usuário–empresa e a restrição por loja devem ser implementadas antes de expor endpoints comerciais.

Provisionamento do contratante é uma operação separada da plataforma. Nenhum endpoint aceita IDs de escopo enviados pelo cliente. Não há emissão fiscal, sincronização de vendas ou migração de registros históricos nesta etapa. O próximo incremento é o vínculo de acesso e a prova vertical descrita no plano de migração.
