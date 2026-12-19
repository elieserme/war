# Identidade e permissões

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](07-saas.md)

Uma conta de usuário pertence a vários contratantes por vínculos explícitos. Separar contas administrativas da plataforma conforme o [admin existente](../05-admin-plataforma.md).

## Modelo

- `identity.tenant_user` registra participação e estado do convite.
- `identity.company_user` associa o vínculo à empresa. `store_user` limita os estabelecimentos. Representar acesso a todas as lojas com opção explícita.
- Perfis agregam ações. Exemplos existentes incluem `sales.offline`, `sales.view_all` e `products.view_cost`. Reconciliar aliases antes de renomear permissões.
- Aplicar limites de desconto, valor de compra e aprovação ao escopo concedido. Duas permissões em empresas diferentes jamais se combinam para conceder uma terceira ação.

## Decisão por requisição

Avaliar recurso do plano, vínculo ativo, perfil, empresa, estabelecimento, depósito ou conta aplicável e visibilidade do registro. O servidor determina os campos permitidos. Ocultar custo também exige revisar margens, totalizadores, ordenações e filtros que dependam dele.

Na troca de empresa, substituir o contexto ativo, reavaliar permissões e particionar cache e espelhos por usuário e escopo. Preservar as filas pendentes no vínculo de origem. Manter o segundo fator já disponível.

**Cenário** — Maria administra a empresa A e vende apenas na loja 2 da empresa B. Em B, ela não pode aprovar o próprio desconto usando o perfil de A. O painel, o Excel e o mobile devem mostrar o mesmo recorte. Alterar a permissão invalida o escopo sincronizado.
