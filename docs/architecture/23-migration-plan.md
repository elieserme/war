# Plano de migração e reversão

> **Referência histórica da API anterior.** Desde a [D54](DECISIONS.md), use o [guia do Core](../../core/README.md) e seu [plano de migração](../../core/PLANO-MIGRACAO.md). Os comandos e resultados abaixo pertencem à versão arquivada.

**21/12/2026 • D37 e D38** — [Implantação e execução local](26-deployment.md) · [Plano atualizado por prioridade](27-remaining-plan.md). As revisões anteriores registram o contexto histórico.

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](DECISIONS.md)

## Revisão técnica de 19/12/2026

O código em `backend` continua em banco separado. A tabela distingue o que já pode ser exercitado dos critérios para avançar. Consulte os [testes de aceite](22-testing.md) e os [comandos e limites por módulo](../../archive/backend-ef/README.md).

| Frente | Implementação disponível | Evidência ainda necessária |
|---|---|---|
| Fundação e identidade | Escopo por empresa, RLS, auditoria, perfis, fila de e-mail, Essencial gratuito com avaliação opcional do Empresarial, limites por tenant, Empresarial mensal com faturamento local e cancelamento ao fim do período, retomada, recontratação, carência de sete dias com bloqueio de escrita e contratação anual proporcional na pagadora | Revisar privilégios de serviço, testar SMTP, provisionar condições anuais, ativar e monitorar o serviço de faturamento em homologação, homologar notificações e conciliação periódica de pagamentos e validar a retomada das filas em dispositivos físicos |
| [Administração da plataforma](06-identity.md) | Gestão de operadores com TOTP, recuperação, troca de senha, auditoria de acesso e revisão de divergências de reembolso | Exercitar provisionamento e persistência do chaveiro na homologação, concluir demais telas antes da substituição do painel atual |
| Comercial e estoque | Pessoas compartilhadas entre dois cadastros vazios, embalagens, recebimentos parciais, kardex, lotes, séries e reservas | Validar em lojas físicas, coletor e SMTP. A migração de cadastros já preenchidos exige tratamento próprio |
| Vendas e serviços | PDV, sincronização, devoluções e ordens de serviço | Repetir perda de resposta e troca de usuário em aparelhos reais. Conferir fila após reconstrução do espelho e visibilidade após reatribuição |
| Financeiro | Títulos, baixas, estornos, pares, DRE com grupos fixos, fechamento mensal e autorização de ajuste tardio | Completar plano configurável, reconciliar por competência e obter aceite contábil |
| Fiscal | Simulação por item, fluxos de homologação, contingência, monitor e histórico de alertas | Registrar aceite por modelo, UF, regime e cliente. Separar assinatura local, resposta de homologação e autorização de produção |
| Relatórios e operação | Ranking, agrupamentos, calendário de São Paulo, versões particulares e compartilhadas, quatro formatos, restauração lógica e ensaio físico com WAL | Completar fórmulas, filtros compostos, favoritos, publicação por perfil e outras fontes. Validar armazenamento externo, carga e recuperação completa antes do piloto |

### Acompanhamento fiscal e aceite

A [PR #121](https://github.com/elieserme/war/pull/121) entregou a série por criação e situação atual. Transições de estado precisam de eventos datados. A [matriz de aceite](24-acceptance.md) registra a evolução e as lacunas por cenário. O [registro de execução](25-regression-run.md) reúne os testes de dezembro.

## Prova vertical de regressão

Ampliar a [prova integrada](../../archive/backend-ef/tests/Decisao.Tests/VerticalRegressionTests.cs) conforme a [matriz](24-acceptance.md). O cenário completo exige uma prova vertical com duas empresas no mesmo tenant e uma terceira em outro. Compartilhar pessoas entre as duas primeiras, separar produtos, importar 2 CX de 12 UN, vender 3 UN offline e reenviar. Esperar 21 UN, um único efeito financeiro e ambos os códigos pesquisáveis. Repetir consulta em empresa distinta e conferir o isolamento. Executar com emissor simulado antes da homologação externa.

## Sequência de implementação

| Etapa | Entrega | Saída para a próxima etapa |
|---|---|---|
| 0 | Congelar contrato e reunir dados sintéticos | Referência de respostas, totais e filas locais documentada |
| 1 | Comparar `archive/backend/` com [f94625d8](https://github.com/elieserme/war/tree/f94625d84855034322ff6c8acead1c4bb331c523/backend) em árvore isolada | Mapa de código reaproveitado, testes posteriores preservados, build JIT |
| 2 | Criar banco novo, organização, identidade, assinatura, EF e RLS | T01, T02 e T13 |
| 3 | Cadastros, estoque, precificação, compra e prova vertical | T03 a T07 |
| 4 | Vendas completas, financeiro, ledger, serviços, devoluções e apps | T08 a T10, reexecução da prova vertical |
| 5 | Motor tributário e adaptadores | T11 por plataforma e cenário homologado |
| 6 | Relatórios e construtor visual na primeira versão | T12 e comparação dos relatórios existentes |
| 7 | Ensaio de implantação e restauração | T14, perfis de carga e decisão de piloto |

Em paralelo às etapas iniciais, testar cedo a viabilidade de assinatura, PDF e XML em ARM64. Não aguardar a etapa 5 para descobrir incompatibilidades nativas.

## Mudanças que exigem adaptação

- No legado, `tenantId` representa o documento da empresa. Manter mapa explícito para `(tenant UUID, company UUID)` durante a transição. Não reinterpretar o mesmo campo silenciosamente. Verificar login, troca de contexto, URLs, storage e caches.
- `productId` antigo precisa apontar à variação padrão e embalagem base. Validar venda por embalagem adicional nos clientes destinados à produção.
- Conforme [D19](DECISIONS.md), publicar a API de `backend` e as versões dos clientes validadas com ela. A compatibilidade com a API legada é dispensada. Inventariar os consumidores, atualizar contratos e testar login, escopo, sincronização, reenvio e exportações antes do corte. Reconciliar filas antigas antes de substituir clientes.
- Selecionar consultas especializadas pelo plano e pela medição. Preservar trilhas de auditoria, lotes e escopos. Não restaurar todo o repositório para um commit histórico.

## Corte e retorno

O banco novo deve nascer em destino separado. Inventariar dispositivos e exportar filas não confirmadas antes de substituir espelhos de teste. Registrar último ID processado, suspender efeitos concorrentes e reconciliar documentos, saldos e protocolos. Uma única implementação transmite cada operação.

Se falhar isolamento, integridade ou transmissão, pausar o corte e preservar as filas. Antes de novas escritas, retornar ao destino anterior se compatível. Depois de novas escritas, reconciliar o diferencial antes de voltar a aceitar operações. Nunca repetir uma emissão já autorizada. Manter a API Go e os dados de referência para os demais módulos até o aceite formal. A emissão fiscal começa no motor C# com banco novo. O motor Lazarus/ACBr não faz parte da reversão fiscal.
