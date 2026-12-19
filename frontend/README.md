# decisao.net ERP — frontend

A aplicação web do ERP: React 19, Vite 7, Tailwind 4 e [shadcn/ui](https://ui.shadcn.com) (estilo
new-york, tema neutral). O layout é o do exemplo
[dashboard](https://ui.shadcn.com/examples/dashboard): sidebar `inset`, cabeçalho com o caminho da
página e a loja. Especificação em [`../docs/06-frontend.md`](../docs/06-frontend.md).

Os componentes de `src/components/ui` são os do registro do shadcn (`npx shadcn@latest add <nome>`);
as mudanças locais são as variantes de status do `Badge` e do `Alert`.

## Rodar

Com a API em `http://localhost:8080` (`../api`, ver o README de lá) e uma empresa de demonstração
(`go run ./cmd/decisao seed-demo --password demo1234`):

```sh
npm ci
npm run dev          # http://localhost:5174; /api/* vai para a API pelo proxy do Vite
```

`API_TARGET` aponta o proxy para outra API. Em produção, `VITE_API_URL` é a URL da API
(padrão `/api/v1`, no mesmo domínio).

| Variável | Uso |
|----------|-----|
| `VITE_APP_NAME`, `VITE_APP_VERSION` | nome no título; versão do app |
| `VITE_API_URL` | URL da API (padrão `/api/v1`) |

## Testes

```sh
npm test                    # Vitest
npm run typecheck
npx playwright install chromium
E2E_EMAIL=dono@... E2E_PASSWORD=demo1234 npx playwright test
```

## Central Fiscal em homologação

Defina `VITE_FISCAL_NEXT=true` e aponte `VITE_API_URL` para a base versionada da API C# antes de iniciar o Vite ou gerar o build. Sem a opção, a rota `/fiscal/documents` continua usando a página anterior. A URL da API é compartilhada por toda a aplicação.

Selecione uma loja com permissão `fiscal.read`. A lista local traz até 100 simulações. Selecione uma para consultar o envio em homologação. A prévia para impressão usa o XML autorizado de NFC-e SP e serve para testes. O XML baixado é o documento assinado, sem o protocolo anexado. A validade do A1 gera aviso nos últimos 30 dias. Dispositivos pertencem ao usuário conectado.

Com `fiscal.manage`, é possível solicitar reconsulta elegível ou inutilização individual de reserva central. O cancelamento exige também `sales.cancel` e confirmação de que a mercadoria não saiu. Não estorna a venda. Acompanhe o resultado assíncrono antes de repetir uma operação. Use apenas ambientes de teste com o envio externo controlado.

### Configuração do estabelecimento

Com a mesma opção ativa, abra `/settings/fiscal` e selecione a loja. A consulta exige `fiscal.read` e as alterações exigem `fiscal.manage`. Confira o CNPJ antes de salvar pela primeira vez. A API fixa esse vínculo. Em caso de conflito de revisão, recarregue os dados e confira as mudanças antes de editar novamente.

O envio do A1 usa multipart com arquivo PFX/P12 e senha, limitado a 1 MiB no total. Use HTTPS e o serviço fiscal com proteção de chaves configurada. A tela limpa os campos ao enviar.

Crie séries de 1 a 889 por modelo em homologação. Para reservar uma série exclusiva de NFC-e, selecione um terminal ativo da sua conta. O perfil offline exige emitente de SP com inscrição estadual e A1 válido. A vinculação da série não instala o certificado nem configura o aplicativo no dispositivo. Guarde o ID da série exibido para a configuração do cliente.

### Tributação em homologação

Em `/settings/fiscal`, selecione uma loja com emitente salvo e abra Tributação. A consulta exige `fiscal.read`. Para localizar o item de referência, a tela usa `products.read` e exibe até 50 resultados por busca e até 1.000 variações ativas.

- **Regras** mostra as versões publicadas no estabelecimento. Confira o cenário completo ao expandir cada versão.
- **Nova versão** exige `fiscal.manage`. O produto fornece a classificação. A regra alcança todos os itens que coincidirem com o cenário, inclusive regime, origem, destino e destinatário. O fim da vigência é exclusivo. A API rejeita sobreposição com um período fechado. Uma nova versão substitui a anterior a partir do início informado.
- **Simular** envia a competência, o item, a variação e os valores para a API C#. A prévia não grava dados. **Calcular e arquivar** exige `fiscal.issue` e faz um novo cálculo com os dados disponíveis naquele momento. Compare o resultado se o cadastro ou as regras mudaram desde a prévia. Nenhuma das operações emite documento fiscal.
- **Histórico** recupera um cálculo pelo UUID exibido após a gravação. Guarde esse ID. A consulta usa o registro arquivado, incluindo descrição, valores, versão da regra e componentes. A API atual não lista os cálculos.

### Conferência tributária da venda

Com `VITE_FISCAL_NEXT=true`, abra o detalhe de uma venda e escolha **Conferência tributária**. A consulta exige `sales.read`, `fiscal.read` e acesso à loja. Sem `sales.view_all`, o vendedor consulta apenas as próprias vendas.

Para vendas concluídas sem devolução, informe categoria, UF e destinatário. Serviços exigem o código IBGE do município. Em vendas mistas, confira cada categoria separadamente. A prévia usa a data da venda e os cadastros disponíveis na consulta. Expanda os itens para revisar os cálculos ou as pendências. Não há reserva de número nem gravação do cálculo.

Em **Documentos da venda**, selecione um documento para consultar os valores arquivados sem recalcular. Eles podem divergir da prévia se os cadastros ou as regras mudaram.

### NFC-e de homologação pela venda

Em uma venda de balcão concluída no dia, sem frete nem despesas adicionais, confira **Mercadorias** para **Consumidor** na UF do emitente. A preparação exige `fiscal.issue`, todos os itens calculados, série central 65, inscrição estadual e A1 vigente. Use dados de teste. O formulário atende dinheiro, Pix estático e cartões em máquina independente. Confirme o tipo de pagamento eletrônico antes de reservar.

1. Escolha **Preparar NFC-e de homologação**, selecione a série e informe o endereço do emitente. **Reservar número e criar NFC-e** grava o documento e recalcula a tributação. Se perder a resposta, repita sem editar o formulário ou consulte o histórico antes de iniciar outra operação.
2. Confira os itens arquivados e escolha **Assinar XML com A1**. O estado local de XML validado ainda não indica autorização.
3. **Enviar à SEFAZ em homologação** solicita o processamento pelo Worker. O painel consulta a situação a cada cinco segundos enquanto o envio ou a consulta pela chave estiverem pendentes. Confira o protocolo após autorização. Em caso de falha de comunicação use **Atualizar situação** antes de repetir qualquer ação.

Para retomar, abra o documento em **Documentos da venda**. O envio depende da configuração do Worker e do ambiente de homologação. Este fluxo não atende Pix dinâmico, cartões integrados ou NFS-e.

### Impressão, XML e cancelamento na venda

Na **Conferência tributária**, selecione a NFC-e em **Documentos da venda**. Após a assinatura, **Baixar XML assinado** obtém o arquivo original, sem o protocolo anexado. O download continua disponível após o cancelamento.

Para uma NFC-e autorizada em SP, sem solicitação de cancelamento, **Visualizar DANFE** abre a prévia de homologação com os itens arquivados, QR Code e protocolo. Confira os dados e escolha **Imprimir**. A prévia é de teste e não tem valor fiscal.

**Cancelar NFC-e** exige venda concluída, permissões `fiscal.manage` e `sales.cancel`, confirmação de que a mercadoria não saiu e justificativa de 15 a 255 caracteres. A API verifica o prazo de 30 minutos desde a autorização e bloqueia vendas com devolução. O pedido é assíncrono. Acompanhe a situação até aparecer a confirmação com o protocolo de cancelamento. Em caso de rejeição ou revisão, consulte a Central Fiscal. Cancelar a NFC-e não estorna a venda.

### NF-e modelo 55 pela venda em homologação

Na venda de balcão concluída no dia, abra **Conferência tributária**. Use uma venda de mercadorias com CPF ou CNPJ registrado, sem devolução, vínculo com OS ou origem offline. Informe a UF e o perfil do destinatário. Se os dois modelos estiverem disponíveis, selecione **NF-e · 55**.

1. Escolha **Preparar NF-e de homologação**. Confira o A1 e selecione a série central 55. Preencha os endereços do emitente e do destinatário. A identificação do comprador vem da venda. Para contribuinte, informe a IE. Para contribuinte ou isento, indique se é consumidor final.
2. Informe a modalidade do frete. A opção sem transporte só aparece para operação interna sem frete cobrado. A API usa o frete e as despesas da venda. Para CSOSN 500, informe os valores de ICMS retido de cada item. São aceitos dinheiro, Pix estático e cartão em máquina independente.
3. Reserve o número. Confira os dados arquivados, assine com o A1 e solicite o envio em homologação. Acompanhe a situação do autorizador e o protocolo. O XML assinado fica disponível para download. Para os recursos posteriores à autorização, consulte a seção seguinte.

A API valida os documentos, a compatibilidade dos municípios, os pagamentos e o cenário tributário. A autorização externa depende do Worker e das configurações do ambiente de testes.

### DANFE A4, XML autorizado e eventos da NF-e

Em **Documentos da venda**, selecione a NF-e 55. **XML com protocolo** baixa o arquivo processado com a nota assinada e o protocolo original. **Visualizar DANFE A4** abre a prévia de teste com a chave, código de barras, destinatário, itens e totais. Use **Imprimir A4**. A prévia não tem valor fiscal. O arquivo original continua disponível após cancelamento.

Se a autorização exigir revisão e a consulta adicional estiver disponível, escolha **Consultar pela chave** e informe a justificativa. Essa operação exige `fiscal.manage`. A consulta não retransmite a nota.

Para uma venda autorizada em SP, com o Worker de homologação do modelo 55 ativo, há duas ações adicionais.

- **Emitir CC-e** exige `fiscal.manage`. Informe o texto consolidado e confira se ele inclui as correções anteriores. A aplicação não verifica o mérito fiscal do texto.
- **Cancelar NF-e** exige também `sales.cancel`. Confirme que a mercadoria não saiu. O cancelamento fiscal e o estorno da venda são operações distintas.

Confirme a ação e acompanhe o histórico. Em caso de resposta incerta, o Worker consulta a chave. Se o estado chegar a revisão, confira a situação no autorizador antes de qualquer intervenção. O histórico guarda os pedidos e protocolos. A CC-e não substitui os dados no XML original.

### NFS-e Nacional pela ordem de serviço ou venda

Com `VITE_FISCAL_NEXT=true`, abra uma OS entregue com venda vinculada ou uma venda concluída. Na OS, **Conferência tributária** começa em **Serviços**. Na venda, selecione a categoria. Informe a UF e o código IBGE da prestação e o perfil do destinatário. A consulta exige acesso à venda, `sales.read` e `fiscal.read`.

Revise os itens e escolha **Arquivar serviços para DPS**. Uma OS pode ter peças e mão de obra. Só os serviços entram na DPS, e todos precisam ter o mesmo código nacional de seis dígitos. A assinatura com `fiscal.issue` usa o prestador nacional e o certificado A1 de teste do estabelecimento.

Em **Documentos da venda**, abra o registro de serviço, informe série e número de teste, confira o regime e confirme o cenário sem retenção de ISS. A simulação atende MEI e ME/EPP com tributos federais e municipais apurados pelo Simples Nacional. Escolha **Assinar DPS com A1** e depois **Baixar DPS assinada**. Se houver falha de conexão, consulte o histórico antes de alterar a numeração.

A assinatura gera apenas a DPS local. Com a integração habilitada e permissão de emissão, confira os dados de teste e confirme **Enviar em produção restrita**. O pedido bloqueia estornos e devoluções da venda, inclusive durante a revisão.

Use **Atualizar situação** para acompanhar o processamento. Se a resposta se perder, aguarde as consultas do Worker. Em revisão, um gestor pode justificar uma nova consulta sem retransmitir a DPS. Após a autorização, baixe a NFS-e separadamente da declaração assinada.

Para cancelar uma NFS-e autorizada em produção restrita, abra **Cancelar NFS-e**, escolha o motivo, justifique em 15 a 255 caracteres e confirme. É preciso ter permissão para gerenciar documentos fiscais e cancelar vendas. Se houver perda de resposta, acompanhe a consulta do evento. Em revisão, **Consultar cancelamento** solicita outra consulta sem reenviar o pedido.

Após a confirmação, a tela oferece os arquivos da DPS, da NFS-e e do evento. O cancelamento fiscal remove o bloqueio da NFS-e. Registre o estorno ou a devolução separadamente se necessário.

Em **Substituir NFS-e**, informe nova série e número de DPS disponíveis, a descrição corrigida e a justificativa. Confira a chave e confirme o envio em produção restrita. É permitida uma substituição por documento, sem mudar tomador, valores ou tributos.

A nota anterior continua disponível durante a conferência do vínculo. Se necessário, use **Consultar DPS substituta** ou **Consultar evento de substituição**. Quando a troca for confirmada, baixe a nota vigente, a anterior, as duas declarações e o evento. A substituição mantém o bloqueio de estorno e devolução da venda.

Para uma NFS-e autorizada, use **Baixar DANFSe em PDF**. Após substituição confirmada, **Baixar DANFSe original em PDF** gera a cópia da nota substituída com a chave da nova nota. Em caso de cancelamento ou substituição pendente, atualize a situação antes de baixar. A impressão reflete o último estado local e não tem validade jurídica.

Em produção restrita, com o envio habilitado e permissão de gestão fiscal, abra a NFS-e autorizada e escolha **Enviar XML e PDF por e-mail**. Informe a caixa de teste configurada e confirme os anexos. O histórico mostra as tentativas e o aceite pelo servidor SMTP. Em caso de interrupção, atualize o histórico. Após seis falhas, verifique o servidor antes de usar **Solicitar novo envio**. Um cancelamento posterior não interrompe um pedido já enfileirado.

Na **Central Fiscal**, abra **Monitoramento** para conferir os documentos de venda do estabelecimento. Escolha um modelo e selecione um contador para filtrar a lista. Os totais incluem as demais páginas. A consulta é atualizada a cada minuto ou pelo botão **Atualizar**.

Abra **Detalhes** para consultar a transmissão de NF-e e NFC-e ou acessar os arquivos disponíveis da NFS-e. Gestores fiscais também podem conferir a fila e o histórico de e-mail. O painel mostra o último pedido da chave vigente. O aceite SMTP não garante a entrega. Cancelamentos e e-mails podem aparecer em mais de um contador.

A **Central Fiscal** destaca o A1 ausente, vencido ou com até 30 dias de validade. Com permissão de leitura de vendas, os avisos de rejeição, atraso e tentativas repetidas aparecem acima das abas. Clique no aviso para abrir os documentos afetados. Em **Monitoramento**, os avisos acompanham o modelo selecionado.

A fila é considerada atrasada 15 minutos após o horário previsto. Três tentativas sem conclusão pedem conferência. O aviso não confirma que o Worker parou. Confira o código de resposta e o histórico antes de intervir. O painel se atualiza a cada minuto com a Central aberta e ativa. Com o Worker de alertas habilitado pelo administrador, os avisos por e-mail continuam mesmo com a Central fechada.

Em **Central Fiscal → Notificações**, selecione as caixas autorizadas para o estabelecimento, a prioridade mínima, as categorias e a janela diária de envio. Horários iguais liberam o dia inteiro. Das 22h às 6h, por exemplo, o envio fica permitido durante a noite. Os horários seguem Brasília e o limite diário continua em UTC.

Use **Salvar preferências** para confirmar. Para pausar os avisos, desmarque **Permitir notificações por e-mail** e salve. Se outra pessoa tiver alterado a configuração, **Descartar e recarregar** busca a versão atual e remove as edições locais. A tela exige gestão fiscal e acesso às vendas de todos os vendedores. O envio depende da habilitação do Worker.

### Histórico de alertas fiscais

Na Central Fiscal, a aba **Histórico de alertas** usa as mesmas permissões de Notificações. A consulta por estabelecimento permite filtrar por situação, paginar e comparar versões das preferências. Atualiza a cada minuto enquanto aberta. Os horários seguem Brasília. Para um aviso com tentativas esgotadas, confira se a ocorrência ainda exige atenção e registre uma justificativa antes de confirmar. A fila aceita um único ciclo adicional por aviso original. O aceite pelo SMTP não garante recebimento.

### Simulador tributário

Na Central Fiscal, a aba **Simulador tributário** exige `fiscal.read` e `products.read`. Busque o item ativo por nome, SKU ou código de barras e selecione o resultado. A simulação usa a variação padrão e o preço editável do cadastro. Informe a UF de destino e a competência. Serviços exigem o código municipal de sete dígitos. Use vírgula ou ponto decimal sem agrupamento de milhares.

Com uma data a tela usa `/tax/simulate`. Uma segunda data posterior ativa `/tax/compare` e exibe as duas versões e a diferença por tributo. A comparação varia a vigência das regras sobre o mesmo cadastro atual. Um componente ausente não tem diferença calculada. Consulte a referência e os parâmetros nos detalhes de cada regra. São simulações internas sem gravação, emissão ou validação de legislação.

### Regras tributárias

Em Central Fiscal → Regras tributárias, consulte por classificação, referência ou tributo. A leitura exige fiscal.read. Para criar um cenário ou publicar nova versão também são necessários fiscal.manage e um emitente cadastrado. O regime e a UF vêm do emitente. As versões de um cenário conservam os mesmos critérios de seleção. A edição começa pela última versão, mesmo se futura.

Revise os parâmetros antes de confirmar. A publicação afeta novas simulações e usa a versão esperada para evitar concorrência. O início é inclusivo e o fim exclusivo. Uma versão posterior substitui definitivamente a anterior na data de início. Um intervalo sem cobertura pode impedir simulações. As regras são internas e não comprovam validade legal.

### Histórico de simulações

Em Simulador tributário, use **Calcular e gravar** com uma competência e permissão fiscal.issue. A ação calcula com as regras disponíveis naquele instante. A simulação comum e a comparação de datas continuam sem gravação. Em caso de falha de rede, repita sem editar o formulário para reutilizar o ID.

Em **Histórico de simulações**, filtre por nome ou SKU arquivado, competência e tributo. Expanda a memória para consultar os parâmetros e baixar um cálculo em PDF ou Excel. Selecione dois registros, inclusive de páginas diferentes, para comparar o segundo com o primeiro. Itens e valores podem ser diferentes. A consulta exige fiscal.read e usa o estabelecimento atual.

### Simulação tributária em lote

Na Central Fiscal, selecione **Simulação em lote** com fiscal.read e products.read. Escolha produtos ativos em várias páginas e ajuste quantidades ou marque todo o catálogo para usar uma unidade por produto. São aceitos até 1.000 produtos por consulta. Catálogos maiores exigem dividir a seleção manualmente. Informe duas competências, destino e destinatário. O preço é o de venda atual do cadastro, sem desconto, frete ou despesas.

O total considera apenas os produtos com regra nas duas datas. Confira a lista de pendências, inclusive os itens sem NCM. As exportações PDF e Excel incluem o lote completo, mesmo com o filtro de pendências ativo. Se o resultado mudar, refaça a comparação antes de baixar.

Em **Impacto por tributo**, selecione o nome de um tributo para ver os produtos que formam os totais. Um valor zero indica componente presente na regra. A marcação “Ausente” indica que a regra daquela data não inclui esse tributo. Produtos com pendência ficam fora do resumo. O PDF apresenta os impactos consolidados e a planilha acrescenta o detalhamento por produto e tributo.

### Cobertura tributária do catálogo

Na Central Fiscal, escolha **Cobertura tributária**, informe UF, destinatário e um período de até 366 dias. Para conferir um único dia, use a mesma data nos dois campos. O resumo usa todos os produtos ativos da empresa e as regras da loja atual. Os filtros de classificação, nome, SKU e situação afetam apenas a lista. Cada produto aparece uma vez, com a primeira pendência encontrada. Corrija o cadastro ou a vigência e repita a consulta para verificar se ainda há pendências.

A análise usa o cenário de venda e o perfil atual do emitente. Formato válido e regra cadastrada não garantem validade legal dos códigos, obrigatoriedade do CEST ou autorização da emissão.

### Correção assistida

No diagnóstico de cobertura, **Corrigir classificação** permite revisar e alterar NCM, CEST e origem para todas as lojas da empresa com products.update. **Criar regra** usa o cenário da consulta e a classificação do produto. **Renovar regra** reaproveita os parâmetros da última versão e sugere o primeiro dia sem cobertura. Ambas exigem fiscal.manage e revisão antes da publicação. Confira se os parâmetros atendem a todos os produtos do mesmo cenário na loja.

O filtro de vencimentos considera os 30 dias posteriores à data final consultada. Uma versão futura que já cobre o período evita alertas desnecessários. Se houver lacuna antes de uma versão futura, a tela indica a lacuna e preserva a sequência de versões. Após salvar, a consulta é refeita e o filtro é mantido. O diagnóstico não certifica a adequação dos códigos à legislação.

### Correção de classificações em lote

Em **Central Fiscal → Cobertura tributária**, selecione até 100 produtos com a permissão products.update. A seleção é acumulada entre páginas e filtros. **Selecionar página** inclui somente os resultados exibidos. Use **Limpar seleção** para reiniciar.

Em **Corrigir em lote**, aplique NCM e origem comuns à tabela ou edite os campos por produto. Para o CEST, escolha manter, substituir ou remover. O preenchimento em comum só vale após **Aplicar à tabela**. Revise a tabela antes de confirmar. A revisão final exibe somente os produtos alterados. A gravação afeta todas as lojas da empresa, preserva o histórico fiscal e recalcula a cobertura com os filtros ativos.

Se houver conflito, confira os SKUs indicados, recarregue o diagnóstico e refaça a seleção. Em caso de resposta perdida, consulte a cobertura atual antes de repetir o envio.

### Classificações por Excel

Em Central Fiscal → Cobertura, selecione de 1 a 100 produtos e exporte o modelo em Classificações por Excel. Preencha apenas Novo NCM (8 dígitos), Novo CEST (7 dígitos ou REMOVER) e Nova origem (0 a 8). Preserve o formato texto e deixe em branco para manter o valor atual. Use uma única aba, sem fórmulas, em .xlsx de até 1 MiB.

O POST em `/tax/coverage/excel/export` recebe uma lista de IDs. O POST em `/tax/coverage/excel/preview` recebe o arquivo binário com Content-Length e retorna erros por linha, alterações e quantidade sem alteração. A validação de formato não confirma enquadramento tributário. Corrija os erros antes da revisão. A planilha define a seleção para a confirmação em `/tax/coverage/classifications`, com controle de versão e auditoria. Os três fluxos exigem fiscal.read, products.read e products.update no contexto autorizado.
