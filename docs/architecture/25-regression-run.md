# Execução automatizada da migração em 19/12/2026

> **Referência histórica da API anterior.** Desde a [D54](DECISIONS.md), use o [guia do Core](../../core/README.md) e seu [plano de migração](../../core/PLANO-MIGRACAO.md). Os comandos e resultados abaixo pertencem à versão arquivada.

[Arquitetura](00-overview.md) · [Matriz de aceite](24-acceptance.md) · [Plano](23-migration-plan.md)

O ensaio usou dados sintéticos, PostgreSQL 18.6 descartável e provedores simulados. Nenhum banco do legado foi alterado. As verificações abaixo servem de evidência técnica para a revisão dos responsáveis. O piloto e o aceite formal continuam pendentes.

## Escopo das mudanças

| Cenário | Evidência | Limite |
|---|---|---|
| T01 e T02 | [#143](https://github.com/elieserme/war/pull/143) compartilha a identidade de pessoas, preserva crédito e ativação por empresa e verifica isolamento em outro tenant | O vínculo inicial exige dois cadastros vazios do mesmo tenant. Testar papéis de serviço efetivos |
| T03 a T06 | [#144](https://github.com/elieserme/war/pull/144) pesquisa códigos locais e definitivos. [#145](https://github.com/elieserme/war/pull/145) cobre ranking, recebimentos e caixa | Repetir com binários instalados e filas reais de teste |
| T07 | [#147](https://github.com/elieserme/war/pull/147) verifica dois operadores, séries e auditoria do reenvio | Aceite físico adiado. Faltam coletor, conexão instável e SMTP de homologação |
| T08 | [#149](https://github.com/elieserme/war/pull/149) fecha e reabre competências com revisão. [#153](https://github.com/elieserme/war/pull/153) mantém o mês encerrado e aplica o ajuste autorizado em mês aberto | Falta validar o plano de contas configurável e o processo com o responsável contábil |
| T09 e T10 | [#146](https://github.com/elieserme/war/pull/146) reabre SQLite em disco após conflito e perda de resposta. [#150](https://github.com/elieserme/war/pull/150) testa cursores e revogação de acesso a anexos | O servidor do teste de persistência é simulado. Repetir no dispositivo |
| T11 | [Recuperação de transmissão](../../archive/backend-ef/tests/Decisao.Tests/DispatchTests.cs), [contingência](../../archive/backend-ef/tests/Decisao.Tests/OfflineNfceTests.cs) e reserva concorrente. 14 casos selecionados aprovados em x64 | Sem A1 real, homologação externa, ARM64 ou autorização de produção |
| T12 | [#151](https://github.com/elieserme/war/pull/151) verifica R$ 100 com cinco itens e dois pagamentos, R$ 400 no cenário ampliado e margem de 17,5%. Lê PDF e Excel gerados e compara com JSON e CSV | Relatório fixo. Faltam construtor visual, tela e comparação com os relatórios anteriores |
| T13 | [#148](https://github.com/elieserme/war/pull/148) verifica pagamentos simulados e [#152](https://github.com/elieserme/war/pull/152) controla vagas de convites e usuários | A baixa começa após a verificação simulada do provedor. Faltam receptor autenticado e ciclo completo de assinatura |
| T14 | Restauração lógica comparada ao snapshot e recuperação física sintética com WAL | Faltam armazenamento externo, papéis reais, perfis de carga e validação de RPO e RTO no piloto |

## Execução local

Windows x64, PowerShell 7.7, SDK .NET 11.0.100 executado pela raiz do repositório, Node 22.23.3 e PostgreSQL 18.6. O [workflow](../../archive/workflows/backend-ef.yml) usa Linux e Node 24. O [roteiro padrão](../../archive/backend-ef/verify.sh) permanece como referência de CI.

| Verificação | Resultado |
|---|---|
| Backend e contratos | 136 testes aprovados em Release até a PR #153. Os mesmos 136 passaram em Debug com a atualização da PR #154. Nenhum ignorado nas duas execuções |
| Mobile | 140 testes em 26 suítes. Checagem de tipos aprovada. Lint com três avisos anteriores em telas de OS |
| Desktop em Windows | 90 testes aprovados. Dois específicos do Keychain do macOS e do Secret Service do Linux ignorados |
| EF Core | Modelo sem mudanças pendentes em relação ao snapshot |
| Dependências | [#154](https://github.com/elieserme/war/pull/154) atualiza Microsoft.Bcl.Cryptography para 11.0.1. A consulta NuGet incluindo transitivos não indicou pacotes vulneráveis nos seis projetos nas fontes consultadas |

Na primeira rodada ampliada, a porta 5000 já estava ocupada. DesktopWebAndMobileUseTheSameApi e MobileFiscalContract falharam na abertura do servidor e passaram ao repetir com porta dinâmica. A correção do teste de contagem do catálogo preservou a verificação de RLS forçado em todas as 19 tabelas.

### Repetir

Usar um contêiner descartável exclusivo de teste conforme o [README](../../archive/backend-ef/README.md), com `DECISAO_TEST_ADMIN` definido apenas no processo de teste. Instalar as dependências de `mobile` conforme o workflow. A partir da raiz, executar em PowerShell.

```powershell
$env:ASPNETCORE_URLS = 'http://127.0.0.1:0'
dotnet restore backend/Decisao.slnx
dotnet test backend/tests/Decisao.Tests --no-restore -c Debug -p:ClientContracts=true -p:MobileFiscalContracts=true
dotnet test desktop/tests/Decisao.Desktop.Tests -c Release
npm --prefix mobile test -- --runInBand
npm --prefix mobile run typecheck
npm --prefix mobile run lint
dotnet list backend/Decisao.slnx package --vulnerable --include-transitive --no-restore
```

### Conferir a cópia lógica durante a suíte

No PowerShell 7.4 ou posterior, em outro terminal na raiz, use o ID completo do contêiner `postgres:18` da suíte descartável. Execute enquanto a base sintética ainda estiver ativa e já contiver vendas. A fixture exclui a base ao terminar.

```powershell
docker ps --no-trunc --filter ancestor=postgres:18
$source = Read-Host 'ID completo do PostgreSQL descartável da suíte'
./docs/architecture/verify-test-restore.ps1 -SourceContainer $source -Probe
```

O [script](verify-test-restore.ps1) escolhe a maior base temporária com nome da fixture. Exporta o snapshot de uma transação somente leitura para `pg_dump`, restaura sem proprietários e privilégios em outro contêiner sem rede e compara contagens e somas de verificação das linhas de cada tabela. O arquivo temporário fica em `/tmp` no contêiner de origem até seu descarte. Apenas o PostgreSQL é iniciado no destino. O script não exibe linhas, identificadores de clientes ou credenciais.

A cópia de 78 tabelas, com 88 empresas e 48 vendas, foi conferida em 2,39 s. O tempo inclui criação do destino e comparação local. O tamanho reduzido da amostra e a ausência de serviços externos impedem extrapolar esse tempo para o piloto.


Com `-Probe`, o pgbench sorteia empresas na cópia restaurada e confere contagens e escopo de vendas e saldos sob um papel sem privilégio de ignorar RLS. Quatro clientes executaram 1.000 transações de leitura sem falhas, com p95 de 412 µs e p99 de 512 µs. Esses tempos medem somente o roteiro SQL local. A API, a rede das lojas e a concorrência com gravações ficam fora dessa medição.

### Recuperação física até um ponto nomeado

O [ensaio](verify-test-pitr.sh) usa um contêiner descartável sem rede ou volumes do host. O [workflow](../../.github/workflows/recovery.yml) executa em Linux. Para repetir em PowerShell pela raiz do repositório, execute

```powershell
Get-Content -Raw docs/architecture/verify-test-pitr.sh | docker run --rm -i --network none --user postgres --entrypoint bash postgres:18 -c "tr -d '\r' | bash"
```

Após o backup físico, o teste grava uma referência de arquivo, cria o ponto de recuperação e altera o registro. Desliga a origem, confere o backup com pg_verifybackup e recupera o registro pelo WAL arquivado. Confere leitura sem permissão de atualização e compara o SHA-256 do arquivo recuperado com o manifesto. Exige detecção de arquivo ausente ou corrompido e falha de recuperação quando falta o segmento de WAL.

Em PostgreSQL 18.6 local, decorreram 1,054 s entre a marcação após o ponto e o início da interrupção, e 1,399 s da interrupção até a conferência do arquivo. O ensaio espera o arquivamento antes da interrupção. Todos os diretórios ficam no mesmo contêiner. A amostra de um arquivo não demonstra RPO ou RTO do piloto, recuperação fora da conta principal ou retomada da aplicação.

## Continuação de T12 a T14

A [PR #160](https://github.com/elieserme/war/pull/160) agrupou vendas de janeiro e fevereiro com receitas de R$ 100 e R$ 300. O teste usou duas formas de pagamento na primeira venda e validou margem de 17,5% no total de R$ 400, ticket médio de R$ 200 e separação por competência de emissão nos quatro formatos. As contas financeiras de teste foram abertas antes das vendas para respeitar a validação de data.

A [PR #161](https://github.com/elieserme/war/pull/161) aplicou o calendário de São Paulo. Os testes da tela cobrem virada do dia entre prévia e download, mudança de ano e fevereiro bissexto. A [PR #162](https://github.com/elieserme/war/pull/162) acrescentou histórico particular com reenvio, gravação concorrente, revisão imutável e isolamento por usuário verificado também com SQL direto. A primeira comparação do reenvio detectou a diferença de precisão entre .NET e PostgreSQL. A resposta inicial agora usa microssegundos como a revisão armazenada.

A [PR #163](https://github.com/elieserme/war/pull/163) testou autoria, confirmação, publicação na empresa, restrição a proprietários de todas as empresas no tenant, bloqueio de custo, terceiro tenant, perda de propriedade e revogação. Com o compartilhamento, passaram 138 testes do backend e contratos em Debug, 252 testes web em 47 arquivos, lint e build do frontend. A tela usou API simulada. As duas novas migrations do EF foram executadas em banco descartável. A comparação lógica do T14 conferiu 80 tabelas em 2,365 s, com 70 empresas, 47 vendas e 77 tabelas com RLS forçado. As 1.000 transações de leitura terminaram sem falhas, com p95 de 407 µs e p99 de 512 µs. O escopo e os limites do ensaio permanecem os mesmos.

A [PR #164](https://github.com/elieserme/war/pull/164) verificou a notificação de pagamento com assinatura, consulta HTTP simulada e banco isolado. As repetições concorrentes resultaram em uma baixa. Houve rejeição de notificações inválidas e de dados divergentes na consulta. Permanecem pendentes a homologação externa e o ciclo comercial. Nenhum pagamento real foi realizado.

Com as cinco PRs combinadas localmente, os 139 testes do backend e contratos passaram em Release, sem casos ignorados. Para repetir, usar o roteiro de execução local acima substituindo `-c Debug` por `-c Release`. Para o frontend, executar a sequência abaixo na pasta `frontend` com as dependências instaladas pelo lockfile.

```powershell
npm test
npx eslint src
npm run build
```

A verificação `dotnet ef migrations has-pending-model-changes` foi aprovada após as migrations `PrivateReportVersions` e `ReportSharing`. O aceite continua condicionado à revisão de privilégios descrita no [README](../../archive/backend-ef/README.md), validação com uma sessão real de homologação e critérios da [matriz](24-acceptance.md).

## Contratação de vagas anuais

A [PR #166](https://github.com/elieserme/war/pull/166) implementou a [D22](DECISIONS.md) em banco de teste separado. A [suíte anual](../../archive/backend-ef/tests/Decisao.Tests/AnnualSeatTests.cs) valida o início e a última data do ciclo, exclusão da renovação, ano bissexto, arredondamento, troca de empresa, perda de propriedade, divergência da simulação, reenvio simultâneo e convites na empresa irmã. A [tela](../../frontend/src/pages/settings/annual-seats.test.tsx) foi verificada com HTTP simulado, inclusive após recarregar uma confirmação sem resposta.

- Os seis testes selecionados de cobrança e convites passaram em Release. A primeira rodada completa apontou uma contagem antiga de tabelas com RLS. A expectativa passou de 16 para 18 nos quatro esquemas verificados, preservando a exigência de RLS forçado em todas. O teste adicional consultou ciclos e adicionais sem os filtros do EF para verificar o isolamento no PostgreSQL.
- Na revisão corrigida, os 142 testes do backend e contratos passaram localmente em Debug. O frontend passou em 254 testes de 48 arquivos, lint, verificação de tipos e build. O EF não indicou alteração pendente no modelo.
- O ensaio lógico do T14 com PostgreSQL 18 conferiu 82 tabelas, das quais 79 com RLS forçado. A amostra tinha 40 empresas e 30 vendas. Foram 1.000 transações de leitura sem falhas. O ambiente incluía a extensão `btree_gist`. Nenhuma migration foi aplicada em produção e nenhum pagamento externo foi iniciado.
