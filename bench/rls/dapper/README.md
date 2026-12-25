# Dapper.AOT com o piloto de RLS

Em 25/12/2026 comparamos dois binários Release Native AOT linux-x64, ambos com o piloto de cores da D60. O anterior foi preservado localmente antes da refatoração, com o piloto ainda sem commit sobre `a88d26e5`. Usar apenas esse commit como referência não reproduz a comparação. O segundo binário implementa a [D61](../../../docs/architecture/DECISIONS.md).

## Tempos HTTP em milissegundos

As duas colunas de cada percentil comparam os binários com RLS habilitado e forçado em `public.color`. O banco de cada rodada continha duas empresas sintéticas com duas cores e um proprietário cada. Cada amostra inclui autenticação, autorização, consulta e resposta HTTP local.

| Rota | p50 anterior | p50 D61 | p95 anterior | p95 D61 |
|---|---:|---:|---:|---:|
| Detalhe de cor | 1,570 | 1,686 | 3,042 | 3,485 |
| Lista de cores | 1,670 | 1,873 | 3,023 | 3,472 |
| Contagem de cores | 1,567 | 1,686 | 3,089 | 3,076 |
| Lista de usuários | 2,963 | 3,087 | 5,039 | 5,026 |
| Detalhe do usuário | 2,708 | 2,049 | 4,866 | 3,587 |

O detalhe de usuário reduziu a mediana em 24,3%. A projeção compartilhada passou a carregar lojas e provedores no mesmo SELECT do vínculo. Nas três rodadas a lista de cores ficou mais lenta, com aumento agregado de 0,203 ms na mediana. O novo lote traduz posições para parâmetros nomeados e usa um leitor do Dapper.AOT. O teste não separa o custo de cada mudança. A decisão de padronizar a execução tem ganho de manutenção e custo mensurável em algumas rotas. Estes resultados não representam uma carga de produção ou listas grandes.

## Verificação

O [cliente](../pilot.mjs) alterna os três cenários em nove ciclos após aquecimento e compara os corpos das respostas. `previous` e `enabled` usam a política ativa e `ready` mede o segundo binário com a política inativa. Os três arquivos somam 8.100 amostras, 540 por rota e cenário. O teste de isolamento também alterna requisições concorrentes entre empresas, verifica o acesso cruzado e revoga uma sessão. Apenas os tempos, nomes de tabelas e metadados do ensaio ficam nos arquivos.

Para recalcular, rode na raiz do repositório

```sh
python3 bench/rls/pilot.py bench/rls/dapper
```

Para uma nova medição, use dois binários com suporte ao contexto de cores, Podman e PostgreSQL 18 descartável. Defina `before` e `after` com os caminhos dos executáveis.

```sh
out=$(mktemp -d)
for i in 1 2 3; do
    COMPARE_SCOPED=1 COMPARE_USERS=1 BENCH_CONTROL=color-pilot \
        bash bench/access/saturation/run.sh "$before" "$after" shared > "$out/http-$i.jsonl" || exit 1
done
python3 bench/rls/pilot.py "$out"
```

A publicação com Dapper.AOT 1.1.0 emite IL2104. A análise detalhada do compilador nativo sem `--singlewarn` identificou dois IL2093 nos retornos de `WrappedDbDataReader.GetFieldType` e `GetProviderSpecificFieldType`. As anotações de preservação de membros diferem da classe base no .NET 11. O aviso permanece visível. O [teste nativo](../../../core/tests/native-smoke.sh) passou com banco novo e na atualização, incluindo projeções de usuários e acesso entre empresas.
