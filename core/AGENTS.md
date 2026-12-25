# Regras de arquitetura e código

Estas regras definem a arquitetura de destino do Core em .NET 11 e se aplicam a este diretório e seus subdiretórios.

## 1. Filosofia e estilo

- Aplique KISS e YAGNI estritamente. Só crie uma abstração quando houver pelo menos três casos de uso reais idênticos.
- Não use Repository genérico, Unit of Work manual, MediatR, AutoMapper ou interfaces para serviços com uma única implementação.
- Organize o código por funcionalidade (Vertical Slices), por exemplo, `Features/Customers/CreateCustomer.cs`. Mantenha endpoint, request, response e consulta SQL no mesmo arquivo ou em arquivos próximos da mesma pasta. Se o arquivo ultrapassar 250 linhas, divida-o dentro da funcionalidade.
- Prefira `record`, construtores primários, expressões de coleção (`[]`), pattern matching e `TypedResults`. Evite blocos `try/catch` genéricos. Deixe o `IExceptionHandler` global tratar os erros.
- Comente apenas os motivos de decisões de negócio ou de soluções fiscais complexas. Evite comentários que repitam o que o código faz.

## 2. Topologia do projeto em .NET 11

- **Api (Native AOT)**. Use Minimal APIs, Npgsql, Dapper.AOT e geração de código-fonte do `System.Text.Json`. Não use reflexão em tempo de execução.
- **Worker.Fiscal (JIT)**. Isole a emissão de NF-e, NFC-e e NFS-e em um Worker Service dedicado com Unimake.DFe. Execute-o em JIT devido às dependências de reflexão e serialização XML da biblioteca fiscal. Aceite exclusivamente certificados A1 em formato `.pfx`, mantidos em memória como `byte[]`.
- **Migrations (DbUp na API Native AOT)**. Aplique os scripts incorporados antes de iniciar o servidor HTTP. Separe a conexão de migração da conta de operação em produção. Escreva SQL de PostgreSQL em `src/Decisao.Core.Api/Migrations/NNNN_Nome.sql`, em ordem crescente. Preserve nomes e conteúdo dos scripts aplicados. Teste a primeira execução em banco vazio e a repetição sem mudanças. Não importe o histórico do EF.

## 3. Banco de dados, multi-tenancy e Dapper.AOT

- Siga a [D61](../docs/architecture/DECISIONS.md). Execute o SQL da API com Dapper.AOT. Prefira projeções tipadas para contratos estáveis. Use `conn.Sql`, `tx.Sql`, `PgReadBatch` ou `PgWriteBatch` para SQL posicional, leitores e lotes. Em escritas de negócio use a transação de `DbWriteTx` para manter auditoria e sincronização.
- Preserve o escopo autenticado, a conexão, a transação quando houver e o cancelamento. Para validar novas chamadas Dapper, confira os interceptores gerados com `-p:EmitCompilerGeneratedFiles=true` e exercite o caminho publicado em Native AOT.
- Aplique `[DapperAot]` a toda classe ou método que chame extensões de `SqlMapper` e às fábricas de comandos. Confira os interceptores com `python3 tests/test_dapper_aot.py` após o build Release com emissão de fontes. Use parâmetros explícitos ou tipos concretos. Evite tipos anônimos dinâmicos complexos que impeçam a geração do interceptor.
- Escreva SQL puro e legível. Use `snake_case` para tabelas e colunas. Liste as colunas em todo `SELECT`. Nunca use `SELECT *`.
- A [D66](../docs/architecture/DECISIONS.md) limita o piloto de RLS a `public.color`, `public.cost_center`, `public.service_order_question`, `public.contract_template`, `public.brand`, `public.brand_model`, `public.unit`, `public.product_category` e `public.product`. Vincule tenant e empresa do contexto autenticado localmente à transação. Preserve os filtros explícitos, inclusive nas views e nos lotes. A ativação depende de todas as instâncias compatíveis. Toda tabela de negócio deve ter uma coluna `tenant_id UUID NOT NULL` indexada.
- Toda operação `SELECT`, `UPDATE` ou `DELETE` em tabela multi-tenant deve incluir `WHERE tenant_id = @TenantId`. Obtenha `@TenantId` exclusivamente do contexto autenticado (`ITenantContext`). Nunca aceite esse valor do payload da requisição.
- Adicione `deleted_at TIMESTAMPTZ NULL` às tabelas principais. Inclua `AND deleted_at IS NULL` nas consultas de leitura padrão dessas tabelas.

## 4. OpenAPI e serialização AOT

- Registre todos os DTOs de entrada e saída no `JsonSerializerContext` com `[JsonSerializable(typeof(MeuDto))]`.
- Use o `Microsoft.AspNetCore.OpenApi` nativo do .NET 11. Gere o documento OpenAPI na inicialização e mantenha-o em cache como singleton. Sirva o documento diretamente, sem reprocessá-lo a cada requisição.
- Declare explicitamente `.WithSummary()` e `.Produces<T>()` nos endpoints.

## 5. Relatórios PDF

Use QuestPDF para os relatórios tabulares e documentos auxiliares fiscais conforme a D58. Use a fonte Lato do pacote e imagens locais. Preserve o limite compartilhado de concorrência, o cancelamento cooperativo e a transmissão assíncrona com limpeza de arquivos temporários. Teste a paginação, os valores, os acentos e os avisos de homologação.

Use Community por padrão. Restrinja a licença de avaliação a testes internos em desenvolvimento. Antes de distribuir ou usar em produção, confirme a licença aplicável e valide o layout e as arquiteturas de destino.

## 6. Auditoria e recuperação

Registre cada escrita na tabela `audit_logs` usando a mesma `NpgsqlTransaction` da operação. A tabela deve conter `id`, `tenant_id`, `user_id`, `entity_name`, `entity_id`, `action`, `old_values JSONB`, `new_values JSONB` e `created_at`.

Use exclusão lógica nos endpoints de exclusão e preserve o filtro de tenant também na restauração.

```sql
UPDATE tabela
SET deleted_at = NOW()
WHERE tenant_id = @TenantId AND id = @Id;

UPDATE tabela
SET deleted_at = NULL
WHERE tenant_id = @TenantId AND id = @Id;
```

## 7. Build, Docker e múltiplas arquiteturas

- Use `Path.Combine` e `AppContext.BaseDirectory`. Não dependa de caminhos específicos do Windows nem de APIs exclusivas de x64.
- Os builds Docker devem suportar `linux/arm64` por padrão e também `linux/amd64`. Use `TARGETARCH` para selecionar o RID correspondente (`linux-arm64` ou `linux-x64`). Verifique as bibliotecas nativas do QuestPDF e a fonte Lato na publicação.
