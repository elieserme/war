# Sincronização offline e compatibilidade

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](19-audit.md)

## Contrato que precisa sobreviver

O [Core ativo](../../core/src/Decisao.Core.Api/Features/Sync/SyncEndpoints.cs) atende o [desktop](../12-desktop.md) e o [mobile](../13-mobile-offline.md) em `GET /v1/sync/changes`. Os clientes reenviam o cursor opaco em `since` e recebem `cursor`, `more`, `scope` e `changes`. O mobile informa `profile=mobile`. O feed inclui exclusões. Um cursor incompatível com o escopo, a versão ou o histórico da empresa retorna `410 sync_reset`. Após [restaurar o banco](../../core/README.md#sincronização-após-restaurar-o-banco), altere a geração em todas as réplicas para invalidar também os cursores legados.

Cada página e seu cursor são confirmados juntos no banco local. Em mudança de usuário, loja, catálogo ou permissão, reconstruir somente o espelho autorizado. Preservar operações, anexos e documentos não confirmados separados do espelho. Testar transações longas e exclusões concorrentes para não perder linhas entre páginas.

## Envio

1. A mesma transação local guarda venda ou OS, UUID v7, código provisório, fila e efeito local aplicável.
2. Enviar pelo contrato existente. Preservar o ID do aplicativo e os dados históricos. Proposta de inbox com unicidade por tenant, empresa, dispositivo e operação, além de unicidade da entidade no seu escopo.
3. Na API, registrar resultado e efeitos na mesma transação. Repetição idêntica recupera o resultado. Conteúdo diferente com a mesma identidade vai para conciliação.
4. Confirmar localmente só após resposta persistida. O código `D03-000124` ou `M014-OS000007` permanece pesquisável com loja e dispositivo após receber o definitivo.

## Conflitos e continuidade

Cadastros e preços atualizados valem para operações futuras. Preservar vendas anteriores, sinalizar estoque divergente e nunca duplicar séries. Mesclar anexos da OS por ID e conciliar conflitos de estado. Processar arquivos em fila independente com verificação de integridade.

Sete dias de autorização offline e aviso 48 horas antes são valores iniciais configuráveis. Ao expirar ou mudar o plano, preservar pendências e oferecer regularização. A central mostra versão, último contato, pendências conhecidas e conflitos. Perfis PDV, vendedor e técnico recebem conjuntos mínimos.

**Aceite** — simular interrupção antes e depois do commit, perda de resposta, reinício do dispositivo, cliente anterior e alteração de catálogo com fila cheia. Uma única baixa, um único lançamento e nenhum descarte silencioso.
