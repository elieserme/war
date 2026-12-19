# Execução automatizada da migração em 19/12/2026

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
| T11 | [Recuperação de transmissão](../../backend-next/tests/Decisao.Tests/DispatchTests.cs), [contingência](../../backend-next/tests/Decisao.Tests/OfflineNfceTests.cs) e reserva concorrente. 14 casos selecionados aprovados em x64 | Sem A1 real, homologação externa, ARM64 ou autorização de produção |
| T12 | [#151](https://github.com/elieserme/war/pull/151) verifica R$ 100 com cinco itens e dois pagamentos, R$ 400 no cenário ampliado e margem de 17,5%. Lê PDF e Excel gerados e compara com JSON e CSV | Relatório fixo. Faltam construtor visual, tela e comparação com os relatórios anteriores |
| T13 | [#148](https://github.com/elieserme/war/pull/148) verifica pagamentos simulados e [#152](https://github.com/elieserme/war/pull/152) controla vagas de convites e usuários | A baixa começa após a verificação simulada do provedor. Faltam receptor autenticado e ciclo completo de assinatura |
| T14 | Restauração lógica em contêiner sem rede, comparada ao snapshot de origem | Faltam objetos externos, papéis, recuperação por WAL, perfis de carga, RPO e RTO |

## Execução local

Windows x64, PowerShell 7.7, SDK .NET 11.0.100 executado pela raiz do repositório, Node 22.23.3 e PostgreSQL 18.6. O [workflow](../../.github/workflows/backend-next.yml) usa Linux e Node 24. O [roteiro padrão](../../backend-next/verify.sh) permanece como referência de CI.

| Verificação | Resultado |
|---|---|
| Backend e contratos | 136 testes aprovados em Release até a PR #153. Os mesmos 136 passaram em Debug com a atualização da PR #154. Nenhum ignorado nas duas execuções |
| Mobile | 140 testes em 26 suítes. Checagem de tipos aprovada. Lint com três avisos anteriores em telas de OS |
| Desktop em Windows | 90 testes aprovados. Dois específicos do Keychain do macOS e do Secret Service do Linux ignorados |
| EF Core | Modelo sem mudanças pendentes em relação ao snapshot |
| Dependências | [#154](https://github.com/elieserme/war/pull/154) atualiza Microsoft.Bcl.Cryptography para 11.0.1. A consulta NuGet incluindo transitivos não indicou pacotes vulneráveis nos seis projetos nas fontes consultadas |

Na primeira rodada ampliada, a porta 5000 já estava ocupada. DesktopWebAndMobileUseTheSameApi e MobileFiscalContract falharam na abertura do servidor e passaram ao repetir com porta dinâmica. A correção do teste de contagem do catálogo preservou a verificação de RLS forçado em todas as 19 tabelas.

### Repetir

Usar um contêiner descartável exclusivo de teste conforme o [README](../../backend-next/README.md), com `DECISAO_TEST_ADMIN` definido apenas no processo de teste. Instalar as dependências de `mobile` conforme o workflow. A partir da raiz, executar em PowerShell.

```powershell
$env:ASPNETCORE_URLS = 'http://127.0.0.1:0'
dotnet restore backend-next/Decisao.slnx
dotnet test backend-next/tests/Decisao.Tests --no-restore -c Debug -p:ClientContracts=true -p:MobileFiscalContracts=true
dotnet test desktop/tests/Decisao.Desktop.Tests -c Release
npm --prefix mobile test -- --runInBand
npm --prefix mobile run typecheck
npm --prefix mobile run lint
dotnet list backend-next/Decisao.slnx package --vulnerable --include-transitive --no-restore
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
