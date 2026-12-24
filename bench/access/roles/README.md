# Custo da autorização por perfil em 24/12/2026

O [ensaio do catálogo](../catalog/README.md) dá continuidade à investigação com janelas mais longas.

**Recomendação.** Manter a leitura de uma linha por vínculo e restringir a consulta combinada aos quatro detalhes medidos. Com 20 clientes, a vazão aumentou em todos os pares, com e sem cota de CPU. Com oito clientes em carga mista, a mediana caiu nos dois ambientes. Antes de estender a consulta, repetir com janelas mais longas e uma distribuição de perfis e rotas representativa do uso real.

Validamos 342.064 respostas em 88 janelas. As tabelas mostram a mediana de quatro janelas por versão, na ordem **uma linha por perfil / uma linha por vínculo**. O p95 é a mediana dos percentis de cada janela. A CPU por requisição é o tempo de CPU do processo da API ou do grupo de controle do PostgreSQL dividido pelas respostas da janela. A última coluna conta quantas vezes a nova versão atendeu mais requisições por segundo que a anterior no mesmo par.

## Perfis isolados e controle com cota de um núcleo

| Cenário | Clientes | Req/s | p95 (ms) | CPU do banco (ms/req) | CPU da API (ms/req) | Pares com maior vazão |
|---|---:|---:|---:|---:|---:|---:|
| Proprietário | 8 | 1321 / 1390 | 19,88 / 18,94 | 0,743 / 0,712 | 0,850 / 0,844 | 4 de 4 |
| Vendedor | 8 | 1203 / 1213 | 23,52 / 23,43 | 0,818 / 0,806 | 0,887 / 0,898 | 1 de 4 |
| Três perfis | 8 | 1197 / 1226 | 25,65 / 24,33 | 0,811 / 0,795 | 0,921 / 0,914 | 3 de 4 |
| Lista de cores | 8 | 1193 / 1274 | 20,60 / 19,47 | 0,811 / 0,763 | 1,098 / 1,103 | 4 de 4 |

Com três perfis, o PostgreSQL devolveu uma linha por detalhe em vez de três. O p95 caiu 5,1% e a vazão mediana aumentou 2,4%. Para o proprietário, a vazão cresceu 5,2% e melhorou nos quatro pares. Para o vendedor, a diferença das medianas foi de apenas 0,8% e a versão anterior venceu três pares. As janelas curtas tiveram variação relevante. Por exemplo, a versão anterior com três perfis variou de 816 a 1.246 req/s.

A listagem de cores usa a autorização separada do acesso aos dados e mistura os três tipos de conta. A vazão aumentou 6,8% e o custo de CPU do banco por requisição caiu 5,9%. Esse controle cobre uma página curta de oito registros.

## Detalhes com os três tipos de conta

A carga com cota de um núcleo usou uma thread no cliente. A carga sem cota usou duas. A comparação entre versões dentro de cada linha mantém a configuração fixa.

| Cenário | Clientes | Req/s | p95 (ms) | CPU do banco (ms/req) | CPU da API (ms/req) | Pares com maior vazão |
|---|---:|---:|---:|---:|---:|---:|
| Um núcleo | 2 | 1175 / 1136 | 2,90 / 3,16 | 0,654 / 0,667 | 0,935 / 0,955 | 1 de 4 |
| Um núcleo | 8 | 1263 / 1203 | 20,49 / 20,91 | 0,782 / 0,813 | 0,828 / 0,874 | 2 de 4 |
| Um núcleo | 20 | 1157 / 1266 | 51,90 / 49,30 | 0,856 / 0,778 | 0,830 / 0,815 | 4 de 4 |
| Um núcleo | 48 | 1215 / 1273 | 78,36 / 70,59 | 0,814 / 0,777 | 0,873 / 0,882 | 3 de 4 |
| Sem cota | 8 | 2014 / 1970 | 7,00 / 7,36 | 1,084 / 1,028 | 0,969 / 0,983 | 1 de 4 |
| Sem cota | 20 | 2485 / 2727 | 14,20 / 12,41 | 1,217 / 1,108 | 0,734 / 0,712 | 4 de 4 |
| Sem cota | 48 | 2906 / 2985 | 28,57 / 28,17 | 1,152 / 1,094 | 0,620 / 0,616 | 3 de 4 |

Com dois e oito clientes, a nova versão perdeu 3,3% e 4,8% de vazão mediana, respectivamente. Com 20 e 48, ganhou 9,4% e 4,7%, com menos CPU do banco por chamada. Mesmo assim, com cota de um núcleo, o banco consumiu entre 98% e 99% da cota na mediana a partir de oito clientes. De 20 para 48 clientes a vazão da nova versão ficou praticamente estável e o p95 passou de 49,3 para 70,6 ms. O pool da API tinha limite de 20 conexões.

Sem cota, a vazão caiu 2,2% com oito clientes e subiu 9,7% com 20 e 2,7% com 48. A CPU do PostgreSQL por requisição caiu nos três níveis. Este ensaio compara duas versões da consulta combinada. Para determinar se ela supera a autorização separada, é preciso comparar diretamente com a versão de duas instruções sob a mesma carga.

## Método e reprodução

A [consulta anterior](../README.md) devolvia uma linha por perfil. A [nova consulta](../../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs) seleciona os perfis ativos uma vez por vínculo e reúne os códigos ordenados e as permissões em dois vetores. A API elimina permissões repetidas e valida o acesso antes de ler o detalhe. As [verificações funcionais](../../../core/tests/Decisao.Core.Api.Tests/Features/AuthorizedDetailTests.cs) incluem suspensão, encerramento de sessão, acesso entre empresas e perda de acesso ao custo de produto mantendo o token.

Repetimos o [teste de saturação](../saturation/README.md#como-foi-medido) em Linux x64, com .NET 11 Native AOT e PostgreSQL 18.7. Quatro empresas por banco e uma base descartável nova por execução. Cada cenário teve quatro pares, alternando a ordem das versões e começando pela anterior. Cada janela usou 500 ms de aquecimento e 2,5 segundos de carga. A API, o cliente e o banco compartilharam a máquina. Comparar versões dentro de cada cenário, pois a carga externa e a frequência da CPU podem variar entre execuções.

Cada empresa tinha um proprietário, um vendedor e um usuário com os perfis de vendedor, técnico e estoquista. Os testes por perfil selecionaram uma conta por empresa. Os demais incluíram as 12 contas. Os detalhes de produtos, categorias, unidades e cores usaram uma instrução SQL por chamada em ambas as versões. O controle de listagem de cores usou três instruções, uma para autorização, outra para contagem e uma para ler oito cores. Em todas as janelas o cliente conferiu os corpos após descompressão, a contagem de instruções e o número de linhas devolvidas pelo PostgreSQL em `pg_stat_statements`.

Na raiz, use os caminhos absolutos dos dois executáveis em `before` e `after`, com os requisitos do [script de carga](../saturation/run.sh).

```bash
runner=bench/access/saturation/run.sh
export BENCH_BASELINE=joined
for profile in owner seller multi; do
    BENCH_LEVELS=8 BENCH_PROFILE=$profile "$runner" "$before" "$after" limited > "$profile.jsonl"
done
BENCH_CONTROL=list BENCH_LEVELS=8 "$runner" "$before" "$after" limited > list.jsonl
"$runner" "$before" "$after" limited > limited.jsonl
BENCH_THREADS=2 BENCH_LEVELS=8,20,48 "$runner" "$before" "$after" shared > shared.jsonl
```

[Proprietário](owner.jsonl) · [Vendedor](seller.jsonl) · [Três perfis](multi.jsonl) · [Lista de cores](list.jsonl) · [Cota de CPU](limited.jsonl) · [Recursos compartilhados](shared.jsonl)

SHA-256 dos executáveis

- Antes `9b42fda8e5e526f3d4281bbdf138434543c573fce00880788e4f41e685767804`
- Depois `16774cb167cd63ff44ac4ef37401047d45aaed0337b8ebec4fa49cf2398d0dcf`
