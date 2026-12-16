# Auditoria, histórico e restauração

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](20-reporting.md)

## Quatro trilhas

| Trilha | Conteúdo | Consulta |
|---|---|---|
| Revisão de dados | Uma revisão por transação e retrato de cada raiz alterada | Antes e depois por entidade |
| Evento operacional | Ação, motivo, autorização, origem e efeito | Linha do tempo do documento |
| Acesso | Identidade, estabelecimento, alteração de escopo e exportações | Responsável autorizado |
| Log técnico | Tempo, componente, resultado e correlação | Diagnóstico da plataforma |

Guardar os campos auditáveis em JSONB com versão de formato. Não incluir certificados, material de assinatura, segredos, senhas, tokens ou cópias integrais indiscriminadas de requisições. Controlar visibilidade e retenção por categoria. Relacionar eventos de várias transações por `correlation_id`.

## Escrita e recuperação

O interceptor do EF captura mudanças rastreadas. Atualizações em lote, SQL direto e importações precisam registrar explicitamente o mesmo contrato de auditoria e alimentar a sincronização. Alterações e revisão são confirmadas juntas. Uma transação revertida não deixa evento de sucesso.

Manter o histórico na origem quando o próprio domínio já o fornece, como no razão ou nos XMLs. O item de venda contém a descrição usada, sem reconstrução a partir da auditoria.

Restaurar um cadastro cria nova revisão após conferir código, dependências e catálogo. Não reabrir um documento liquidado pela restauração genérica. Exigir o fluxo de correção correspondente.

**Aceite** — comparar atualização de preço via EF e reajuste em lote via SQL. Ambos registram operador, regra, valores, escopo e origem. Uma restauração mantém as revisões intermediárias.
