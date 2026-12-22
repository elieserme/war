# Arquivo histórico das APIs

Em 21/12/2026 a [D37](../docs/architecture/DECISIONS.md) retirou estas linhas do ciclo de publicação. Os caminhos históricos são relativos à raiz da época. Consulte o histórico com `git log --follow -- archive/api/go.mod` ou abra o commit anterior à mudança.

| Caminho histórico | Local preservado |
|---|---|
| api | [Go](api/) |
| backend | [ASP.NET anterior](backend/) |
| core | [Core em validação](../core/), promovido à raiz pela D53 |
| dfe | [DFe](dfe/) |

Os [workflows](workflows/) e [hooks](githooks/) antigos são material de referência. O [índice original](README-original.md) mantém a documentação funcional anterior. Não executar comandos de implantação dessas versões contra o ambiente atual. O módulo fiscal usado pelo desktop permanece em [Decisao.Nfce](../backend/src/Decisao.Nfce/).

A [API ativa](../backend/README.md) usa outro banco, outro esquema e migrations próprias.
