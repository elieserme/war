# Plano de migração e reversão

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](DECISIONS.md)

## Revisão técnica após o [PR #119](https://github.com/elieserme/war/pull/119)

O código em `backend-next` continua em banco separado. A tabela distingue o que já pode ser exercitado dos critérios para avançar. Consulte os [testes de aceite](22-testing.md) e os [comandos e limites por módulo](../../backend-next/README.md).

| Frente | Implementação disponível | Evidência ainda necessária |
|---|---|---|
| Fundação e identidade | Escopo por empresa, RLS, auditoria, perfis e fila de e-mail | Testar o conjunto completo em PostgreSQL descartável, revisar privilégios com as contas reais de serviço e testar SMTP de homologação |
| Comercial e estoque | Embalagens, entradas, kardex, lotes, séries e reservas | Executar a prova vertical abaixo e validar contagem cega, vencimentos e reservas parciais antes de habilitar esses fluxos |
| Vendas e serviços | PDV, sincronização, devoluções e ordens de serviço | Repetir perda de resposta e troca de usuário em aparelhos reais. Conferir fila após reconstrução do espelho e visibilidade após reatribuição |
| Financeiro | Títulos, baixas, estornos, pares contábeis e DRE gerencial com grupos fixos | Reconciliar estoque, caixa e resultado por competência. Validar fechamento e plano configurável separadamente |
| Fiscal | Simulação por item, fluxos de homologação, contingência, monitor e histórico de alertas | Registrar aceite por modelo, UF, regime e cliente. Separar assinatura local, resposta de homologação e autorização de produção |
| Relatórios e operação | Consultas operacionais e especificações do construtor | Executar T12 para o construtor e T14 com restauração e carga antes do piloto |

### Próxima entrega fiscal

Contar documentos de venda por dia de criação em São Paulo e mostrar a situação atual por modelo. Contar cada documento uma única vez, independentemente de destinatários, tentativas ou reprocessamentos. Identificar rejeições, revisão e atraso separadamente. Não somar categorias sobrepostas. Testar período vazio, virada de dia, filtros e isolamento. Para medir transições históricas será necessária uma série de eventos com data própria.

## Prova vertical de regressão

Criar uma prova vertical com duas empresas no mesmo tenant e uma terceira em outro. Compartilhar pessoas entre as duas primeiras, separar produtos, importar 2 CX de 12 UN, vender 3 UN offline e reenviar. Esperar 21 UN, um único efeito financeiro e ambos os códigos pesquisáveis. Repetir consulta em empresa distinta e conferir o isolamento. Executar com emissor simulado antes da homologação externa.

## Sequência de implementação

| Etapa | Entrega | Saída para a próxima etapa |
|---|---|---|
| 0 | Congelar contrato e reunir dados sintéticos | Referência de respostas, totais e filas locais documentada |
| 1 | Comparar `backend/` com [f94625d8](https://github.com/elieserme/war/tree/f94625d84855034322ff6c8acead1c4bb331c523/backend) em árvore isolada | Mapa de código reaproveitado, testes posteriores preservados, build JIT |
| 2 | Criar banco novo, organização, identidade, assinatura, EF e RLS | T01, T02 e T13 |
| 3 | Cadastros, estoque, precificação, compra e prova vertical | T03 a T07 |
| 4 | Vendas completas, financeiro, ledger, serviços, devoluções e apps | T08 a T10, reexecução da prova vertical |
| 5 | Motor tributário e adaptadores | T11 por plataforma e cenário homologado |
| 6 | Relatórios e construtor visual na primeira versão | T12 e comparação dos relatórios existentes |
| 7 | Ensaio de implantação e restauração | T14, perfis de carga e decisão de piloto |

Em paralelo às etapas iniciais, testar cedo a viabilidade de assinatura, PDF e XML em ARM64. Não aguardar a etapa 5 para descobrir incompatibilidades nativas.

## Mudanças que exigem adaptação

- No legado, `tenantId` representa o documento da empresa. Manter mapa explícito para `(tenant UUID, company UUID)` durante a transição. Não reinterpretar o mesmo campo silenciosamente. Verificar login, troca de contexto, URLs, storage e caches.
- `productId` antigo precisa apontar à variação padrão e embalagem base. Publicar capacidade nova antes de habilitar venda por embalagem adicional em clientes antigos.
- Preservar `v1` com adaptador de borda. Mudanças incompatíveis devem ter contrato versionado. Não converter o cursor existente em timestamp. Testar apps anteriores e atuais.
- Selecionar consultas especializadas pelo plano e pela medição. Preservar trilhas de auditoria, lotes e escopos. Não restaurar todo o repositório para um commit histórico.

## Corte e retorno

O banco novo deve nascer em destino separado. Inventariar dispositivos e exportar filas não confirmadas antes de substituir espelhos de teste. Registrar último ID processado, suspender efeitos concorrentes e reconciliar documentos, saldos e protocolos. Uma única implementação transmite cada operação.

Se falhar isolamento, integridade ou transmissão, pausar o corte e preservar as filas. Antes de novas escritas, retornar ao destino anterior se compatível. Depois de novas escritas, reconciliar o diferencial antes de voltar a aceitar operações. Nunca repetir uma emissão já autorizada. Manter a API Go e os dados de referência para os demais módulos até o aceite formal. A emissão fiscal começa no motor C# com banco novo. O motor Lazarus/ACBr não faz parte da reversão fiscal.
