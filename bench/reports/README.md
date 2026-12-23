# Benchmark de relatórios do Core

O programa cria uma empresa sintética pela API e mede a leitura completa de cada relatório. Use Linux com Python 3.11 ou posterior, base de fusos horários e acesso a `/proc`. O Core e o cliente devem rodar no mesmo host e espaço de PIDs.

## Reprodução

1. Prepare um PostgreSQL 18 vazio e descartável com [as migrations e permissões locais do Core](../../core/README.md#inicialização-local). Cada execução usa o mesmo CNPJ de teste e precisa de uma base nova.
2. Inicie a API publicada em Native AOT com os templates, Typst 0.15.1 no PATH, `JOBS_ENABLED=false`, `MAIL_MOCK=true` e `STORAGE_BACKEND=memory`. Isole o ambiente de integrações externas. Configure a sessão para durar mais que o ensaio inteiro. Evite cruzar a meia-noite em São Paulo.
3. A partir da raiz do repositório, use a porta HTTP local e o PID do processo da API. O cliente acessa apenas 127.0.0.1. O comando grava dados na empresa criada e deixa a limpeza para o descarte do banco.

```bash
python3 -B -m unittest discover -s bench/reports
python3 -B bench/reports/run.py --port "$PORT" --pid "$CORE_PID" > /tmp/reports.jsonl
python3 -B bench/reports/summary.py < /tmp/reports.jsonl
```

O resumo rejeita resultados incompletos, duplicados ou com amostras insuficientes. Cada par de latências p95 corresponde a um e quatro clientes, nessa ordem.

## Dados e filtros

[seed.py](seed.py) usa um proprietário, uma loja, um depósito, uma sessão aberta, 30 clientes, 120 produtos e um inventário iniciado. Há duas vendas concluídas de R$ 10 por dia, uma conta a pagar de R$ 5 por dia e uma OS aberta a cada três dias durante 365 dias. A data de referência é o dia local do início da carga. As datas de emissão e vencimento seguem o período. O cliente envia os instantes offline em UTC.

[run.py](run.py) verifica os 16 IDs do catálogo e usa filtros de 30, 90 e 365 dias inclusivos para nove relatórios. Os demais recebem `days=0` no arquivo de resultados. Vendas são agrupadas por produto. Títulos e composição por idade usam contas a pagar. A ficha de inventário e a sessão de caixa usam os IDs criados na carga.

A extensão do período pode ter pouco efeito quando o relatório usa a data de conclusão ou movimentação registrada pelo servidor durante a carga. OS, comissões e caixa também podem agregar várias operações em uma única linha. Confira `rows` antes de comparar períodos. A base representa uma empresa pequena e não exercita o limite de 20 mil linhas.

## Medição

- HTTP/1.1 persistente, sem TLS e sem compressão. O cliente lê o corpo inteiro. Uma consulta prévia confere o ID e as linhas em JSON e compara a quantidade de registros no CSV. Cada chamada exige HTTP 200 e o tipo de conteúdo correto. O cliente confere o BOM do CSV e os marcadores de início e fim do PDF. Isso não verifica o conteúdo visual nem a exatidão contábil.
- Cada cenário aquece uma vez por conexão e mede 80 chamadas de JSON ou CSV e 20 de PDF, divididas igualmente entre os clientes. As janelas seguem ordem fixa. O p50 é a mediana e o p95 usa a posição superior de 95% da amostra ordenada. Com 20 PDFs, é a segunda maior latência.
- `rps` mede a vazão da janela. `bytes` é o tamanho médio do corpo. `cpu_ms_per_request` usa a variação dos ticks de CPU da API e dos filhos já coletados, incluindo o Typst, dividida pelas chamadas. A resolução do relógio limita a precisão em janelas curtas. O PostgreSQL e o cliente ficam fora dessa conta.
- `rss_end_mib` é a memória residente do processo da API ao fim da janela. Não mede pico, alocações por chamada ou a memória dos processos Typst.

## Ensaio isolado de PDF

O [comparativo](../README-reports-2026-12-23.md) usa projetos experimentais independentes do Core. O QuestPDF fica em modo de avaliação, apenas para testes internos, conforme o [guia de licenciamento](https://www.questpdf.com/license/guide.html). Nenhum pacote desses projetos entra no build da API.

Use o SDK .NET 11 com as dependências de publicação Native AOT, Typst 0.15.1 e `pdftotext` no PATH. Defina `FONTS` com o caminho absoluto de uma pasta contendo as versões regular e negrito de DejaVu Sans. A medição usou as quatro fontes do pacote Debian `fonts-dejavu-core` 2.37-8. Com GCC no lugar do Clang, acrescente `-p:CppCompilerAndLinker=gcc` ao publish.

```bash
python3 -B bench/reports/typst_bench.py "$FONTS"
for name in questpdf migradoc; do
    dotnet publish "bench/reports/$name" -c Release -r linux-x64 -o "/tmp/pdf-$name"
    python3 -B bench/reports/pdf_probe.py "/tmp/pdf-$name/$name-probe" "$FONTS"
done
```

Os três programas leem o mesmo JSON de seis colunas e gravam o PDF em disco. O teste verifica a sequência dos códigos, texto acentuado, cabeçalhos e rodapés nos arquivos de referência e nas 24 saídas paralelas de cada gerador. O teste do Typst também compara o texto extraído e a paginação das duas configurações de fontes. Os projetos .NET reproduzem a estrutura básica da tabela para avaliar desempenho. Não implementam todos os filtros, totais, logos ou documentos fiscais do Core.
