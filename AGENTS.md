# decisao.net • Orientações para desenvolvimento

## Antes de modificar código

Leia o [README](README.md), a documentação do domínio em `docs/` e os testes próximos da mudança. Para a migração, consulte a [arquitetura de destino](docs/architecture/00-overview.md), as [decisões](docs/architecture/DECISIONS.md) e o [plano](docs/architecture/23-migration-plan.md). A arquitetura proposta descreve trabalho futuro. Preserve o comportamento atual ao corrigir a linha existente.

A única API ativa está em `backend/`. A pasta `archive/` preserva as linhas históricas, fora da compilação e publicação. O projeto em `core/` tem [regras próprias](core/AGENTS.md) e usa banco isolado para validação. Limite alterações à tarefa. Verifique o projeto, a versão e o contrato de cada consumidor. Não reverta a árvore inteira para recuperar o EF histórico.

## Regras da migração

- Código em inglês e comunicação com o usuário em português brasileiro. Preservar os formatos decimais, códigos de erro e cursores acordados com os clientes ativos. A D19 dispensa compatibilidade com as APIs arquivadas.
- Separar tenant, empresa e estabelecimento. Para cada tabela nova declarar escopo, chaves, índices e políticas. Usar SQL parametrizado, mesma transação e contexto em EF e Npgsql. Escritas diretas participam de auditoria e sincronização.
- IDs de operação offline são estáveis. Testar repetições e perdas de resposta. Preservar filas, snapshots, saldos e lançamentos. Usar estornos para fatos efetivados.
- Confirmar efeitos locais antes de integrações externas. Nos testes usar provedores simulados ou homologação dedicada. Não incluir credenciais, PFX, XML real de clientes ou dados pessoais em fixtures e logs.
- Migrations do novo backend são Code First. Separar o destino novo do legado. Não aplicar comandos destrutivos ou implantar por consequência de uma alteração documental.

## Verificação

Seguir [testes e aceite](docs/architecture/22-testing.md). Executar as suítes do domínio alterado e registrar o que efetivamente rodou. Alterações em `v1` exigem comparação de contrato e fluxo nos consumidores afetados. Para a emissão, distinguir compilação, simulação e homologação.

Em mudanças documentais verificar links, caminhos e exemplos. Registrar decisões que mudam o destino em [DECISIONS.md](docs/architecture/DECISIONS.md) e manter as decisões antigas identificadas por versão.
