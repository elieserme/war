# Assinaturas e operação do SaaS

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](08-catalog.md)

A [cobrança atual](../10-plataforma-e-cobranca.md) usa assinatura por empresa. A nova assinatura pertence ao tenant e referencia uma versão imutável do plano. Registrar separadamente empresa pagadora e dados utilizados em cada fatura.

## Modelo comercial

| Registro | Responsabilidade |
|---|---|
| `plan_version`, `plan_feature`, `plan_limit` | Preço, periodicidade mensal/anual, módulos e franquias |
| `subscription`, `subscription_history`, `subscription_addon` | Vigência, alterações e recursos adicionais |
| `usage`, `invoice`, `invoice_item` | Consumo e memória de cálculo por ciclo |
| `payment`, `webhook_event` | Conciliação com Mercado Pago e repetição segura de eventos |
| `partner`, `partner_commission`, `coupon` | Indicações, comissões e descontos versionados |

Começar com teste configurável de 14 dias. Upgrade imediato, downgrade programado para o próximo ciclo se o uso couber. Definir o tratamento proporcional dos adicionais anuais antes da cobrança real. A mensalidade do decisao.net pertence ao financeiro da plataforma.

## Casos de fronteira

Proposta de medição por tenant — contar cada usuário ativo uma vez, reservar a vaga de convite pendente e consolidar lojas ativas. Documentar quais estados fiscais consomem franquia e deduplicar por documento. Ao atingir limite, informar recurso, uso e plano. Recepção de pendências anteriores e regularização fiscal exigem fluxo próprio.

Separar estados de avaliação, ativo, pendente, tolerância, leitura, suspensão e cancelamento. Prazos comerciais e retenção dependem do contrato. Testar dois convites simultâneos para a última vaga e notificações repetidas do mesmo pagamento. Uma nova versão de plano preserva as condições anteriores até migração explícita.
