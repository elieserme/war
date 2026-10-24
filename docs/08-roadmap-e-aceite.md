# 08 — Roadmap, critérios de aceite e prompts para a IA

## 1. Ordem de implementação

Cada fase termina com testes passando, OpenAPI atualizado (`npm run gen:api` nos clientes) e `docs/DECISIONS.md` atualizado.

| Fase | Entregas | Depende de |
|------|----------|------------|
| **F0 — Fundação** | Estrutura do repositório (`01-visao-geral.md` §3), docker-compose (postgres 18, rustfs, mailpit), CI, esqueleto da API Quarkus (Java 25, Maven, config, logs, erros problem+json, compressão, CORS, request id, health, OpenAPI 3.1 em `/q/openapi` + Scalar UI em `/docs/` (dev e produção) + Swagger UI em `/q/swagger-ui` (só dev)), **build nativo** no CI desde o primeiro commit, infraestrutura de testes da API (`@QuarkusTest` + Dev Services, `ApiClient`, jobs `api-test` e `api-native` no CI — `09-testes-automatizados-api.md` §3 e §8) | — |
| **F1 — Núcleo da API** | Migrations Flyway de `public` e do schema de empresa, `CustomBaseModel`, multi-tenant por schema (`CustomTenantResolver`, `CustomTenantSchemas`), Envers (`CustomRevisionEntity`, revisões, lixeira e restauração genéricas), `CustomBaseResource` com filtros e paginação, numeração, storage S3 + imagens, outbox de e-mail | F0 |
| **F2 — Identidade** | Signup com seed do tenant, signin, refresh rotativo, signout, recuperar/redefinir/trocar senha, me, switch-tenant, convites, usuários, roles/permissões, empresa, lojas | F1 |
| **F3 — Admin** | refine com auth (só admin/owner), dataProvider, access control, empresa, lojas, usuários/convites, roles, lixeira global, auditoria | F2 |
| **F4 — Cadastros** | API + admin: parceiros, unidades, marcas, categorias (imagem), produtos (imagem, galeria), formas e condições de pagamento, contas financeiras, plano de contas, centros de custo, utils CEP/CNPJ. **Na API, feitos:** todos os cadastros com seed do tenant (02 §11) e testes (`RegistersTest`/`RegistersIT`); `/utils/*` e `/enums` (04 §13); **faltam:** as telas do admin (o resumo do parceiro entrou na F7) | F2, F3 |
| **F5 — Estoque e compras** | Depósitos, saldos, movimentos, custo médio, ajustes, transferências, inventário, pedidos de compra, recebimentos (estoque + conta a pagar). **Na API, feitos:** todos, com seed da loja Matriz, do depósito e das sequências, e testes de custo médio e de concorrência no saldo (`StockTest`/`PurchaseTest` e os IT); **faltam:** `parse-nfe-xml` (v1.1) e as telas | F4 |
| **F6 — Vendas e financeiro** | Vendas (orçamento → pedido → concluída), pagamentos, caixa, títulos, parcelas, baixas, transferências, extrato, estornos. **Na API, feitos:** todos, com o título a pagar do recebimento, o job de orçamentos vencidos e testes (`SalesTest`/`FinanceTest` e os IT); **faltam:** as configurações da empresa (hoje constantes), o token de aprovação de desconto e as telas | F5 |
| **F7 — Ordens de serviço** | OS completa (equipamentos, itens, status, aprovação, fotos, assinatura, conclusão, entrega com financeiro). **Na API, feitos:** todos, exceto as fotos (dependem dos anexos, 02 §9.4), com o resumo do parceiro e testes (`ServiceOrderTest`/`ServiceOrderIT`); **faltam:** as fotos, o faturamento como venda e as telas | F6 |
| **F8 — Web (Metronic)** | Cópia e limpeza da template `templates/frontend/` (layout demo 6, menus, remoção do Supabase, demos e páginas sem uso, pt-BR), auth adaptada (signin, signup wizard, recuperação, convite), dashboard, PDV, vendas, OS (quadro e detalhe), estoque, compras, financeiro, cadastros, impressão, conta | F2 (auth) e F4–F7 (telas) — pode iniciar em paralelo com F4 |
| **F9 — Mobile** | Cópia e limpeza do template `templates/mobile/` (identidade, pt-BR, remoção de mocks e telas sem uso), auth, consulta de estoque com scanner, venda, OS (abertura, execução, fechamento), comprovantes, offline de leitura e fila de fotos | F7 |
| **F10 — Relatórios e acabamento** | Dashboard e relatórios (JSON, CSV e **PDF com JasperReports**: lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, financeiro etc.), exportações CSV, jobs, observabilidade, hardening de segurança, seeds de demonstração, documentação de deploy. **Na API, feitos:** o dashboard e os 16 relatórios do 04 §12.2 em JSON, CSV e PDF, também no binário nativo, com testes (`ReportTest`/`ReportIT`, `ReportTemplatesTest`); **faltam:** as métricas dos relatórios, os jobs, a observabilidade, o hardening, o seed de demonstração e a documentação de deploy | F6–F9 |

## 2. Definition of Done (toda funcionalidade)

- [ ] Endpoint documentado no OpenAPI conforme `02-api.md` §15.1 (`@Tag` no resource, `@Operation` com `summary` e `description`) e visível no Swagger UI em dev.
- [ ] Tabela da entidade na migration de `db/tenant` (schema da empresa); teste de isolamento entre duas empresas (inclusive lixeira e revisões).
- [ ] Permissão verificada; teste de 403.
- [ ] Entidade `@Audited`, com tabela `_rev` na migration; exclusão, lixeira, restauração (com conflito) e histórico funcionando para o recurso.
- [ ] Validações com mensagens pt-BR; teste de 422.
- [ ] Valores monetários como string decimal; arredondamento conforme regra.
- [ ] Tela(s) correspondentes no cliente com estados de carregamento, vazio e erro.
- [ ] Passos correspondentes da jornada automatizada (`09-testes-automatizados-api.md` §4) implementados e passando na JVM (`@QuarkusTest`) e no binário nativo (`@QuarkusIntegrationTest`).
- [ ] Resources com `@RunOnVirtualThread`, sem `Uni`/`Multi`/extensões reativas; build nativo passando; Spotless, compilação com `-Werror` e `eslint` sem avisos.

## 3. Critérios de aceite por requisito do pedido original

| Requisito | Critério verificável |
|-----------|----------------------|
| API Quarkus (Java 25) com modelos de estoque, financeiro, compras, vendas e OS | Todas as tabelas do arquivo 03 existem via migration Flyway, são entidades Panache e têm endpoints do arquivo 04 (cadastros via `CustomBaseResource`) |
| Virtual threads, sem reativo | Todos os resources rodam em virtual thread (teste `VirtualThreadsTest`), sem pinning nos fluxos principais (`@ShouldNotPin`); nenhuma extensão ou tipo reativo do Quarkus no código (ArchUnit) |
| Build nativo | `./mvnw verify -Dnative` gera o executável e as jornadas `@QuarkusIntegrationTest` passam contra ele; a imagem de produção é a nativa |
| `id` UUID v7 | `SELECT uuid_extract_version(id) = 7` verdadeiro para todas as linhas de todas as tabelas (exceto `rev`, cujo número de revisão é exigência do Envers) em um banco populado pelos testes |
| Imagens (produto, categoria, loja) no S3, caminho no banco | Upload grava objeto no bucket com chave `{tenant}/{entidade}/{id}/{uuid}.jpg` (ou `.png` com transparência); coluna `image_path` contém só a chave; resposta traz `imageUrl` acessível; funciona com RustFS local e com R2 (trocando só variáveis) |
| Compressão JSON | Resposta de lista com `Accept-Encoding: gzip` (e `deflate`) retorna `Content-Encoding` correspondente, também no binário nativo |
| CORS admin e frontend | Preflight de `ADMIN_URL` e `WEB_URL` retorna `Access-Control-Allow-Origin` exato; origem não listada é recusada |
| OpenAPI, Scalar UI e Swagger UI | `GET /q/openapi?format=json` retorna contrato OpenAPI 3.1 válido com todas as rotas; `GET /docs/` abre a Scalar UI em dev e em produção; em dev, `GET /q/swagger-ui` abre o Swagger UI; onde é possível autenticar com o token do signin e executar qualquer endpoint (`02-api.md` §15.2) |
| Rate limit | Feito pela CDN, fora da API (`02-api.md` §8.3): as regras recomendadas estão configuradas na CDN e um excesso de requisições de um IP recebe `429` com `Retry-After` antes de chegar ao HAProxy |
| PostgreSQL + Flyway | As migrations rodam em PostgreSQL 18 limpo, em `public` e no schema de cada empresa, e a API sobe sem erro |
| JWT + usuário/empresa/roles | signup, signin, refresh, signout, recover-password, reset-password, change-password funcionam conforme arquivo 02 §5 |
| Signup com dados do usuário e da empresa | Um único `POST /auth/signup` cria empresa, owner e seed |
| Demais usuários por convite | Não existe criação direta de usuário em tenant existente fora do fluxo de convite |
| API versionada v1 | Todas as rotas sob `/v1` (a versão fica só no caminho, sem header `X-API-Version`) |
| Multi-tenant por schema | Um schema `tenant_<id>` por empresa, escolhido pelo `tid` do token; teste automatizado garante que nenhum endpoint (inclusive lixeira e revisões) vaza dados entre empresas |
| Revisões e lixeira com Envers | Para cada recurso: `DELETE` → some da lista e aparece em `/trash`; `/restore` volta com o mesmo id; `/revisions` mostra create/update/delete/restore com campos alterados e usuário |
| Relatórios em PDF | Todo relatório do catálogo (`04` §12.2) baixa em PDF direto da API (`format=pdf`), gerado com JasperReports, com cabeçalho da empresa, filtros, paginação e fontes embutidas; os valores do PDF batem com o JSON; funciona no binário nativo (`09` §4, passo 8) |
| Admin refine + MUI, só role admin | Usuário `seller` não entra no admin; `admin`/`owner` entram |
| Web baseada no Metronic demo 6 | `frontend` derivado de `templates/frontend/` com `Demo6Layout` como único layout; telas derivam dos arquivos da tabela do `06-frontend-metronic.md` §5; nenhuma referência a Supabase; signin/signup integrados à API |
| Testes automatizados da API | Jornada completa (signup → signin → produtos → compra → venda → conferência do estoque), concorrência e isolamento do `09-testes-automatizados-api.md` passam no CI e bloqueiam o merge em caso de falha |
| Mobile Expo com estoque, venda e OS | `app` derivado de `templates/mobile/` (mesmos componentes, tema e navegação, sem mocks nem telas de exemplo); as três jornadas do arquivo 07 executam de ponta a ponta contra a API |

## 4. Dados de demonstração

Comando `./mvnw quarkus:run -Dquarkus.args="seed-demo --cnpj <CNPJ de teste>"` (comando `@QuarkusMain`/Picocli, fora do binário de produção) cria um tenant fictício "Loja Demo" com: 2 lojas, 3 depósitos, 1 usuário por role (senhas gravadas em `api/seed/demo-users.md`, nunca em produção), 30 clientes, 8 fornecedores, 12 categorias com imagens de placeholder, 150 produtos (com códigos de barras válidos), 20 serviços, movimentações iniciais, 15 pedidos de compra, 200 vendas nos últimos 90 dias, 40 OS em vários status e títulos financeiros coerentes. Usar CNPJs de teste gerados com dígitos válidos (não de empresas reais).

## 5. Prompts sugeridos (um por fase)

Use sempre o prefixo:

> Você está implementando o ERP descrito em `docs/` (leia `README.md` e os arquivos citados). Siga estritamente as convenções. Ao terminar, rode lint e testes, atualize `docs/DECISIONS.md` com qualquer decisão não especificada e liste o que ficou pendente.

| Fase | Prompt |
|------|--------|
| F0 | "Implemente a Fase F0 do `08-roadmap-e-aceite.md` conforme `01-visao-geral.md` e `02-api.md` §1–4, §8.2 e §16. Inclua testes dos validadores com CNPJ numérico e alfanumérico e o build nativo no CI." |
| F1 | "Implemente a Fase F1: migrations de `public` e do schema de empresa do `03-modelo-de-dados.md`, `CustomBaseModel` e multi-tenant por schema, Envers com lixeira/restauração/revisões genéricas (`02-api.md` §6–7), `CustomBaseResource` com filtros e paginação (§8.1), storage (§9) e numeração (§10). Crie um recurso de exemplo (`units`) estendendo `CustomBaseResource`, com testes de isolamento entre empresas." |
| F2 | "Implemente a Fase F2 conforme `02-api.md` §5 e §11 e `04-endpoints-e-regras.md` §2–4." |
| F3 | "Crie `admin` conforme `05-admin-refine.md`, cobrindo empresa, lojas, usuários, convites, roles, lixeira e auditoria." |
| F4 | "Implemente os cadastros da Fase F4 na API (`04` §5 e §8–10 para formas/condições/contas/plano de contas) e as telas no admin." |
| F5 | "Implemente estoque e compras (`04` §6–7 e §11.2, §11.5) com testes de custo médio e de concorrência no saldo." |
| F6 | "Implemente vendas, caixa e financeiro (`04` §8, §10, §11.1, §11.3, §11.6) com testes de ponta a ponta do PDV com múltiplos pagamentos e do cancelamento com estorno." |
| F7 | "Implemente ordens de serviço (`04` §9 e §11.4) com testes de todas as transições válidas e inválidas." |
| F8 | "Crie `frontend` copiando `templates/frontend/` e aplicando as adaptações do `06-frontend-metronic.md` §3; depois implemente as telas pela tabela da §5, começando por layout e auth." |
| F9 | "Crie `app` copiando `templates/mobile/` e aplicando as regras do `07-mobile-expo.md` §2.2; depois implemente as telas pela tabela da §4, na ordem: auth, estoque, venda, OS." |
| Testes | Ao fim de F2, F4, F5 e F6: "Implemente os passos do `09-testes-automatizados-api.md` §4 cobertos pelas fases já concluídas (F2: passos 0–2, 10 e 11; F4: passo 3; F5: passos 4 e 8; F6: passos 5–7 e 9), na JVM e no binário nativo, e os testes da §5 aplicáveis. Não altere valores esperados sem justificar." |
| F10 | "Implemente dashboard e relatórios (`04` §12) com JSON, CSV e PDF em JasperReports (`02` §17), começando pelo catálogo `GET /reports`, `price-list`, `stock-position` e `abc-curve`; depois jobs (`02` §12), observabilidade (§13) e o seed de demonstração (`08` §4)." |

## 6. Itens da v1.1 (backlog)

- Importação de XML de NF-e na entrada de compras.
- Emissão de NFC-e/NF-e/NFS-e via provedor (Focus NFe, PlugNotas, eNotas ou similar).
- PIX dinâmico com QR Code e conciliação automática; boleto registrado.
- Conciliação bancária (OFX).
- 2FA (TOTP), login com Google.
- Notificações push e e-mail de OS (status para o cliente via WhatsApp/e-mail).
- Exportação dos dados do tenant (LGPD) e exclusão definitiva.
- Venda offline no mobile com sincronização.
- Tabelas de preço, variações de produto (grade), lotes e validade.
