# Serviços, equipamentos e garantia

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](16-tax.md)

## Fluxo configurável

O estado interno aciona regras comuns. Cada empresa associa rótulos e etapas locais a esses estados. “Em bancada” e “Em manutenção” podem representar execução. Desativar uma etapa visual não dispensa as condições da transição.

| Momento | Efeito |
|---|---|
| Entrada e diagnóstico | Registrar cliente, bens, avarias, questionário, fotos e protocolo |
| Orçamento | Versionar peças, mão de obra, despesas, validade e condições |
| Aprovação | Vincular aceite à versão apresentada e reservar peças previstas |
| Execução | Apontar horas, pausas, deslocamentos e peças efetivamente aplicadas |
| Conclusão e entrega | Baixar somente pendências, liberar sobras, faturar e registrar entrega |
| Retorno | Abrir nova OS vinculada à anterior e identificar cobertura por item |

Uma OS admite vários equipamentos e técnicos. `service.asset` mantém histórico do bem. Modelos de checklist preservam versões e tipos de campo. Anexos e assinaturas pertencem à versão do documento. O portal do cliente exibe apenas informações publicadas para aquele atendimento.

## Custos e agenda

Separar peças do cliente, peças de garantia e consumo do depósito móvel. Apurar receita menos custo de materiais, trabalho e deslocamento, sem duplicar despesas. Exibir tempo em espera separado de horas trabalhadas.

Manutenção recorrente gera visita identificada por plano e ocorrência. Repetir o job não duplica a visita. Controlar reagendamento e cancelamento. Emitir documentos de mercadoria e serviço conforme as regras aplicáveis.

**Aceite** — técnico aplica uma peça offline, anexa foto e conclui. Se a central cancelou a OS antes do envio, preservar o trabalho e solicitar decisão de conciliação. Um reenvio não duplica o consumo.
