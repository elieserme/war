# 08 — Roadmap, critérios de aceite e prompts para a IA

## 1. Ordem de implementação

Cada fase termina com testes passando, OpenAPI atualizado (`npm run gen:api` nos clientes) e `docs/DECISIONS.md` atualizado.

| Fase | Entregas | Depende de |
|------|----------|------------|
| **F0 — Fundação** | Estrutura do repositório (`01-visao-geral.md` §3), docker-compose (postgres 18, rustfs, mailpit), CI, esqueleto da API Quarkus (Java 25, Maven, config, logs, erros problem+json, compressão, CORS, request id, rate limit por IP e por usuário com Bucket4j, health, OpenAPI 3.1 + Swagger UI em `/api/v1/docs`, exportação do contrato no build e checagens no CI), **build nativo** no CI desde o primeiro commit, infraestrutura de testes da API (`@QuarkusTest` + Dev Services, `ApiClient`, jobs `api-test` e `api-native` no CI — `09-testes-automatizados-api.md` §3 e §8) | — |
| **F1 — Núcleo da API** | Changesets Liquibase 0001–0003 + 0012–0013, `BaseEntity`/`TenantEntity` com `@Uuid7` e `@TenantId`, `JwtTenantResolver`, Envers (`RevisionInfo`, revisões, lixeira e restauração genéricas), REST Data Panache com `/search`, numeração, storage S3 + imagens, outbox de e-mail | F0 |
| **F2 — Identidade** | Signup com seed do tenant, signin, refresh rotativo, signout, recuperar/redefinir/trocar senha, me, switch-tenant, convites, usuários, roles/permissões, empresa, lojas | F1 |
| **F3 — Admin** | refine com auth (só admin/owner), dataProvider, access control, empresa, lojas, usuários/convites, roles, lixeira global, auditoria | F2 |
| **F4 — Cadastros** | API + admin: parceiros, unidades, marcas, categorias (imagem), produtos (imagem, galeria), formas e condições de pagamento, contas financeiras, plano de contas, centros de custo, utils CEP/CNPJ | F2, F3 |
| **F5 — Estoque e compras** | Depósitos, saldos, movimentos, custo médio, ajustes, transferências, inventário, pedidos de compra, recebimentos (estoque + conta a pagar) | F4 |
| **F6 — Vendas e financeiro** | Vendas (orçamento → pedido → concluída), pagamentos, caixa, títulos, parcelas, baixas, transferências, extrato, estornos | F5 |
| **F7 — Ordens de serviço** | OS completa (equipamentos, itens, status, aprovação, fotos, assinatura, conclusão, entrega com financeiro) | F6 |
| **F8 — Web (Metronic)** | Cópia e limpeza da template `templates/frontend/` (layout demo 6, menus, remoção do Supabase, demos e páginas sem uso, pt-BR), auth adaptada (signin, signup wizard, recuperação, convite), dashboard, PDV, vendas, OS (quadro e detalhe), estoque, compras, financeiro, cadastros, impressão, conta | F2 (auth) e F4–F7 (telas) — pode iniciar em paralelo com F4 |
| **F9 — Mobile** | Cópia e limpeza do template `templates/mobile/` (identidade, pt-BR, remoção de mocks e telas sem uso), auth, consulta de estoque com scanner, venda, OS (abertura, execução, fechamento), comprovantes, offline de leitura e fila de fotos | F7 |
| **F10 — Relatórios e acabamento** | Dashboard e relatórios (JSON, CSV e **PDF com JasperReports**: lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, financeiro etc.), exportações CSV, jobs, observabilidade, hardening de segurança, seeds de demonstração, documentação de deploy | F6–F9 |

## 2. Definition of Done (toda funcionalidade)

- [ ] Endpoint documentado no OpenAPI conforme `02-api.md` §15.2 (`operationId`, tag, descrição pt-BR, `x-permission`, exemplos, respostas de erro) e visível no Swagger UI; `backend/openapi/` e `schema.d.ts` regenerados no mesmo PR.
- [ ] Entidade com `@TenantId` (tenant do token); sem SQL nativo fora de `modules/reports/`; teste de isolamento entre dois tenants (inclusive lixeira e revisões).
- [ ] Permissão verificada; teste de 403.
- [ ] Entidade `@Audited`, com tabela `_aud` no changeset; exclusão, lixeira, restauração (com conflito) e histórico funcionando para o recurso.
- [ ] `version` respeitado em updates; teste de 409.
- [ ] Validações com mensagens pt-BR; teste de 422.
- [ ] Valores monetários como string decimal; arredondamento conforme regra.
- [ ] Tela(s) correspondentes no cliente com estados de carregamento, vazio e erro.
- [ ] Passos correspondentes da jornada automatizada (`09-testes-automatizados-api.md` §4) implementados e passando na JVM (`@QuarkusTest`) e no binário nativo (`@QuarkusIntegrationTest`).
- [ ] Resources com `@RunOnVirtualThread`, sem `Uni`/`Multi`/extensões reativas; build nativo passando; Spotless, compilação com `-Werror` e `eslint` sem avisos.

## 3. Critérios de aceite por requisito do pedido original

| Requisito | Critério verificável |
|-----------|----------------------|
| API Quarkus (Java 25) com modelos de estoque, financeiro, compras, vendas e OS | Todas as tabelas do arquivo 03 existem via changeset Liquibase, são entidades Panache e têm endpoints do arquivo 04 (cadastros via REST Data Panache) |
| Virtual threads, sem reativo | Todos os resources rodam em virtual thread (teste `VirtualThreadsTest`), sem pinning nos fluxos principais (`@ShouldNotPin`); nenhuma extensão ou tipo reativo do Quarkus no código (ArchUnit) |
| Build nativo | `./mvnw verify -Dnative` gera o executável e as jornadas `@QuarkusIntegrationTest` passam contra ele; a imagem de produção é a nativa |
| `id` UUID v7 | `SELECT uuid_extract_version(id) = 7` verdadeiro para todas as linhas de todas as tabelas (exceto `revinfo`, cujo número de revisão é exigência do Envers) em um banco populado pelos testes |
| Imagens (produto, categoria, loja) no S3, caminho no banco | Upload grava objeto no bucket com chave `{tenant}/{entidade}/{id}/{uuid}.jpg` (ou `.png` com transparência); coluna `image_path` contém só a chave; resposta traz `imageUrl` acessível; funciona com RustFS local e com R2 (trocando só variáveis) |
| Compressão JSON | Resposta de lista com `Accept-Encoding: gzip` (e `deflate`) retorna `Content-Encoding` correspondente, também no binário nativo |
| CORS admin e frontend | Preflight de `ADMIN_URL` e `WEB_URL` retorna `Access-Control-Allow-Origin` exato; origem não listada é recusada |
| OpenAPI e Swagger UI (também em produção) | `GET /api/v1/openapi?format=json` retorna contrato OpenAPI 3.1 válido com todas as rotas (inclusive as geradas pelo REST Data Panache); `GET /api/v1/docs` abre o Swagger UI no build de produção, onde é possível autenticar com o token do signin e executar qualquer endpoint; testes de contrato e validação das respostas (`02-api.md` §15.7) e lint/`oasdiff` no CI passam |
| Rate limit por IP | Toda rota `/api/v1` é limitada por IP do cliente (com proxies confiáveis e IPv6 por `/64`) e as rotas autenticadas também por usuário, nas faixas do `02-api.md` §8.3; estouro retorna `429` com `Retry-After` e headers `RateLimit-*`; cenários do `09-testes-automatizados-api.md` §5.5 passam |
| PostgreSQL + Liquibase | Changesets rodam em PostgreSQL 18 limpo e o Hibernate sobe com `schema-management.strategy=validate` |
| JWT + usuário/empresa/roles | signup, signin, refresh, signout, recover-password, reset-password, change-password funcionam conforme arquivo 02 §5 |
| Signup com dados do usuário e da empresa | Um único `POST /auth/signup` cria empresa, owner e seed |
| Demais usuários por convite | Não existe criação direta de usuário em tenant existente fora do fluxo de convite |
| API versionada v1 | Todas as rotas sob `/api/v1`; header `X-API-Version: 1` |
| Multi-tenant com `@TenantId` | `tenant_id` = id da empresa em todas as tabelas de negócio, como discriminador do Hibernate; teste automatizado garante que nenhum endpoint (inclusive lixeira e revisões) vaza dados entre tenants; teste ArchUnit barra SQL nativo fora de `modules/reports/` |
| Revisões e lixeira com Envers | Para cada recurso: `DELETE` → some da lista e aparece em `/trash`; `/restore` volta com o mesmo id; `/revisions` mostra create/update/delete/restore com campos alterados e usuário |
| Relatórios em PDF | Todo relatório do catálogo (`04` §12.2) baixa em PDF direto da API (`format=pdf`), gerado com JasperReports, com cabeçalho da empresa, filtros, paginação e fontes embutidas; os valores do PDF batem com o JSON; funciona no binário nativo (`09` §4, passo 8) |
| Admin refine + MUI, só role admin | Usuário `seller` não entra no admin; `admin`/`owner` entram |
| Web baseada no Metronic demo 6 | `frontend` derivado de `templates/frontend/` com `Demo6Layout` como único layout; telas derivam dos arquivos da tabela do `06-frontend-metronic.md` §5; nenhuma referência a Supabase; signin/signup integrados à API |
| Testes automatizados da API | Jornada completa (signup → signin → produtos → compra → venda → conferência do estoque), concorrência e isolamento do `09-testes-automatizados-api.md` passam no CI e bloqueiam o merge em caso de falha |
| Mobile Expo com estoque, venda e OS | `app` derivado de `templates/mobile/` (mesmos componentes, tema e navegação, sem mocks nem telas de exemplo); as três jornadas do arquivo 07 executam de ponta a ponta contra a API |

## 4. Dados de demonstração

Comando `./mvnw quarkus:run -Dquarkus.args="seed-demo --cnpj <CNPJ de teste>"` (comando `@QuarkusMain`/Picocli, fora do binário de produção) cria um tenant fictício "Loja Demo" com: 2 lojas, 3 depósitos, 1 usuário por role (senhas gravadas em `backend/seed/demo-users.md`, nunca em produção), 30 clientes, 8 fornecedores, 12 categorias com imagens de placeholder, 150 produtos (com códigos de barras válidos), 20 serviços, movimentações iniciais, 15 pedidos de compra, 200 vendas nos últimos 90 dias, 40 OS em vários status e títulos financeiros coerentes. Usar CNPJs de teste gerados com dígitos válidos (não de empresas reais).

## 5. Prompts sugeridos (um por fase)

Use sempre o prefixo:

> Você está implementando o ERP descrito em `docs/` (leia `README.md` e os arquivos citados). Siga estritamente as convenções. Ao terminar, rode lint e testes, atualize `docs/DECISIONS.md` com qualquer decisão não especificada e liste o que ficou pendente.

| Fase | Prompt |
|------|--------|
| F0 | "Implemente a Fase F0 do `08-roadmap-e-aceite.md` conforme `01-visao-geral.md` e `02-api.md` §1–4, §8.2 e §16. Inclua testes dos validadores com CNPJ numérico e alfanumérico e o build nativo no CI." |
| F1 | "Implemente a Fase F1: changesets 0001–0003, 0012 e 0013 do `03-modelo-de-dados.md`, entidades base com `@Uuid7` e `@TenantId`, Envers com lixeira/restauração/revisões genéricas (`02-api.md` §6–7), REST Data Panache com `/search` (§8.1), storage (§9) e numeração (§10). Crie um recurso de exemplo (`units`) com `PanacheEntityResource`, com testes de isolamento de tenant." |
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
