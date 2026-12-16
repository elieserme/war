# Multiempresa, chaves e RLS

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](06-identity.md)

O contratante (`tenant`) paga a assinatura. A empresa (`company`) representa uma unidade jurídica. O estabelecimento (`store`) opera um caixa e um ou mais depósitos. Um usuário global pode atuar em vários vínculos.

```mermaid
erDiagram
  TENANT ||--o{ COMPANY : possui
  TENANT ||--o{ PRODUCT_CATALOG : organiza
  PRODUCT_CATALOG ||--o{ COMPANY : atende
  COMPANY ||--o{ STORE : possui
  STORE ||--o{ WAREHOUSE : controla
  COMPANY ||--o{ COMPANY_USER : autoriza
  USER ||--o{ COMPANY_USER : participa
```

## Chaves mínimas propostas

| Relação | Regra verificável |
|---|---|
| Empresa | PK `(tenant_id, id)`. Documento normalizado único no cadastro jurídico |
| Loja | Chave de referência `(tenant_id, company_id, id)` aponta para a empresa |
| Venda | A FK da loja inclui tenant e empresa. Referências de itens devem manter o mesmo contexto |
| Catálogo | Empresa escolhe um catálogo do próprio tenant por tipo de cadastro |
| Produto habilitado | Vínculo com empresa e variação deve provar que ambos usam o mesmo catálogo |

Uma FK apenas por tenant ainda permitiria ligar uma venda de uma empresa à loja de outra dentro do grupo. Testar essa condição. Para permitir trocas futuras de catálogo, conservar vínculos históricos e versionar a atribuição ativa.

## Unidade de trabalho

Resolver o escopo no servidor. Abrir transação, registrar `app.tenant_id` de forma parametrizada e local à transação, depois executar leitura ou escrita na mesma conexão. Aplicar também a consultas avulsas, streaming, SQL especializado e jobs. Validar o custo em leituras. Não compartilhar um contexto mutável entre requisições.

Políticas de leitura e escrita devem rejeitar acesso de negócio sem tenant válido. O papel da aplicação é distinto do proprietário e está sujeito às políticas. Operações globais da plataforma têm permissões específicas. Usar filtros EF e validação de escrita como controles complementares. Conferir as [regras do PostgreSQL](https://www.postgresql.org/docs/current/ddl-rowsecurity.html).

O RLS por tenant cobre a fronteira entre contratantes. As permissões de empresa, estabelecimento, catálogo e campo também se aplicam em consultas, consolidações, exportações e sincronização. Para operações restritas a uma empresa, testar o escopo efetivo inclusive dentro do mesmo tenant.

**Aceite** — alternar A, B e A sobre conexões reutilizadas, incluindo cancelamento e rollback. Verificar leituras, inserções e atualizações usando EF e SQL. Repetir com usuário restrito a uma loja.
