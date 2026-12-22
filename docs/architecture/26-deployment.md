# Operação do backend .NET 11

> **Referência histórica da API anterior.** Desde a [D54](DECISIONS.md), use o [guia do Core](../../core/README.md) e seu [plano de migração](../../core/PLANO-MIGRACAO.md). Os comandos e resultados abaixo pertencem à versão arquivada.

## Homologação da D51

1. Em testes, atualize primeiro a API e depois desktop e mobile. Não há nova migration. Sincronize condições, formas, catálogo e perfil fiscal SP do próprio terminal. Confira série central, série exclusiva de contingência, A1 de teste e permissões de venda offline, leitura das condições, leitura e emissão fiscal.
2. Ative NFC-e automática. Com cliente identificado, registre entrada em dinheiro e saldo em crediário com duas parcelas. Repita com boleto de vencimento único. Confira o [XML esperado](17-fiscal.md#parcelamento-na-nfc-e-sp), o troco, os títulos em aberto e a baixa apenas da entrada.
3. Repita sem rede. Reinicie o caixa, simule perda da resposta ao sincronizar e confira a mesma chave, XML, numeração e uma só venda, sem duplicar estoque ou títulos. Se a condição divergir, preserve a fila e revise o conflito. Não refaça a venda.
4. Sem perfil fiscal, verifique que a opção fica indisponível. Testes locais com simuladores não comprovam autorização. Antes de uso real, validar em equipamento físico e homologação dedicada da SEFAZ SP.

## Homologação da D50

1. Use o aplicativo em aparelho de testes, API da D48 ou posterior, dados simulados, permissões de leitura das condições e venda offline. Sincronize a base, desative a emissão automática e desconecte o aparelho. A D50 não exige nova migration.
2. Em uma venda de R$ 96,04 com cliente, use R$ 16,06 de entrada Pix simulada e R$ 79,98 no crediário. Aplique 25% em 15 dias e 75% em 45 dias. Compare os vencimentos com a data de São Paulo. Confira R$ 20,00 e R$ 59,98 na tela e no comprovante provisório.
3. Repita a preparação mudando a conexão antes de salvar. Exija nova conferência. Em outra tentativa online, interrompa a resposta após a gravação. Use **Repetir venda** e confira que não há lançamento local paralelo.
4. Reinicie o aplicativo e sincronize. Compare as filas antes e depois e confirme uma venda e uma saída de estoque por pedido, sem cobrança externa. Simule divergência de percentuais em outro pedido e verifique o aviso de revisão. Preserve o conteúdo original. Os [testes SQLite](../../mobile/src/sync/sale.test.ts) e de [sincronização](../../mobile/src/sync/engine.test.ts) cobrem as proteções locais.

## Homologação da D49

1. Valide primeiro a API da D48. A D49 não exige nova migration. Em uma instalação desktop de testes sem NFC-e automática, sincronize cliente, estoque, forma de pagamento e condição de 25% em 15 dias e 75% em 45 dias. Use meios simulados. Consulte as [instruções do PDV](../12-desktop.md#condição-de-pagamento-no-pdv).
2. Desconecte o PDV. Em uma venda de R$ 18,90, registre entrada de R$ 8,88 e crediário de R$ 10,02. Selecione a condição e confira R$ 2,51 e R$ 7,51 no resumo e no comprovante provisório. Feche e reabra o aplicativo. Reconecte e simule perda de resposta. Confira uma venda, uma entrada e duas parcelas abertas com as datas originais.
3. Em outro pedido, altere os percentuais no servidor antes de sincronizar. Confira o conflito, o aviso de revisão e a preservação da fila. Não descarte o registro. Valide separadamente o bloqueio de aplicação dessa condição quando houver NFC-e automática.
4. Rode `dotnet test desktop/Decisao.Desktop.slnx -c Release` na raiz. Confira os [testes de venda](../../desktop/tests/Decisao.Desktop.Tests/SaleTests.cs) e de [reenvio](../../desktop/tests/Decisao.Desktop.Tests/SyncTests.cs). O merge executa verificações, sem gerar uma versão instalável.

## Homologação da D48

1. Valide a D47 e a API da nova revisão antes de liberar os clientes. A D48 preserva os percentuais no campo de cronograma existente, sem migration adicional. Use dados fictícios e uma conta de teste sem integração bancária.
2. Faça uma venda de R$ 100,00 com cliente, entrada Pix simulada de R$ 20,02 e saldo em crediário com limite de duas ou mais parcelas. Aplique a condição de 25% em 15 dias e 75% em 45 dias. Confira entrada única e saldo de R$ 79,98 no financeiro. Compare vencimentos e valores de R$ 20,00 e R$ 59,98 com o impresso.
3. Repita no aplicativo conectado sem NFC-e automática. Simule perda da resposta e repita pela mesma tela. Confira um único pedido, uma saída de estoque, a entrada e duas parcelas abertas. Confira o PDF não fiscal. Com emissão automática, a condição fica indisponível. Sem conexão, siga a D50. Não altere nem descarte as filas existentes.
4. Tente enviar o cronograma do total depois de incluir entrada. Exija `409 payment_schedule_changed` e nenhuma movimentação. Confira também a rejeição de duas linhas a prazo quando uma usa a condição. Veja os [testes integrados](../../archive/backend-ef/tests/Decisao.Tests/client-contracts.mjs).

## Implantação da D47

1. Verifique backup e restauração. Suba o Compose da revisão e confira a saída 0 de `migrate` e a saúde da API antes de usar as novas funções. A [migration Code First](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221161513_SettlementMethodAndSaleSchedule.cs) adiciona o cronograma opcional em `sales.sale` e o identificador e nome opcionais em `finance.cash_entry`. O índice e a chave estrangeira restritiva usam tenant, empresa e forma de pagamento. Mantêm-se as políticas das tabelas. Em reversão, preserve as colunas e suspenda o uso das funções novas.
2. Em homologação, use uma venda fictícia de R$ 100,00 com cliente e uma condição de 25% em 15 dias e 75% em 45 dias. Confira a proposta no orçamento. Selecione crediário com limite de pelo menos duas parcelas, marque a condição e conclua. Confira R$ 25,00 e R$ 75,00 com vencimentos contados da emissão, no financeiro e nas impressões A4 e térmica. Repita sem marcar e confirme que a proposta não aparece como aplicada.
3. Valide baixa individual e lote com forma vinculada à conta de teste. Troque a conta e confira que a seleção foi limpa. Repita uma baixa com a mesma chave, renomeie a forma e estorne o movimento. Confira o nome original no extrato e a ausência de débitos ou créditos duplicados. Use apenas dados simulados, sem cobrança real.

## Implantação da D46

1. Faça o backup e verifique a restauração conforme este guia. Use o Compose da revisão com a [migration SaleConditions](../../archive/backend-ef/src/Decisao.Infrastructure/Migrations/20261221154118_SaleConditions.cs). Aguarde a saída 0 de `migrate` e a saúde da API antes do uso das novas telas. A API anterior pode ignorar as condições comerciais e o filtro de situação.
2. Em homologação, abra um pedido anterior à migration. Confira os campos vazios, salve uma condição ativa e uma previsão de entrega e releia o pedido. Teste a remoção dos dois campos, a rejeição de uma data anterior à emissão e a ausência de cobrança ao salvar um rascunho.
3. Na web, use parcelas fictícias abertas e parciais em páginas diferentes. Confira o bloqueio de outra loja, a conta e o total. Faça o [teste de concorrência e repetição](#homologação-de-reedição-e-estorno) para recebimentos e pagamentos. Confira o extrato sem movimentar contas reais.
4. Se precisar voltar à versão anterior, suspenda a edição dos campos novos e preserve as colunas e os dados. Não execute o método de remoção da migration sobre pedidos com condições salvas.

## Homologação de reedição e estorno

1. Valide a API da D45 antes de liberar os clientes. Use uma loja de teste e um pedido com embalagem, lote, desconto fixo e comissão. Edite as observações, salve e reabra. Compare depósito, data, SKU, embalagem, lote, validade, desconto, comissão e total. Adicione o produto genérico e confirme que a linha original ficou intacta.
2. Verifique que a conta de outra loja não aparece na baixa individual. Na API envie duas parcelas em lote com saldo desatualizado na segunda. Confira que nenhuma foi baixada. Atualize os saldos, use uma nova chave para confirmar e repita o pedido idêntico. Confira uma saída ou entrada por parcela.
3. Estorne uma das baixas, recarregue o extrato e confira a reabertura da parcela e a ausência de outra ação de estorno no original. Compare saldo acumulado e final incluindo a abertura da conta. Consulte os [testes financeiros](../../archive/backend-ef/tests/Decisao.Tests/FinanceTests.cs) e o [fluxo integrado](../../archive/backend-ef/tests/Decisao.Tests/client-contracts.mjs).

## Homologação de baixas

1. Valide primeiro a API da revisão D44 ou posterior. Em ambiente isolado, crie uma conta com abertura anterior à data de teste e uma parcela de R$ 1.000,00 em período aberto.
2. Abra a parcela em duas sessões. Na primeira registre R$ 400,00 com data de ontem. Simule a perda da resposta e use **Repetir baixa**. Confira no extrato uma única entrada com a data de ontem e saldo da parcela de R$ 600,00.
3. Na segunda sessão tente baixar R$ 400,00 com o saldo original. Exija conflito e extrato inalterado. Reabra a parcela e confira o saldo. Repita com uma conta a pagar e verifique o sinal de saída. Não emita ordens bancárias reais.

Os [testes de API](../../archive/backend-ef/tests/Decisao.Tests/FinanceTests.cs) e de [repetição na web](../../frontend/src/pages/finance/settle-dialog.test.tsx) cobrem a concorrência e o reenvio.

## Homologação de devoluções

1. Antes de liberar o uso da tela, valide a API da mesma revisão em homologação. Versões anteriores podem ignorar os valores esperados e o filtro de turno. Verifique que um `cashSessionId` inválido resulta em 400 com usuário autorizado.
2. Use dados fictícios e pagamentos simulados. Abra um caixa com R$ 50,00, registre uma venda mobile paga por Pix de R$ 14,90 em outra conta e consulte-a na web. Confira saldo, estoque e permissões antes da devolução.
3. Devolva o item em dinheiro. Simule a perda da resposta e repita pela mesma tela. Verifique um comprovante, uma saída, uma reposição para item de estoque e saldo esperado de R$ 35,10. Não efetue pagamento real. Consulte outro turno da mesma conta e confira que a saída não aparece.
4. Em outra venda, faça uma devolução parcial em paralelo e tente confirmar a proposta antiga. Exija rejeição sem nova saída. Registre revisão, resultado e divergências sem dados pessoais. Bloqueie a liberação em caso de divergência.

O [teste integrado](../../archive/backend-ef/tests/Decisao.Tests/client-contracts.mjs) cobre o caminho mobile → web → caixa. A conferência física e a homologação fiscal permanecem separadas.

[Decisões D37 e D38](DECISIONS.md) · [Pendências e critérios de corte](27-remaining-plan.md)

O [Compose](../../archive/backend-ef/docker-compose.prod.yml) atende a um host Linux com Docker Engine 25+ e Compose v2.24+ ou mais recente, PostgreSQL 18 dedicado e proxy HTTPS no próprio host. Não há alta disponibilidade automática. Use um projeto por ambiente. O primeiro início cria um banco vazio. Não importe um dump do Go, do ASP.NET antigo, do Core ou do DFe. Não reutilize volumes ou credenciais desses sistemas.

## Desenvolvimento com os três projetos

Na raiz do checkout, com Docker em modo Linux e Node 24 com npm, execute em PowerShell ou Bash. Não precisa de SDK .NET no host para este caminho.

```sh
npm ci --prefix frontend
npm ci --prefix admin
cd backend
node deploy/init-env.mjs local
docker compose --env-file .env.local -f docker-compose.prod.yml -f docker-compose.local.yml build api
docker compose --env-file .env.local -f docker-compose.prod.yml -f docker-compose.local.yml up -d --no-build --wait --wait-timeout 150
node deploy/clients.mjs
```

Gere o arquivo só na primeira vez. Nas próximas inicializações repita o build se mudou o backend. O [overlay](../../archive/backend-ef/docker-compose.local.yml) usa a imagem local e mantém as restrições de produção. O lançador inicia os dois Vite em localhost com portas fixas, `VITE_API_URL=/api/v1`, `VITE_PLATFORM_NEXT=true` e proxy para a API. Se mudar API_PORT no arquivo, exporte o mesmo API_PORT no terminal do lançador. Não carregue o arquivo inteiro no shell do Vite.

- ERP em http://localhost:5174. Use o cadastro da empresa com dados fictícios.
- Admin em http://localhost:5173. Provisione a conta de plataforma conforme abaixo. A conta de proprietário da empresa é distinta.
- API em http://127.0.0.1:8080/v1 e prontidão em http://127.0.0.1:8080/health/ready. O banco não publica porta.
- Para apenas conferir páginas e proxies use `node deploy/clients.mjs --check` com os dois Vite parados. Para encerrar use Ctrl+C e o comando abaixo em backend. Os volumes persistem.

```sh
docker compose --env-file .env.local -f docker-compose.prod.yml -f docker-compose.local.yml down
```

## Homologação de cadastro, convite e MFA

Use ambiente isolado, dados sintéticos e caixas de correio de teste. O [teste integrado](../../archive/backend-ef/tests/Decisao.Tests/client-contracts.mjs) registra outra empresa pela web e aceita o convite pelo mobile contra uma API local. A entrega da fila de e-mail é simulada. Para testar a entrega de verdade, configure o perfil mail com SMTP dedicado de homologação. Antes de trocar de versão, preserve o volume auth_keys, atualize a API e confira a prontidão. Peça aos operadores com desafios em curso que reiniciem o aceite pelo link mais recente. Nunca registre senha, QR, chave, link de convite, desafio, token ou código de recuperação nas evidências.

1. Cadastre duas empresas com proprietários distintos. Preencha manualmente CNPJ, razão social, endereço e CEP. Confira a loja inicial e os acessos do proprietário. Não use o preenchimento automático como critério de aceite.
2. Habilite o segundo fator do segundo proprietário em sua conta do ERP. Confirme o código do aplicativo em até dez minutos e guarde os códigos de recuperação. Em uma segunda sessão, confira a entrada com um desses códigos e a rejeição da reutilização.
3. Pelo primeiro proprietário, convide o segundo para a primeira empresa com uma loja autorizada. Verifique a entrega do e-mail e abra o link. Pare ao chegar ao desafio. Atualize o painel de usuários da primeira empresa e confira o estado pendente. A empresa ainda não deve aparecer nas escolhas da segunda conta.
4. Teste um código errado e confira que o acesso continua pendente. Reenvie o convite. O desafio antigo deve falhar. Repita com revogação. Por fim, crie um convite válido e conclua o segundo fator. Confira um único vínculo, o perfil e as lojas esperadas. Se perder a resposta após confirmar, entre novamente e confira as empresas antes de reenviar.
5. Gere novos códigos pelo aplicativo autenticador. Confirme que as demais sessões foram encerradas e que o lote anterior perdeu validade. Registre SHA, plataforma, estados, horários e resultado sem dados privados.

O histórico de vínculos já efetivados antes da D42 permanece intacto. Na preparação do corte, confira os vínculos ativos com os responsáveis por cada empresa. Se houver divergência, use a administração de usuários para revisar o acesso.

## Atualização dos clientes de loja

Para o corte da [D41](06-identity.md#lojas-da-sessão), disponibilize primeiro a API que devolve stores na sessão. Confira o retorno de cadastro, entrada, renovação e troca de empresa com dados sintéticos antes de apontar os clientes para esse servidor. Não copie tokens para chamados, capturas ou logs.

1. Antes de atualizar um dispositivo, inventarie suas filas e preserve o banco local. Sincronize com o operador e a empresa originais quando possível. Não reinstale apagando os dados.
2. Faça a primeira entrada com conexão, em cada aparelho e empresa. Atualize todas as abas do ERP. A escolha antiga de loja era compartilhada pela empresa e deixa de ser usada. Se aparecerem várias lojas, escolha novamente. O desktop recarrega a lista vinculada ao usuário. Sem lojas, confira o vínculo na administração e renove a sessão antes de operar.
3. Confira as lojas visíveis e a loja escolhida, inclusive ao trocar de usuário na mesma empresa. Só depois ensaie a retomada offline. Não interprete a falta de uma loja como motivo para apagar a fila. Compare IDs das operações, quantidades e saldos antes de liberar a operação.

## Ensaio de recuperação isolada

Para repetir o [teste T14 da CI](../../archive/backend-ef/deploy/recovery.mjs) na raiz do checkout, use Docker local com contêineres Linux e Node 24. Reserve as portas 18741, 18742, 5173 e 5174 e pare os Vite locais. Use um terminal sem credenciais de produção. O build atualiza a tag de desenvolvimento decisao-backend:local.

```sh
npm ci --prefix frontend
npm ci --prefix admin
cd backend
docker build -t decisao-backend:local .
node deploy/recovery.mjs
```

O script usa .env.example e gera os próprios segredos em memória. Ele cria projetos aleatórios war-verify e war-recovery, cada um com banco, rede e volumes próprios. Na origem, aplica as migrations duas vezes, provisiona um administrador sintético, inicia o MFA, cadastra uma empresa e testa os proxies. Não ativa SMTP, pagamentos externos ou emissão fiscal.

Depois de parar o faturamento e concluir as requisições de teste, copia os arquivos dos três volumes de chaves e desliga a API. Gera o dump e desliga o banco. O destino recebe senhas novas para os papéis, a chave de assinatura original, o dump com as permissões e os arquivos de proteção. O teste compara os arquivos e as contagens de empresas, revisões e e-mails pendentes, verifica privilégios administrativos e a execução exclusiva de saas.monthly_due() pelo faturamento. Exige que o token anterior funcione e que o destino conclua o desafio MFA iniciado na origem em até cinco minutos.

A saída final registra segundos desde a parada da origem até a validação da API restaurada. Em 21/12/2026, o teste local com uma empresa levou 15 segundos nessa etapa. O cronômetro exclui preparação e backup. O teste não mede o RPO, não simula perda de host nem valida entrega SMTP, anexos externos ou credenciais fiscais reais. Para esses aceites siga [continuidade](21-infrastructure.md).

Em falha, não publique a imagem. Confira portas, memória do Docker, sincronização dos relógios e a etapa informada. O script exclui somente seus dois projetos descartáveis e volumes ao finalizar. Após interrupção forçada, identifique projetos órfãos com `docker compose ls -a`, confira os rótulos e os nomes aleatórios antes de qualquer limpeza. Nunca reaproveite este teste para restaurar um dump real.

## Preparar uma versão no servidor

1. Selecione um SHA aprovado da main. Em Actions → backend → Run workflow, escolha main e marque publish. Espere verify, compose e publish. A [rotina](../../archive/workflows/backend-ef.yml) publica `ghcr.io/elieserme/war-backend:<SHA completo>` para linux/amd64 e linux/arm64. Não atualiza o servidor. Prefira fixar o digest do índice publicado. Para pacote privado faça `docker login ghcr.io` com uma conta de leitura de pacotes. Não grave tokens no repositório.
2. Por SSH, use uma conta restrita com acesso ao Docker. Reserve disco para banco, WAL, volumes de chaves e logs. Libere apenas HTTPS, HTTP se necessário para certificados e SSH administrativo restrito. Configure DNS e certificado do novo host de API antes de direcionar clientes. Copie o diretório backend da mesma revisão, incluindo arquivos ocultos versionados, ou faça checkout limpo do SHA. Entre em backend. Mantenha esse diretório e o nome do projeto estáveis.
3. Gere o ambiente uma vez. Pode gerar em uma estação com Node 24 e transferir por canal seguro para o servidor sem Node. O [gerador](../../archive/backend-ef/deploy/init-env.mjs) recusa sobrescrita. Edite em local privado e proteja uma cópia fora do host.

```bash
umask 077
node deploy/init-env.mjs prod
chmod 600 .env.prod
vi .env.prod
```

### Configuração do [modelo](../../archive/backend-ef/.env.example)

| Variável | Preenchimento |
|---|---|
| COMPOSE_PROJECT_NAME | Identidade dos volumes e rede. O gerador usa decisao-erp-prod em produção. |
| API_IMAGE | Imagem com SHA ou digest da versão. Para build no próprio host use `docker build -t decisao-backend:SEU_SHA .` em backend, configure essa tag e omita o pull da API. |
| API_PORT | Porta no loopback do servidor, padrão 8080. |
| POSTGRES_PASSWORD | Gerada para inicializar o cluster e usada pelo migrador. Preserve os 64 caracteres hexadecimais. |
| DECISAO_API_PASSWORD, DECISAO_BILLING_PASSWORD, DECISAO_MAIL_PASSWORD | Três senhas hexadecimais distintas de 64 caracteres, geradas inclusive para perfis inativos. |
| AUTH_SIGNING_KEY | Chave aleatória em base64 para assinatura. Manter entre reinícios. |
| BILLING_ACTOR_ID | UUID de auditoria gerado por ambiente. Manter estável. |
| WEB_ORIGIN, ADMIN_ORIGIN | Origens públicas HTTPS exatas, por exemplo `https://erp.example.org` e `https://admin.example.org`, sem caminho ou barra final. WEB_ORIGIN também compõe os links dos e-mails. |
| TRUSTED_PROXY_IP | IP de origem do único proxy visto pelo contêiner. Deixar vazio até confirmar. |
| SMTP_HOST, SMTP_PORT, SMTP_FROM, SMTP_USER, SMTP_PASSWORD | Exigidos para ativar mail. STARTTLS, normalmente 587, remetente autorizado. Use aspas simples para valores literais com $ ou #. |

Não exporte variáveis antigas que sobrescrevam o arquivo do Compose. Use somente `config --quiet` em logs. O acesso ao daemon Docker permite ler variáveis privadas. Trocar uma senha no arquivo não altera papéis existentes. Para rotação, pause serviços, altere a senha no PostgreSQL por sessão segura, atualize o cofre e o arquivo, repita migrate e recrie os serviços.

### Subir e verificar

Em Bash, a partir de backend, defina a função novamente a cada sessão.

```bash
dc() { docker compose --env-file .env.prod -f docker-compose.prod.yml "$@"; }
dc config --quiet
dc pull db api
dc up -d --wait --wait-timeout 150
dc ps -a
dc logs --tail 30 migrate
curl -fsS http://127.0.0.1:8080/health/ready
```

Pare ao primeiro erro. Espere db e api saudáveis, migrate encerrado com código 0 e HTTP 200. O [migrador](../../archive/backend-ef/src/Decisao.Api/Deployment/DatabaseSetup.cs) aplica EF Code First e [permissões](../../archive/backend-ef/src/Decisao.Api/Deployment/roles.sql) antes da API e valida os três logins. O usuário postgres fica restrito ao banco e à tarefa de migração. Se houver falha, examine o log local, confira o banco, espaço e segredos, corrija e repita a subida. Não apague volumes. A API funciona sem os perfis opcionais.

### Proxy e clientes publicados

No bloco server HTTPS do Nginx, com certificado e domínio válidos, preserve o caminho e substitua os cabeçalhos recebidos. Exemplo para acesso direto ao Nginx, sem outro proxy à frente.

```nginx
location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-For $remote_addr;
}
```

Confira o gateway com `docker network inspect decisao-erp-prod_default --format '{{(index .IPAM.Config 0).Gateway}}'`. Confirme o endereço efetivo de origem do proxy antes de definir TRUSTED_PROXY_IP. Não confie na sub-rede inteira. Revalide após recriação da rede. Repita `dc up -d --wait`, valide `nginx -t`, recarregue o Nginx e confira /health/ready por HTTPS e a identificação do IP para limites de acesso. Revise limites de upload e timeouts com anexos sintéticos.

Somente na janela de corte aprovada configure no GitHub o secret compartilhado VITE_API_URL com a URL pública **incluindo /v1**, por exemplo `https://api.example.org/v1`, e a variável VITE_PLATFORM_NEXT com `true`. São configurações públicas incorporadas no build. Republique frontend e admin pelos respectivos workflows e valide cadastro, acesso, troca de empresa e MFA em navegador. Nunca coloque credenciais em VITE_*. O merge por si só mantém o modo de admin configurado.

### Primeira conta de plataforma

No Bash com dc definido, use os comandos abaixo. Para desenvolvimento substitua a função por `dc() { docker compose --env-file .env.local -f docker-compose.prod.yml -f docker-compose.local.yml "$@"; }` em Bash ou `function dc { docker compose --env-file .env.local -f docker-compose.prod.yml -f docker-compose.local.yml @args }` no PowerShell.

```bash
read -r -p 'Nome completo ' PLATFORM_ADMIN_NAME
read -r -p 'E-mail ' PLATFORM_ADMIN_EMAIL
read -rs -p 'Senha forte e única ' PLATFORM_ADMIN_PASSWORD
export PLATFORM_ADMIN_NAME PLATFORM_ADMIN_EMAIL PLATFORM_ADMIN_PASSWORD
dc run --rm --no-deps -e PLATFORM_ADMIN_NAME -e PLATFORM_ADMIN_EMAIL -e PLATFORM_ADMIN_PASSWORD api platform-admin-create
unset PLATFORM_ADMIN_NAME PLATFORM_ADMIN_EMAIL PLATFORM_ADMIN_PASSWORD
```

Em PowerShell 7, após definir a função local acima, use

```powershell
$env:PLATFORM_ADMIN_NAME = Read-Host 'Nome completo'
$env:PLATFORM_ADMIN_EMAIL = Read-Host 'E-mail'
$env:PLATFORM_ADMIN_PASSWORD = Read-Host 'Senha forte e única' -MaskInput
try {
  dc run --rm --no-deps -e PLATFORM_ADMIN_NAME -e PLATFORM_ADMIN_EMAIL -e PLATFORM_ADMIN_PASSWORD api platform-admin-create
} finally {
  Remove-Item Env:PLATFORM_ADMIN_NAME, Env:PLATFORM_ADMIN_EMAIL, Env:PLATFORM_ADMIN_PASSWORD
}
```

Entre no admin, configure o aplicativo autenticador, valide o código e guarde os códigos de recuperação no cofre. Não registre a senha, QR ou códigos em logs.

### Perfis e manutenção

- Sem mail, mensagens ficam pendentes. Antes de ativar confira a fila e os destinatários. Homologue em ambiente isolado com servidor de testes. Com SMTP validado use `dc --profile mail up -d --wait` e confira entrega de convite e redefinição.
- Após aceite financeiro use `dc --profile billing up -d --wait` para a emissão periódica de faturas mensais locais. Isso não habilita cobrança externa. Para os dois serviços inclua ambos os argumentos --profile em todas as atualizações. Confira `dc logs --tail 30 billing mail` localmente e monitore fila, falhas e ciclos. O estado running de worker não comprova entrega. Não habilite integrações fiscais ou de pagamento reais com configurações de sandbox.
- Antes de atualizar, bloqueie gravações no proxy, pause filas, preserve o SHA e execute `dc --profile mail --profile billing stop mail billing api`. Faça cópia consistente do banco com `dc exec -T db pg_dump -U postgres -Fc decisao > /backup/decisao.dump` em diretório protegido fora do checkout (use caminho absoluto no redirecionamento). Verifique com `dc exec -T db pg_restore -l < /backup/decisao.dump`. Guarde juntos, cifrados fora do host, o dump, .env.prod, volumes auth_keys, mail_keys e fiscal_keys, anexos e a revisão. As chaves de proteção persistidas exigem proteção do disco. Agende backups e arquivamento de WAL conforme [continuidade](21-infrastructure.md).
- Ensaie a restauração em projeto isolado, com nome e porta próprios, sem saída externa. Suba só db. Em um cluster novo abra `dc exec db psql -U postgres -d decisao`. Para cada nome decisao_api, decisao_billing e decisao_mail, execute `CREATE ROLE decisao_api LOGIN NOBYPASSRLS;` e `\password decisao_api` substituindo o nome e informando a senha correspondente do cofre. Saia com `\q`. Preserve as permissões e revogações do dump, inclusive as de funções privilegiadas. Execute `dc exec -T db pg_restore -U postgres -d decisao --exit-on-error < /backup/decisao.dump` em banco vazio. Restaure chaves com permissões originais, suba a versão correspondente para verificar os privilégios, confira saldos, filas, MFA e documentos. Meça perda de dados e tempo de retorno.
- Atualize Compose e API_IMAGE juntos. Repita pull, subida com os perfis aprovados e verificações. Só reabra tráfego após conciliar. Se o esquema for compatível, volte à imagem anterior. Caso contrário restaure em ambiente isolado e reconcilie escritas posteriores antes da troca. Nunca execute down com remoção de volumes em produção. Não redirecione novas escritas para o legado.
