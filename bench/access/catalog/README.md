# Autorização no catálogo de produtos em 24/12/2026

O [ensaio seguinte](../operations/README.md) mede cada operação com a mesma distribuição de perfis.

**Recomendação.** Manter uma linha por vínculo e limitar a consulta combinada aos quatro detalhes já avaliados. O catálogo sem cota ganhou vazão nos 12 pares, mas a carga original de detalhes continuou com latência maior em oito clientes.

Validamos 521.136 respostas em 40 janelas. O catálogo somou 97.860 listas, 97.717 buscas e 195.406 detalhes de produtos. O controle somou 130.153 leituras dos quatro tipos de detalhe.

Os valores seguem a ordem **uma linha por perfil / uma linha por vínculo**. Cada valor é a mediana de quatro janelas. A variação de vazão compara as medianas antes do arredondamento. A última coluna conta os pares em que a nova versão teve maior vazão.

| Carga | Clientes | Req/s | Variação | p95 (ms) | p99 (ms) | CPU do banco (ms/req) | CPU da API (ms/req) | Pares |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Catálogo | 2 | 1.086 / 1.215 | +11,9% | 3,18 / 2,95 | 3,96 / 3,78 | 0,816 / 0,718 | 1,023 / 0,908 | 4/4 |
| Catálogo | 8 | 1.712 / 1.979 | +15,6% | 8,23 / 7,14 | 10,67 / 8,94 | 1,446 / 1,242 | 1,211 / 1,037 | 4/4 |
| Catálogo | 20 | 2.087 / 2.168 | +3,9% | 15,99 / 15,26 | 19,90 / 18,52 | 1,561 / 1,498 | 0,926 / 0,885 | 4/4 |
| Só detalhes | 8 | 2.044 / 2.039 | −0,2% | 6,81 / 7,11 | 8,98 / 9,77 | 1,097 / 1,048 | 1,011 / 1,003 | 1/4 |
| Catálogo com um núcleo | 8 | 943 / 975 | +3,4% | 24,01 / 23,65 | 33,76 / 33,40 | 1,045 / 1,013 | 1,075 / 1,066 | 3/4 |

## O que aconteceu com oito clientes

Na [medição anterior](../roles/README.md), com janelas de 2,5 segundos e sem cota, a vazão dos detalhes caiu 2,2%. Com oito segundos, a diferença diminuiu para −0,23%, mas a nova versão perdeu três dos quatro pares. A latência aumentou 4,4% no p95 e 8,8% no p99, apesar da queda de 4,4% na CPU do banco por chamada. Os dados não permitem atribuir a regressão a uma causa específica.

Já no catálogo sem cota, os quatro pares mostraram ganhos de vazão entre 6,7% e 25,4%. O p95 caiu 13,2%. O catálogo muda tanto as operações quanto os pesos dos perfis. Para isolar essas variáveis, o próximo teste deve manter os perfis fixos e separar os tempos de lista, busca e detalhe.

Com cota de um núcleo no catálogo, o PostgreSQL consumiu 98,7% da cota nas duas versões. O ganho de vazão caiu para 3,4% e a redução do p95 ficou em 1,5%.

## Carga e limites

O teste usa os [dois executáveis Native AOT do ensaio por perfil](../roles/README.md#método-e-reprodução), com os mesmos SHA-256. Ambos consultam autorização e detalhe na mesma instrução. A diferença é a quantidade de linhas retornadas pela autorização. O teste não compara com a implementação de duas instruções.

O [cliente de carga](../saturation/client.mjs) alterna dois caminhos de leitura do ERP web em cada conta.

1. Abrir a [grade de produtos](../../../frontend/src/pages/registry/products/products-page.tsx) com `GET /v1/products?size=20&page=0` e consultar o [detalhe](../../../frontend/src/pages/registry/products/product-page.tsx) de um produto exibido.
2. Consultar a [busca global](../../../frontend/src/layouts/app/components/search-dialog.tsx) com `GET /v1/products?q=P1&size=5&page=0` e consultar o detalhe do resultado. O SKU varia entre P1, P3, P5 e P7. O teste omite requisições intermediárias de navegação e outros recursos da tela.

Cada empresa tem oito produtos e três usuários. Nas quatro empresas, o vendedor entra duas vezes no ciclo e o proprietário e o usuário com três perfis entram uma vez cada. Essa distribuição é uma hipótese de trabalho. Não usamos telemetria de produção. No JSONL do catálogo, `counts` contém primeiro as 12 contas na [ordem original](../saturation/README.md#reprodução), depois as quatro repetições de vendedores. O controle de detalhes repete a distribuição original com pesos iguais e inclui produtos, cores, categorias e unidades.

O [gerador](../saturation/load.mjs) confere o produto retornado, a visibilidade do custo por perfil e o isolamento entre empresas antes da carga. Durante a carga, exige HTTP 200 e igualdade byte a byte com o corpo de referência após descompressão. Em cada janela, confere em `pg_stat_statements` uma instrução por detalhe, três por lista ou busca e o total de linhas. A versão anterior devolve duas linhas adicionais a cada consulta de um usuário com três perfis.

Usamos o [ambiente do ensaio de saturação](../saturation/README.md#como-foi-medido) com duas threads de carga. Cada cenário tem quatro pares em ordem alternada, com um segundo de aquecimento antes de cada janela de oito segundos. A API, o banco e o cliente dividem o host. O cliente envia a próxima requisição assim que recebe a resposta. O catálogo pequeno, sem escritas ou latência de rede externa, limita a extrapolação para produção.

## Reprodução

Na raiz, defina `before` e `after` com os caminhos absolutos dos executáveis e siga os [pré-requisitos](../saturation/README.md#reprodução). Use um diretório novo para os resultados.

```bash
runner=bench/access/saturation/run.sh
out=$(mktemp -d)
export BENCH_THREADS=2 BENCH_BASELINE=joined BENCH_DURATION_MS=8000 BENCH_WARMUP_MS=1000
BENCH_CONTROL=catalog BENCH_LEVELS=2,8,20 "$runner" "$before" "$after" shared > "$out/catalog.jsonl"
BENCH_CONTROL=detail BENCH_LEVELS=8 "$runner" "$before" "$after" shared > "$out/details.jsonl"
BENCH_CONTROL=catalog BENCH_LEVELS=8 "$runner" "$before" "$after" limited > "$out/limited.jsonl"
```

Resultados por janela em [catálogo sem cota](catalog.jsonl), [controle de detalhes](details.jsonl) e [catálogo com cota de um núcleo](limited.jsonl).
