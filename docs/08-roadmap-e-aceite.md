# 08 — Roadmap, critérios de aceite e prompts para a IA

## 1. Ordem de implementação

A API é a de `api/` (Go, fiber), com as fases F0 a F7 e F10 da API feitas. As implementações anteriores, abandonadas, estão indexadas em [DEPRECATED.md](DEPRECATED.md). Os testes da API estão no `09-testes-automatizados-api.md`.

Cada fase termina com testes passando, OpenAPI em dia (servido em `/openapi/v1.json`: o CRUD gerado dos `Spec`, o resto em `internal/docs/custom.json`, conferido pelo `tenancy/contract_test.go`) e `docs/DECISIONS.md` atualizado.

| Fase | Entregas | Depende de |
|------|----------|------------|
| **F0 — Fundação** | Estrutura do repositório (`01-visao-geral.md` §3), docker-compose (postgres 18 e a API), CI, esqueleto da API em Go com fiber (settings por variáveis de ambiente, logs, erros problem+json, compressão, CORS, request id, health em `/health`, OpenAPI em `/openapi/v1.json` + Scalar UI em `/docs` (dev e produção)), infraestrutura de testes da API (`go test` com PostgreSQL embarcado e a API em `httptest`, workflow `api.yml` — `09-testes-automatizados-api.md` §3 e §8) | — |
| **F1 — Núcleo da API** | Migrations SQL do Atlas, `core.Spec` e o CRUD genérico, multi-tenant com `tenant_id` em toda tabela de empresa e em toda consulta, histórico (`Tx`, `audit_revision`/`audit_record`, revisões, lixeira e restauração genéricas), filtros e paginação, numeração, storage S3 + imagens, outbox de e-mail | F0 |
| **F2 — Identidade** | Signup com seed do tenant, signin, refresh rotativo, signout, recuperar/redefinir/trocar senha, me, switch-tenant, convites, usuários, roles/permissões, empresa, lojas | F1 |
| **F3 — Admin** | Feita e depois refeita como o painel da plataforma (05, 10: P1 a P4 feitas, sem refine desde a P2); as telas da empresa (lojas, usuários/convites, perfis, lixeira, auditoria) ficaram no `frontend/` (06) | F2 |
| **F4 — Cadastros** | API + admin: parceiros, unidades, marcas, categorias (imagem), produtos (imagem, galeria), formas e condições de pagamento, contas financeiras, plano de contas, centros de custo, utils CEP/CNPJ. **Na API, feitos:** todos os cadastros com seed do tenant (02 §11) ; `/utils/*` e `/enums` (04 §13); **faltam:** nada da v1 (as telas ficaram no `frontend/`, 06; o resumo do parceiro entrou na F7) | F2, F3 |
| **F5 — Estoque e compras** | Depósitos, saldos, movimentos, custo médio, ajustes, transferências, inventário, pedidos de compra, recebimentos (estoque + conta a pagar). **Na API, feitos:** todos, com seed da loja Matriz, do depósito e das sequências; **faltam:** `parse-nfe-xml` (v1.1); as telas estão no `frontend/` (06) | F4 |
| **F6 — Vendas e financeiro** | Vendas (orçamento → pedido → concluída), pagamentos, caixa, títulos, parcelas, baixas, transferências, extrato, estornos. **Na API, feitos:** todos, com o título a pagar do recebimento e o job de orçamentos vencidos; **faltam:** as configurações de estoque negativo e de caixa obrigatório (as de desconto, validade do orçamento e garantia da OS feitas em 2026-12-12, com a tela em Configurações > Empresa, e o token de aprovação de desconto, `POST /auth/verify-approval`, com o diálogo no PDV e na venda do web), o limite e a aprovação de desconto no mobile (ainda 10% fixo no cliente; a API decide); no desktop, as configurações da empresa e a aprovação do gerente feitas em 2026-12-12 (12 §3.1, §4.1) | F5 |
| **F7 — Ordens de serviço** | OS completa (equipamentos, itens, status, aprovação, fotos, assinatura, conclusão, entrega com financeiro). **Na API, feitos:** todos, exceto as fotos (dependem dos anexos, 02 §9.4), com o resumo do parceiro; **faltam:** o faturamento como venda (as fotos estão feitas desde 2026-11-20, 02 §9.4, e as telas no `frontend/`, 06) | F6 |
| **F8 — Web** | `frontend/` em React + Vite + Tailwind + shadcn/ui (layout dashboard-01, `06-frontend.md`), auth (signin, signup wizard, recuperação, convite), dashboard, PDV, vendas, OS (quadro e detalhe), estoque, compras, financeiro, cadastros, impressão, conta | F2 (auth) e F4–F7 (telas) — pode iniciar em paralelo com F4 |
| **F9 — Mobile** | Cópia do template `examples/mobile/` para `mobile/`, atualização para o Expo SDK 58, limpeza do template (identidade, pt-BR, remoção de mocks e telas sem uso), auth (entrada com duas etapas, recuperação, empresa e loja), consulta de estoque com scanner e offline de leitura do produto, venda com comprovante, OS (abertura, execução, fechamento, comprovantes de entrada e entrega, assinatura e a fila de fotos), o convite pelo link e a biometria (**feitas**, 07 §2.3 a §2.8); faltam o EAS, os arquivos de verificação dos links e o teste em aparelho | F7 |
| **F10 — Relatórios e acabamento** | Dashboard e relatórios (JSON, CSV e **PDF**: lista de preços, posição e valorização de estoque, kardex, curva ABC, vendas, financeiro etc.), exportações CSV, jobs, observabilidade, hardening de segurança, seeds de demonstração, documentação de deploy. **Na API, feitos:** o dashboard, os 16 relatórios do 04 §12.2 em JSON, CSV e PDF, com testes (`api/internal/reports`), os jobs (e-mails, limpeza, orçamentos vencidos), o seed de demonstração (§4, `api/internal/demo`) e o compose de produção (01 §6); **faltam:** as métricas dos relatórios, a observabilidade e o hardening | F6–F9 |
| **F12 — Desktop** | App offline first em `desktop/` (`12-desktop.md`): SQLite, sincronização de produtos, estoque, vendas e OS em segundo plano (SSE e pull), venda e OS offline com id do cliente. **F12.1 a F12.6 feitas** no app Lazarus (arquivado em 2026-12-10, DEPRECATED.md §5), com as rotas da API (F12.2 `GET /v1/sync/changes`, ids do cliente, `offlineAt` e `stockReview`; F12.3 `GET /v1/sync/events`), que seguem valendo. **Refeito em C# e Avalonia** para Windows (Microsoft Store) e Linux (AppImage): **F12.7 a F12.10 feitas** (a base com a sessão e o EF, a sincronização com a fila, o PDV com o pagamento e o comprovante, as OS e os produtos; 48 testes, as telas no Avalonia.Headless); **F12.11 (distribuição) com a CI pronta** (o AppImage com o `latest.json` assinado, o `.msixbundle` da Store e o assinado com o `.appinstaller`, a release em `decisao/atende-windows`, a partir da 0.3.0), faltando os secrets, a conta do Partner Center e o certificado (12 §10, §11) | F9 |
| **F13 — Mobile offline** | O modelo do desktop no app (`13-mobile-offline.md`): banco local cifrado, venda e OS sem conexão, fila de envio, o perfil `mobile` do sync, os aparelhos e o segundo plano. **F13.1 (APIs) feita**: `sync_device` e `/v1/sync/devices`, o perfil `mobile` e o `deviceId` no sync, as permissões `sales.offline` e `service_orders.offline` (com a migração dos perfis), a venda offline no caixa já fechado (`lateEntry`, `lateCash`, a diferença refeita) e o aviso de fila no fechamento (`pendingDevices`), na API; no frontend, os avisos no caixa e na venda e os aparelhos no acesso do membro. **F13.2 (a base local do app) feita**: o SQLite cifrado com as migrações, os espelhos e a fila, o motor (registro do aparelho, envio em ordem com conflitos e novas tentativas, puxada com o cursor e o `410`, limpeza da janela, trava entre o app e a tarefa) e o serviço (SSE, timer, rede, primeiro plano), 22 testes. **F13.3 (as telas no local) feita**: estoque, produto, código lido, clientes e OS lendo do banco, a fila de envio, a entrada sem conexão, a saída com a fila e as fotos na mesma fila. **F13.4 (a venda offline) feita**: a venda no aparelho com o código provisório, a baixa local, o comprovante provisório e o cliente novo sem conexão. **F13.5 (a OS offline) feita**: a abertura no aparelho com o código provisório, o comprovante de entrada provisório e as fotos depois da OS. **F13.6 (o segundo plano) feita**: a tarefa do sistema envia a fila e, no Wi-Fi, puxa as mudanças, sem rodar junto com o app. **F13.7 (o push) feita, desligada** até o projeto do EAS, as credenciais de push e o `EXPO_PUSH_ACCESS_TOKEN` existirem (13 §3.4) | F9, F12 |

## 2. Definition of Done (toda funcionalidade)

- [ ] Endpoint documentado no OpenAPI conforme `02-api.md` §15.1 (tag e resumo do endpoint) e visível na Scalar UI.
- [ ] Tabela em `api/db/schema.sql` e a migration escrita pelo Atlas (`mise run migration -- <nome>`), com `tenant_id`, chaves e FKs começando por ele (02 §18.1); todo SQL da API filtra por `tenant_id` (a guarda dos testes reprova o que não filtra); teste de isolamento entre duas empresas (inclusive lixeira, revisões e relatórios).
- [ ] Permissão verificada; teste de 403.
- [ ] Entidade com `core.Spec` (histórico em `audit_record`); exclusão, lixeira, restauração (com conflito) e histórico funcionando para o recurso.
- [ ] Validações com mensagens pt-BR; teste de 422.
- [ ] Valores monetários como string decimal; arredondamento conforme regra.
- [ ] Tela(s) correspondentes no cliente com estados de carregamento, vazio e erro.
- [ ] Passos correspondentes da jornada automatizada (`09-testes-automatizados-api.md` §4) implementados e passando (`go test ./...`).
- [ ] Acesso ao banco, ao storage e a serviços externos recebendo o `context.Context` da requisição; `gofmt`, `go vet` e `eslint` sem avisos.

## 3. Critérios de aceite por requisito do pedido original

| Requisito | Critério verificável |
|-----------|----------------------|
| API (Go, fiber) com modelos de estoque, financeiro, compras, vendas e OS | Todas as tabelas do arquivo 03 existem via migration e têm endpoints do arquivo 04 (cadastros via `Spec` e o CRUD genérico) |
| Enxuta | Toda chamada ao banco, ao storage e ao SMTP recebe o contexto da requisição; a imagem (`api/Dockerfile`) sobe em poucos segundos e completa a jornada e o benchmark com limite de 512 MB de memória |
| `id` UUID v7 | `SELECT uuid_extract_version(id) = 7` verdadeiro para todas as linhas de todas as tabelas (exceto `audit_revision`, cujo número de revisão é sequencial, e `company`, cujo id é o CNPJ) em um banco populado pelos testes |
| Imagens (produto, categoria, loja) no S3, caminho no banco | Upload grava objeto no bucket com chave `{tenant}/{entidade}/{id}/{uuid}.jpg` (ou `.png` com transparência); coluna `image_path` contém só a chave; resposta traz `imageUrl` acessível; funciona com RustFS local e com R2 (trocando só variáveis) |
| Compressão JSON | Resposta de lista com `Accept-Encoding: gzip` retorna `Content-Encoding: gzip` (feita pela própria API, 02 §3); `br` e `deflate` não são oferecidos |
| CORS admin e frontend | Preflight de `ADMIN_URL` e `WEB_URL` retorna `Access-Control-Allow-Origin` exato; origem não listada é recusada |
| OpenAPI e Scalar UI | `GET /openapi/v1.json` retorna contrato OpenAPI válido com todas as rotas; `GET /docs` abre a Scalar UI em dev e em produção, onde é possível autenticar com o token do signin e executar qualquer endpoint (`02-api.md` §15.2) |
| Rate limit | Feito pela CDN, fora da API (`02-api.md` §8.3): as regras recomendadas estão configuradas na CDN e um excesso de requisições de um IP recebe `429` com `Retry-After` antes de chegar à API |
| PostgreSQL + migrations | As migrations rodam em PostgreSQL 18 limpo, com um usuário que não é superusuário, e a API sobe sem erro |
| JWT + usuário/empresa/roles | signup, signin, refresh, signout, recover-password, reset-password, change-password funcionam conforme arquivo 02 §5 |
| Signup com dados do usuário e da empresa | Um único `POST /auth/signup` cria empresa, owner e seed |
| Demais usuários por convite | Não existe criação direta de usuário em tenant existente fora do fluxo de convite |
| API versionada v1 | Todas as rotas sob `/v1` (a versão fica só no caminho, sem header `X-API-Version`) |
| Multi-tenant por `tenant_id` | Todas as empresas nas mesmas tabelas, cada linha com o seu `tenant_id`, e toda consulta filtra pela empresa do `tid` do token; teste automatizado garante que nenhum endpoint (inclusive lixeira, revisões e relatórios) vaza dados entre empresas e que a numeração dos documentos é por empresa |
| Revisões e lixeira | Para cada recurso: `DELETE` → some da lista e aparece em `/trash`; `/restore` volta com o mesmo id; `/revisions` mostra create/update/delete/restore com campos alterados e usuário |
| Relatórios em PDF | Todo relatório do catálogo (`04` §12.2) baixa em PDF direto da API (`format=pdf`), gerado pela própria API, com cabeçalho da empresa, filtros, paginação e acentuação correta; os valores do PDF batem com o JSON (`09` §4, passo 8) |
| Admin da plataforma | Só uma conta de operador (`platform_account`) com o segundo fator entra; um token de empresa, de qualquer role, é recusado nas rotas `/v1/platform/*` |
| Web com shadcn/ui | `frontend` com o layout dashboard-01 do shadcn/ui como único layout (`06-frontend.md`); signin/signup integrados à API |
| Testes automatizados da API | Jornada completa (signup → signin → produtos → compra → venda → conferência do estoque), concorrência e isolamento do `09-testes-automatizados-api.md` passam no CI e bloqueiam o merge em caso de falha |
| Mobile Expo com estoque, venda e OS | `mobile/` derivado de `examples/mobile/` (mesmos componentes, tema e navegação, sem mocks nem telas de exemplo); as três jornadas do arquivo 07 executam de ponta a ponta contra a API |

## 4. Dados de demonstração

Comando `seed-demo` da própria API (`api/internal/demo/demo.go`), **pode rodar em produção**:

```shell
docker compose -f docker-compose.prod.yml run --rm api seed-demo            # no servidor
go run ./cmd/decisao seed-demo --password Demo-2026                       # em dev, em api/
```

O argumento é tratado no `cmd/decisao/main.go`: a API sobe só no loopback (porta efêmera), sem os jobs, e o seed cria a empresa **pelos endpoints**, com todas as regras de negócio. Ele nunca altera outra empresa e recusa um CNPJ ou e-mail já cadastrado (`409` → código de saída 1). Os e-mails de boas-vindas e convite dos usuários demo são apagados do outbox, nunca enviados.

| Opção | Padrão |
|-------|--------|
| `--cnpj` | CNPJ alfanumérico fictício `DEMO…0001` com dígitos válidos |
| `--trade-name` | `Loja Demo` |
| `--password` | aleatória, impressa uma vez no fim (as senhas não ficam em arquivo) |
| `--owner-email` / `--email-domain` | `dono.<cnpj>@demo.decisao.net`; os demais `<role>.<cnpj>@<domínio>` |
| `--seed` | `2026` (a mesma semente gera os mesmos dados) |
| `--no-images` | sem a opção, gera as imagens das categorias (PNG com as iniciais, enviadas ao storage) |

Conteúdo: 2 lojas (MATRIZ e Filial Centro) e 3 depósitos; 1 usuário por role (`owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance`); 30 clientes (26 pessoas, 4 empresas) e 8 fornecedores, com CNPJs fictícios de dígitos válidos; 6 marcas; 12 categorias com imagem; 150 produtos com GTIN-13 de circulação restrita (prefixo `2`, nunca de produto real) e 20 serviços; saldo inicial nos 3 depósitos; nos últimos 90 dias (segunda a sábado): 15 pedidos de compra recebidos e confirmados, 200 vendas nas duas lojas (dinheiro, PIX, cartões, crediário; alguns orçamentos e devoluções), um caixa aberto e fechado por loja e dia, 40 OS em vários status, e as contas mensais (aluguel, energia, internet, folha, DAS) com os títulos vencidos pagos (a última conta de energia e parte do crediário ficam em aberto). Cada operação acontece "agora" pela API e depois tem as datas levadas ao seu momento do passado (por SQL, só nas linhas da empresa demo). Leva cerca de 1 a 2 minutos.

## 5. Prompts sugeridos (um por fase)

Use sempre o prefixo:

> Você está implementando o ERP descrito em `docs/` (leia `README.md` e os arquivos citados). Siga estritamente as convenções. Ao terminar, rode lint e testes, atualize `docs/DECISIONS.md` com qualquer decisão não especificada e liste o que ficou pendente.

| Fase | Prompt |
|------|--------|
| F0 | "Implemente a Fase F0 do `08-roadmap-e-aceite.md` conforme `01-visao-geral.md` e `02-api.md` §1–4, §8.2 e §16. Inclua testes dos validadores com CNPJ numérico e alfanumérico e o `go test` no CI." |
| F1 | "Implemente a Fase F1: migrations SQL do `03-modelo-de-dados.md`, o `core.Spec` e multi-tenant com `tenant_id` em toda consulta, histórico com lixeira/restauração/revisões genéricas (`02-api.md` §6–7), o CRUD genérico com filtros e paginação (§8.1), storage (§9) e numeração (§10). Crie um recurso de exemplo (`units`) com um `Spec`, com testes de isolamento entre empresas." |
| F2 | "Implemente a Fase F2 conforme `02-api.md` §5 e §11 e `04-endpoints-e-regras.md` §2–4." |
| F3 | "Mantenha o `admin` conforme o `05-admin-plataforma.md` e as fases P5 e P6 do `10-plataforma-e-cobranca.md`." |
| F4 | "Implemente os cadastros da Fase F4 na API (`04` §5 e §8–10 para formas/condições/contas/plano de contas) e as telas no admin." |
| F5 | "Implemente estoque e compras (`04` §6–7 e §11.2, §11.5) com testes de custo médio e de concorrência no saldo." |
| F6 | "Implemente vendas, caixa e financeiro (`04` §8, §10, §11.1, §11.3, §11.6) com testes de ponta a ponta do PDV com múltiplos pagamentos e do cancelamento com estorno." |
| F7 | "Implemente ordens de serviço (`04` §9 e §11.4) com testes de todas as transições válidas e inválidas." |
| F8 | "Implemente as telas do `frontend` conforme o `06-frontend.md`, começando por layout e auth." |
| F9 | "Em `mobile/` (com as três jornadas, o convite e a biometria, 07 §2.4 a §2.8), configure o EAS (`eas.json` com os perfis da §3) e os arquivos de verificação dos links no web, e confira tudo num aparelho." |
| Testes | Ao fim de F2, F4, F5 e F6: "Implemente os passos do `09-testes-automatizados-api.md` §4 cobertos pelas fases já concluídas (F2: passos 0–2, 10 e 11; F4: passo 3; F5: passos 4 e 8; F6: passos 5–7 e 9) e os testes da §5 aplicáveis. Não altere valores esperados sem justificar." |
| F10 | "Implemente dashboard e relatórios (`04` §12) com JSON, CSV e PDF (`02` §17), começando pelo catálogo `GET /reports`, `price-list`, `stock-position` e `abc-curve`; depois jobs (`02` §12), observabilidade (§13) e o seed de demonstração (`08` §4)." |

## 6. Itens da v1.1 (backlog)

- Importação de XML de NF-e na entrada de compras.
- NFC-e no PDV e o que ficou depois da emissão pela ACBr API (NF-e da venda, NFS-e da OS e da mensalidade, feitas: 11 §9).
- PIX dinâmico com QR Code e conciliação automática; boleto registrado.
- Conciliação bancária (OFX).
- Login com Google (o 2FA por TOTP está feito: 02 §5.6, e no admin da plataforma).
- E-mail e WhatsApp de OS para o cliente (o push do app está feito e desligado até o EAS: 13 §3.4).
- Exportação dos dados do tenant (LGPD) e exclusão definitiva.
- Tabelas de preço, variações de produto (grade), lotes e validade.
