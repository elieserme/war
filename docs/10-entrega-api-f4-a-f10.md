# 10 — Entrega da API: F4 a F10

> **Histórico.** Este arquivo descreve a entrega das fases F4 a F10 na API em Quarkus (removida em 2026-10-25; o código está no histórico do git), substituída pela API em ASP.NET Core em 2026-10-25 depois pela API em Rust (arquivada em `archive/backend/`) em 2026-10-31 e pela API em Go (`api/`) em 2026-11-01. As regras de negócio continuam valendo; as referências a Quarkus, Hibernate, Envers, Flyway, JasperReports e ao binário nativo são da implementação em Quarkus. A implementação atual está em 02, 03 e 09, e a troca em [DECISIONS](DECISIONS.md#troca-de-stack-da-api-02).

Este arquivo descreve o que entra neste commit: os modelos, endpoints e relatórios do ERP na API, nas fases F4, F5, F6, F7 e F10 do roadmap (08). Também lista tudo o que ainda falta. As regras detalhadas estão nos arquivos 02, 03 e 04, cada um com a seção "Implementado na F…"; as decisões tomadas durante a implementação estão no `DECISIONS.md`.

## 1. Resumo

| Fase | Entregue na API | Testes (JVM e nativo) |
|------|-----------------|------------------------|
| F4 — Cadastros | Parceiros, unidades, categorias (árvore e imagem), produtos (imagens, galeria, preço em lote), formas e condições de pagamento, contas financeiras, plano de contas, centros de custo, `/utils` e `/enums` | `RegistersTest`/`RegistersIT`, `UtilTest`, `CatalogTest`/`CatalogIT` |
| F5 — Estoque e compras | Depósitos, saldos, movimentos (kardex), ajustes e estornos, transferências, inventário, pedidos de compra e recebimentos (com conta a pagar) | `StockTest`/`StockIT`, `PurchaseTest`/`PurchaseIT` |
| F6 — Vendas, caixa e financeiro | Vendas (orçamento, confirmação, conclusão, cancelamento, impressão), caixa, títulos, parcelas e baixas, transações, transferências entre contas, extrato | `SalesTest`/`SalesIT`, `FinanceTest`/`FinanceIT` |
| F7 — Ordens de serviço | OS completa (equipamentos, itens, status, aprovação, conclusão, entrega com financeiro, assinaturas, quadro, impressão) e o resumo do parceiro | `ServiceOrderTest`/`ServiceOrderIT` |
| F10 — Relatórios e dashboard | Os 16 relatórios do 04 §12.2 em JSON, CSV e PDF (JasperReports) e o dashboard | `ReportTest`/`ReportIT`, `ReportTemplatesTest` |

Resultado final:

- JVM: 113 testes passando (`./mvnw verify`).
- Binário nativo: as 72 ITs das fases passando (`./mvnw verify -Dnative`).

## 2. Migrations do tenant (`db/tenant`)

| Migration | Conteúdo |
|-----------|----------|
| `V26.10.24.02__registers.sql` | Cadastros da F4 e seed do tenant: unidades, formas e condições de pagamento, plano de contas com `dre_group`, conta Caixa |
| `V26.10.24.03__stock.sql` | Depósitos, saldos, movimentos, transferências, inventário, compras, `document_sequence` (prefixos dos códigos, entre eles `OS-`) e seed da loja e do depósito MATRIZ |
| `V26.10.24.04__sales_finance.sql` | Caixa, vendas (itens e pagamentos), títulos, parcelas, transferências e transações; seed das contas "Conta bancária" e "Cartões a receber", ligadas às formas de pagamento |
| `V26.10.24.05__service_orders.sql` | OS, equipamentos, itens e histórico de status; FK `sales_order.service_order_id` |

As tabelas auditadas têm `_rev` e, nas coleções, `_link_rev` (Envers).

## 3. Endpoints

Todos ficam sob `/v1`, com permissões por papel e respostas de erro em problem+json (02 §8). Os CRUDs seguem o padrão do `CustomBaseResource`: lista paginada com filtros e `q`, lixeira, revisões e auditoria.

### 3.1 Cadastros (F4)

| Rota | Além do CRUD |
|------|--------------|
| `/partners` | `GET /lookup`, `GET /{id}/summary` (vendido, comprado, a receber, vencido, a pagar, OS abertas) |
| `/units`, `/cost-centers`, `/payment-methods`, `/payment-terms` | — |
| `/product-categories` | `GET /tree`, `PUT`/`DELETE /{id}/image` |
| `/products` | `GET /lookup`, imagem principal e galeria (`/{id}/images`, ordem), `POST /bulk-price`, `GET /{id}/stock`, `GET /{id}/movements`; filtros `categoryId` (com subcategorias), `lowStock`, `storeId` |
| `/financial-accounts` | `GET /{id}/statement`; o saldo de abertura trava depois do primeiro lançamento |
| `/financial-categories` | `GET /tree` |
| `/utils` | `GET /cep/{cep}`, `GET /cnpj/{cnpj}`, `GET /ibge/cities`, `GET /banks` |
| `/enums` | Valores e rótulos pt-BR de todos os enums do modelo |

### 3.2 Estoque e compras (F5)

| Rota | Ações |
|------|-------|
| `/warehouses` | CRUD |
| `/stock` | `GET /balances`, `GET /movements`, `POST /adjustments`, `POST /movements/{id}/reverse` |
| `/stock/transfers` | `POST /{id}/complete`, `POST /{id}/cancel` |
| `/inventory-counts` | `POST /{id}/start`, `PUT /{id}/items`, `POST /{id}/close`, `POST /{id}/cancel` |
| `/purchase-orders` | `POST /{id}/send`, `POST /{id}/cancel`, `POST /{id}/receive` |
| `/purchase-receipts` | `POST /{id}/confirm` (entrada no estoque ao custo médio e conta a pagar pela condição), `POST /{id}/cancel` |

Regras principais:

- O custo médio é ponderado.
- Não há estoque negativo; a configuração da empresa para permiti-lo ainda não existe.
- Os documentos vão de rascunho a confirmado ou cancelado, com bloqueio pessimista nas transições.

### 3.3 Vendas, caixa e financeiro (F6)

| Rota | Ações |
|------|-------|
| `/sales-orders` | `POST /calculate`, `/{id}/quote`, `/{id}/confirm` (reserva o estoque), `/{id}/complete` (baixa o estoque e recebe), `/{id}/cancel` (desfaz estoque e dinheiro em até 7 dias), `/{id}/duplicate`, `GET /{id}/print` |
| `/cash-sessions` | `GET /current`, `POST /open`, `/{id}/withdrawal`, `/{id}/supply`, `GET /{id}/summary`, `POST /{id}/close` (diferença lançada) |
| `/financial-titles` | Títulos manuais (parcelas pela condição de pagamento), `POST /{id}/cancel`; os títulos gerados por documentos não são editados aqui (`409 source_document`) |
| `/financial-installments` | Lista, `POST /{id}/settle` (juros, multa, desconto), `POST /settle-batch` |
| `/financial-transactions` | Lançamento manual, `POST /{id}/reverse` (estorno) |
| `/financial-transfers` | Transferência entre contas (dois lançamentos); excluir estorna |

Regras principais:

- **Totais da venda:**
  - O desconto geral é rateado entre os itens.
  - Acima de 10% o desconto exige aprovação.
  - O orçamento vale 15 dias, com expiração por job.
- **Pagamento:**
  - Cada pagamento vira um título recebido na conta da forma de pagamento, descontada a taxa do cartão.
  - Venda a prazo gera um título em aberto, dividido em parcelas pela condição de pagamento.
  - O serviço `Charges` concentra essas regras e é usado pela venda e pela OS.
- **Caixa:** é obrigatório (configuração fixa até existirem as configurações da empresa). O dinheiro entra no caixa da sessão aberta.

### 3.4 Ordens de serviço (F7)

| Rota | Ações |
|------|-------|
| `/service-orders` | CRUD (excluir só a OS aberta); filtros `q` (também por cliente, série, IMEI e modelo do equipamento), `openedFrom`/`To`, `promisedFrom`/`To`, `overdue` |
| | `PUT /{id}/items`, `PUT /{id}/equipments`, `POST /{id}/assign` |
| | `POST /{id}/status` (transições do 04 §11.4), `POST /{id}/approval` (aprovação ou recusa do orçamento) |
| | `POST /{id}/complete` (baixa as peças e define a garantia), `POST /{id}/deliver` (recebe e grava a assinatura do cliente), `POST /{id}/cancel` |
| | `PUT /{id}/signature` (cliente ou técnico), `GET /board` (quadro por status), `GET /{id}/print` |

Regras principais:

- **Peças:**
  - São reservadas quando a OS entra em execução.
  - Saem do estoque na conclusão.
  - Voltam ao estoque quando a OS é reaberta ou cancelada.
- **Histórico:** cada mudança de status fica registrada.
- **Visibilidade:** sem `service_orders.view_all`, o usuário só vê as OS em que é técnico ou atendente. A senha do equipamento só aparece para o técnico.
- **Categoria da receita:** "Prestação de serviços" quando os serviços valem pelo menos o mesmo que as peças; caso contrário, "Vendas de mercadorias".

### 3.5 Relatórios e dashboard (F10)

| Rota | O que faz |
|------|-----------|
| `GET /reports` | Catálogo dos relatórios que o usuário pode emitir, com parâmetros e colunas |
| `GET /reports/{id}?format=json\|csv\|pdf` | O relatório; `Accept: application/pdf` também gera o PDF |
| `GET /dashboard/summary` | Vendas do período comparadas ao anterior, OS por status, contas que vencem hoje e vencidas, saldos das contas, estoque baixo e os 5 produtos mais vendidos |
| `GET /dashboard/sales-chart` | Vendas por dia, semana ou mês |

Os relatórios são:

| Grupo | Relatórios |
|-------|------------|
| Estoque | `price-list`, `stock-position`, `stock-valuation`, `stock-movements` (kardex), `low-stock`, `inventory-count-sheet` |
| Vendas | `abc-curve`, `sales`, `sales-orders`, `commissions`, `service-orders` |
| Financeiro | `financial-titles`, `cash-flow`, `dre`, `aging`, `cash-session` |

Regras principais:

- **Mesma consulta:** os três formatos saem da mesma consulta.
- **CSV:** separador `;`, UTF-8 com BOM e números com vírgula.
- **PDF (JasperReports 7.1):**
  - Cabeçalho com logo, CNPJ e filtros aplicados.
  - Subtotais por grupo, total geral, "Página X de Y" e fonte DejaVu embutida.
- **Limites:**
  - Mais de 20.000 linhas → `422 report_too_large`.
  - No máximo 366 dias de período.
  - Geração de PDF limitada por semáforo; o excedente espera e então recebe `503` com `Retry-After`.
- **Visibilidade:** a mesma das telas. Custo e margem exigem `products.view_cost`; vendas e OS de outros usuários exigem `view_all`.

## 4. Mudanças transversais

- **Novos helpers em `custom/`:**
  - `CustomDocumentResource`: status editáveis, transições com bloqueio e `transition()`.
  - `CustomSequences`: códigos como `PV-000001` e `OS-000001`.
  - `CustomWhere`: filtros opcionais em JPQL e paginação.
  - `CustomDates`, `CustomTree`, `CustomImageEndpoints`, `CustomDocuments`.
- **`CustomProblemMapper`:** todo problema 503 responde com `Retry-After: 1`.
- **Storage:**
  - `Storage.read(key)` e `Images.read(key)`, usados para o logo nos PDFs.
  - `Images.replaceBytes(...)`, usado pela assinatura em base64.
- **`pom.xml`:**
  - Entra `quarkus-jasperreports` 1.4.3.
  - Entra `pdfbox` 3.0.5, só nos testes.
  - `zstd-jni` fixado em `1.5.7-17`: as versões seguintes usam FFM no Java 22+, o que quebra a build nativa.
- **`application.properties`:**
  - `quarkus.locales=pt-BR,en-US`: sem isso, o PDF nativo sai com números em inglês.
  - `report.max-rows`, `report.timeout-seconds` e `report.max-concurrent`, lidos de `REPORT_MAX_ROWS`, `REPORT_TIMEOUT_SECONDS` e `REPORT_MAX_CONCURRENT`.
- **Templates:** `src/main/jasperreports/` tem `_styles.jrtx`, `_header.jrxml`, `_header_landscape.jrxml` e um `.jrxml` por relatório.
- **Docs:** 02, 03, 04, 08 e `DECISIONS.md` atualizados fase a fase.

## 5. Pendências

### 5.1 API

| Item | Origem |
|------|--------|
| `GET/PUT /companies/current` completo e os demais dados da empresa; imagem e demais campos da loja | 04 §4 |
| Configurações da empresa (`settings`): estoque negativo, caixa obrigatório, limite de desconto, validade do orçamento, janela de cancelamento, assinatura obrigatória na entrega da OS. Hoje são constantes em `StockService`, `Sales` e `ServiceOrder` | 02 §11 |
| Token de aprovação de desconto acima do limite (hoje a aprovação é pela permissão de quem conclui) | 04 §8, §11.3 |
| Anexos (02 §9.4), entre eles as **fotos da OS** | 02 §9.4, 04 §9 |
| Limpeza de arquivos órfãos do storage e health check do storage | 02 §9.5 |
| `parse-nfe-xml` (importação de NF-e de compra) | v1.1 |
| Recorrência de títulos e conciliação bancária | 04 §10 |
| Faturamento da OS como venda (`salesOrderId`) | 04 §9 |
| Filtro por loja do vínculo (`membership_store`) nos dados | 04 §4 |
| Fuso por empresa (`companies.timezone`); hoje é `America/Sao_Paulo` fixo | 02 §17.2 |
| Seed do restante do tenant (configurações) | 02 §11 |

### 5.2 F10 — acabamento

| Item | Origem |
|------|--------|
| Métricas dos relatórios (`report_generation_seconds`, `report_rows`) e observabilidade em geral (Micrometer/Prometheus, logs JSON) | 02 §13, §17.3 |
| Jobs restantes | 02 §12 |
| Hardening de segurança | 08 |
| Seed de demonstração | 08 §4 |
| Documentação de deploy | 08 |
| Custo das mercadorias vendidas pelo estoque na DRE (hoje entram as compras, 2.01) | DECISIONS |

### 5.3 Clientes

| Item | Origem |
|------|--------|
| Admin: TreeView de categorias e plano de contas, autocompletar do CEP, usuários/convites/perfis, empresa e configurações, lixeira e auditoria globais, exportar CSV das listas, testes (as telas dos módulos F4 a F10 já existem, 05 §7) | 05 |
| F8 — Web (Metronic): cópia da template, auth, dashboard, PDV, vendas, OS, estoque, compras, financeiro, cadastros, impressão | 06, 08 |
| F9 — Mobile (Expo): auth, estoque com scanner, venda, OS, comprovantes, offline de leitura e fila de fotos | 07, 08 |

### 5.4 Operação e segurança

- **Senha antiga do admin:** foi removida do `admin/README.md`, mas continua no histórico do git (commit `be1eb447`, remoto `elieserme/war`). Ela precisa ser trocada.
- **Imagem nativa em contêiner:** o `Dockerfile.native` já instala `freetype` e `fontconfig`, que o AWT do JasperReports exige. Uma imagem `micro` precisaria deles também.

### 5.5 Testes a reforçar

Os testes deste commit chamam a API por HTTP com banco real (`*Test`) e rodam de novo contra o binário nativo (`*IT`). Conferindo rota por rota, quase tudo é exercitado. Estes são os pontos em que a cobertura ficou rasa e que valem uma revisita:

| Ponto | Situação hoje | O que falta |
|-------|---------------|-------------|
| `PUT/DELETE /product-categories/{id}/image` | Nenhum teste chama a rota. Ela usa o mesmo código da imagem do produto, que é testada | Enviar, trocar e remover a imagem da categoria; conferir a URL e a miniatura |
| `POST /sales-orders/{id}/complete` | A conclusão é testada só pelo atalho `complete: true` na criação, que passa pela mesma lógica | Concluir uma venda salva e uma confirmada (com reserva), e recusar a conclusão de orçamento vencido (`409 quote_expired`) |
| Permissões | O 403 e a visibilidade são testados nos pontos principais: vendedor, técnico, custo, `view_all` | A falta de cada permissão em cada rota (`*.create`, `*.update`, `*.cancel`, `*.complete`, `reports.*`, `dashboard.read`), talvez como um teste de tabela |
| Regras de cálculo | Testadas só pelos resultados da API; não há testes de unidade | Testes de unidade para o rateio do desconto geral (`SalesTotals`), a divisão das parcelas (`Finance.split`, centavos na primeira), o custo médio ponderado (`StockService`) e as classes da curva ABC (empates, `includeZero`, limites) |
| Valores dos relatórios | Todos os 16 são gerados nos três formatos. Os valores só são conferidos em `price-list`, `stock-valuation`, `abc-curve`, `sales` por forma de pagamento, `low-stock`, `cash-session` e `sales-orders` por vendedor | Conferir linhas e totais de `stock-position`, `stock-movements` (saldos inicial e final), `inventory-count-sheet`, `sales` nos demais agrupamentos, `commissions`, `service-orders`, `financial-titles`, `cash-flow` (realizado e projetado), `dre` e `aging` |
| Limites dos relatórios | Não testados | `422 report_too_large` (com `report.max-rows` baixo num perfil de teste) e o `503` com `Retry-After` quando o semáforo esgota |
| CSV dos relatórios | Conteúdo conferido só na lista de preços | Um relatório agrupado e um com datas, para conferir o formato de grupo, data e número |
| Dashboard | Testado com vendas só no período atual | A comparação com o período anterior (`totalChangePercent`), as contas que vencem hoje e as vencidas, e o filtro `storeId` |
