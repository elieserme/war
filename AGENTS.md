# decisao.net • Orientações para desenvolvimento

## Antes de modificar código

Leia o [README](README.md), as [regras do Core](core/AGENTS.md), o [plano de migração](core/PLANO-MIGRACAO.md) e os testes próximos da mudança. Use os documentos de domínio em `docs/` como referência funcional e confira a versão a que se aplicam.

A única API ativa está em `core/`. Siga a [D54](docs/architecture/DECISIONS.md). A pasta `archive/` preserva linhas históricas fora da compilação e publicação. Mantenha os projetos ativos independentes dela. A biblioteca de NFC-e do desktop está em `desktop/src/Decisao.Nfce/`.

## Regras da migração

- Código em inglês e comunicação em português brasileiro. Preservar os contratos dos clientes ativos, incluindo formatos decimais, códigos de erro, cursores e operações offline.
- Separar tenant, empresa e estabelecimento. Para cada tabela nova declarar escopo, chaves, índices e políticas. Usar SQL parametrizado, mesma transação e contexto em Npgsql. Escritas diretas participam de auditoria e sincronização.
- IDs de operação offline são estáveis. Testar repetições e perdas de resposta. Preservar filas, snapshots, saldos e lançamentos. Usar estornos para fatos efetivados.
- Confirmar efeitos locais antes de integrações externas. Nos testes usar provedores simulados ou homologação dedicada. Não incluir credenciais, PFX, XML real de clientes ou dados pessoais em fixtures e logs.
- Migrations SQL do Core ficam em `core/src/Decisao.Core.Api/Migrations/` e são executadas pelo DbUp na inicialização da API. A primeira execução exige um banco vazio. Consulte a D57. Usar PostgreSQL dedicado. Não aplicar migrations históricas nem implantar por consequência de uma alteração documental.

## Verificação

Seguir a [verificação do Core](core/README.md#verificação) e o [workflow](.github/workflows/core.yml). Executar as suítes do domínio alterado e registrar o que efetivamente rodou. Alterações em `v1` exigem comparação de contrato e fluxo nos consumidores afetados. Para a emissão, distinguir compilação, simulação e homologação.

Em mudanças documentais verificar links, caminhos e exemplos. Registrar decisões que mudam o destino em [DECISIONS.md](docs/architecture/DECISIONS.md) e manter as decisões antigas identificadas por versão.
