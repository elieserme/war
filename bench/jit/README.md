# Estudo JIT, EF Core e Dapper

Protótipo local baseado no Core `5aebab86`, .NET 11 e PostgreSQL 18. O [preparo](prepare.py) gera uma cópia descartável fora da solução ativa. Não publique essa cópia. Os arquivos de implantação, a identificação AOT no log de inicialização e os manuais copiados correspondem ao Core de referência. O build usado aqui é framework-dependent JIT.

Veja os [quatro experimentos de decisão](choices/RESULTS.md), a [comparação direta com Go](GO.md), os [resultados, limites e avaliação](RESULTS.md) e o [plano de adoção](#plano-para-uma-eventual-adoção).

## Escopo efetivamente implementado

- [EF Core](CatalogContext.cs) nos cadastros de unidades, marcas, categorias e produtos. As consultas de detalhe usam projeções compiladas. A paginação padrão usa projeções e `AsNoTracking`, com contagem separada. Os modelos das marcas são lidos em lote. [Consultas](CatalogReads.cs) com filtros especiais, ordenação personalizada, exportação e árvore recursiva continuam no código SQL existente. Os campos do contrato são gerados na ordem definida pelo `ResourceSpec`.
- As gravações dos quatro cadastros usam `SaveChangesAsync` dentro da transação original, inclusive exclusão lógica e restauração. A autorização, os bloqueios, a validação, a mesclagem de filhos, as notificações e as revisões permanecem na API. A restauração desativa somente o filtro de exclusão. Tenant e empresa participam dos filtros e da verificação das escritas.
- O pool aceita até 32 contextos retidos e redefine conexão, tenant, empresa e transação de escrita a cada uso. O protótipo consulta produtos, unidades e meios de pagamento com EF no processamento de vendas e carrega os dados dos produtos para o estoque por projeção. As operações financeiras, movimentações em lote, SQL de sincronização e relatórios continuam com Dapper.AOT. O ensaio mede o conjunto híbrido. A velocidade de uma venda inteiramente gravada pelo EF continua desconhecida.
- O [interceptor](CatalogAudit.cs) substitui o gatilho de `audit_logs` somente em `brand`. O restante mantém os gatilhos, inclusive os de escopo, integridade, imutabilidade e movimentações. A revisão em `audit_revision` e os snapshots de `audit_record` permanecem transacionais. A política de campos de marca é explícita. Não generalizar a serialização para outras entidades sem revisar os campos sensíveis.
- A [migration inicial](CoreMigrator.cs) é a única entrada do novo histórico do EF em `ef."__EFMigrationsHistory"`. DbUp não participa dessa cópia. O preparo consolida o DDL do Core ativo da D66 em um recurso SQL, retirando o gatilho de marca. A migration preserva os objetos PostgreSQL e os índices. O contexto de migração é separado do mapeamento parcial do catálogo. Esta é uma linha de base SQL gerenciada por EF, sem snapshot completo para gerar diferenças via Code First. Não há leitura de bancos antigos, importação de migrations arquivadas ou conversão de dados. O início recusa um banco ocupado sem o novo histórico.
- As nove políticas existem inativas para permitir as duas configurações de teste. O teste com RLS forçado define o contexto local também nas leituras EF. Em operação real, essa configuração teria de ser coordenada com todos os processos antes da ativação.

## Execução local

Requisitos incluem SDK .NET 11.0.101, Python 3, PostgreSQL cliente, OpenSSL, curl e Podman com a imagem `postgres:18-alpine`. Os testes usam contas locais em bancos descartáveis, provedores simulados e as migrations da própria versão. A partir da raiz, use um diretório de trabalho novo. O primeiro publish pode ser omitido se já existir um binário da D66 idêntico ao da referência.

O protótipo injeta código na estrutura do CRUD anterior à divisão em arquivos. Para reproduzir os resultados, prepare a revisão original e os scripts do ensaio em diretório isolado. As operações abaixo leem o histórico do Git e preservam a árvore de trabalho.

```bash
work=$(mktemp -d)
mkdir "$work/reference"
git archive 5aebab86 core | tar -x -C "$work/reference"
git archive 87bf97b7 bench | tar -x -C "$work/reference"
cd "$work/reference"
python3 -B bench/jit/prepare.py "$work/core"
(cd core && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/native")
(cd "$work/core" && dotnet build tests/Decisao.Core.Api.Tests -c Release && dotnet publish src/Decisao.Core.Api -c Release --no-restore -o "$work/out")
python3 -B "$work/core/tests/test_client_routes.py"
bash bench/jit/run.sh "$work" probe
bash bench/jit/run.sh "$work" test
bash bench/jit/run.sh "$work" forced
bash bench/jit/run.sh "$work" compare "$work/native/Decisao.Core.Api"
python3 -B bench/jit/summary.py "$work/results.jsonl"
```

O [executor](run.sh) cria um contêiner por execução e o encerra ao sair. `probe` seleciona casos de migração, acesso, auditoria e fluxos do catálogo. `test` executa a configuração sem RLS, retirando apenas os sete casos que exigem bloqueio imposto pelo banco. `forced` executa a suíte inteira com as nove políticas forçadas. O [controle negativo](CatalogProbeTests.cs) verifica o efeito real de uma leitura sem filtro e de uma escrita direta em uma transação revertida. Um teste verde nesse controle significa que a lacuna foi reproduzida.

## Método

A [carga HTTP](measure.py) reutiliza o [cliente local](../ef/compare.py) sem executar a API arquivada. Cada binário recebe seu próprio banco sem RLS ativo no mesmo servidor. O teste alterna os binários e valida os valores das vendas, custos, itens, saldo e caixa. A [conferência SQL](../ef/verify-core.sql) compara os totais dos dois bancos, complementada pelas contagens de auditoria e revisões por tipo. Contagens iguais não comprovam igualdade de todos os campos. Os relatórios usam JSON. Não foi medido o tempo de geração de PDF.

Cada etapa de criação, alteração, exclusão e restauração de marcas mede 50 operações após dez aquecimentos. Cada tamanho de venda tem cinco aquecimentos e 20 amostras por binário. As leituras têm quatro clientes, um segundo de aquecimento e quatro janelas de dois segundos por binário. A tabela mostra a mediana das janelas. Nas escritas, menor tempo é melhor. Nas leituras, maior vazão é melhor. O p95 de 20 vendas é apenas indicativo. O limite de 10% de redução em leituras e 15% de aumento de latência de escrita foi proposto para triagem. A decisão final requer repetições em hardware representativo.

## Plano para uma eventual adoção

1. **Banco novo.** Fechar o modelo do EF por domínio e gerar o snapshot inicial. Revisar chaves, índices, defaults, funções, permissões, políticas e gatilhos no SQL resultante. Manter um único histórico novo. Validar instalação vazia, duas instâncias iniciando juntas e reinício sem mudanças. Até a abertura para usuários, descartar o banco de ensaio permite voltar ao Core de referência. Depois da primeira escrita real, um retorno exige estratégia própria.
2. **Isolamento.** Manter os filtros globais e a validação de escopo nas gravações. Preservar as políticas existentes e ativá-las por domínio após validar cada consumidor, incluindo relatórios, sincronização e jobs. Usar o papel da aplicação e o mesmo contexto transacional em EF e Dapper. Testar com tenant incorreto, empresa incorreta, estabelecimento incorreto quando aplicável e conexões reutilizadas. O ensaio das nove políticas não prova cobertura de todas as tabelas.
3. **Auditoria.** Manter os gatilhos de integridade, escopo e imutabilidade. Inventariar todos os escritores antes de substituir um gatilho de log, incluindo importação, cascatas, operações em lote e SQL direto. Só trocar por interceptor se toda escrita passar por ele ou houver cobertura transacional equivalente. Exigir um único evento por mudança, ator, campos antigos e novos permitidos, reversão integral em falha e paridade de revisões, lixeira e sincronização. Evitar dois produtores do mesmo evento.
4. **Desempenho.** Comparar os planos e o número de comandos das rotas que ultrapassaram os limites. Medir separadamente JIT com o SQL atual e JIT com EF, repetindo as rodadas com a mesma configuração de RLS. Incluir inicialização, alocações, concorrência, volumes representativos e p95 com amostras maiores. Conservar SQL especializado onde a diferença persistir.
5. **Expansão condicionada.** Só depois de fechar essas lacunas, migrar um domínio por vez, começando pelos cadastros. Validar vendas, estoque e financeiro com concorrência, estornos, repetição offline e perda de resposta. Reexecutar a suíte completa, os fluxos dos clientes e a publicação JIT em homologação. Registrar a decisão arquitetural e ajustar CI e implantação antes de mudar a API ativa.
