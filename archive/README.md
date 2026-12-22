# Arquivo histórico das APIs

Em 21/12/2026 a [D37](../docs/architecture/DECISIONS.md) retirou as primeiras linhas do ciclo de publicação. Os caminhos históricos são relativos à raiz da época. Consulte o histórico com `git log --follow -- archive/api/go.mod` ou abra o commit anterior à mudança.

| Caminho histórico | Local preservado |
|---|---|
| api | [Go](api/) |
| backend | [ASP.NET anterior](backend/) |
| backend após D37 | [API .NET 11 JIT com EF Core](backend-ef/), arquivada pela D54 |
| dfe | [DFe](dfe/) |

Os [workflows](workflows/) e [hooks](githooks/) antigos são material de referência. O [índice original](README-original.md) mantém a documentação funcional anterior. Não executar comandos de implantação dessas versões contra o ambiente atual.

A [D54](../docs/architecture/DECISIONS.md) arquivou a API de `backend/` e seu [workflow](workflows/backend-ef.yml). Para reproduzir o ambiente original com os clientes da época, consulte a revisão `b8c9b83`. O [Core](../core/README.md) é a API ativa e usa banco e migrations próprios. O [emissor offline do desktop](../desktop/src/Decisao.Nfce/) é independente deste arquivo.
