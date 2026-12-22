# decisao.net — app mobile

O app Expo (React Native) da decisao.net, para o balcão e o campo: consulta de estoque, venda
rápida e ordens de serviço. A única API ativa é a [Core .NET 11](../core/README.md).
Configure `EXPO_PUBLIC_API_URL` com o endereço acessível pelo dispositivo e o sufixo `/v1`.
Consulte a [execução local](../docs/architecture/26-deployment.md) e o [plano atual](../docs/architecture/27-remaining-plan.md).

Feito a partir do template Soft UI Pro React Native (`../examples/mobile`, somente leitura), cujo
README documenta as propriedades dos componentes (`Block`, `Text`, `Button`, `Input`...).

## Rodar

Node 22 (`.nvmrc`), e então:

```sh
npm install
cp .env.example .env.local    # a API da máquina, pelo IP dela na rede
npm start                      # Expo: um development build (expo-dev-client) ou um simulador
```

## Conferir

```sh
npm run typecheck
npm run lint
npm test
npx expo-doctor
```

## Tipos da API

`src/api/openapi.ts` contém tipos históricos. Não regenere contratos a partir da API arquivada. Para vendas use [pedidos](src/api/sales-order.ts), [pagamentos](src/api/payments.ts) e [cálculo das parcelas](src/api/payment-plan.ts). A CI compara esses arquivos com os da web.

## Parcelamento online e offline

Com NFC-e automática, a condição exige o [perfil SP de homologação](../docs/architecture/26-deployment.md#homologação-da-d51), sincronização, `sales.offline`, `payment_terms.read` e `fiscal.read`. Confira e aplique a condição antes de concluir. Mesmo conectado, acompanhe a venda e o documento pela fila local. Em contingência, preserve o XML e aguarde a sincronização sem repetir a venda.

Informe o cliente e adicione um crediário ou boleto. Se houver entrada, informe-a antes e deixe somente o saldo para a forma a prazo. Com permissão `payment_terms.read` e sem emissão automática de NFC-e, escolha a condição, confira as parcelas e toque em **Aplicar condição**. Se perder a resposta do envio online, mantenha a tela aberta e use **Repetir venda**. Ao sair, confira o histórico antes de registrar outra venda. Veja o [roteiro de homologação](../docs/architecture/26-deployment.md#homologação-da-d48).

Sem conexão, use uma base já sincronizada com `sales.offline`. Confira o aviso **Condição sincronizada no aparelho** e valide as datas e os valores antes de concluir. Se a conexão mudar durante a revisão, confirme novamente a condição. O comprovante local é provisório. Verifique a fila depois de reconectar. Em `payment_schedule_changed`, preserve o lançamento e solicite revisão do acordo sem repetir a venda ou a cobrança. Consulte o [teste offline](../docs/architecture/26-deployment.md#homologação-da-d50).

## NFC-e no Expo em homologação SP

Use uma instalação de testes dedicada e um development build com SQLCipher. Aponte `EXPO_PUBLIC_API_URL` para a API C# de teste, incluindo `/v1`. Use dados sintéticos e um A1 de teste. O perfil se aplica à base local do usuário na empresa e valida a loja em cada venda.

1. Aplique as migrations até `NfceInvalidation`. Configure o emitente paulista, a IE, o A1 e as regras de revenda na API. O operador precisa de acesso à loja, ao caixa e às vendas, incluindo `sales.offline`, `products.read`, `fiscal.read` e `fiscal.issue`.
2. Em **Configurações → Certificado A1**, importe o mesmo certificado usado na API. Se a importação é anterior a esta versão, repita-a para guardar também o certificado público necessário ao XML. Copie o identificador do aparelho.
3. Cadastre uma série 65 de homologação exclusiva com esse `terminalId` e uma série central sem terminal. Informe os UUIDs das duas séries e o endereço na tela do certificado. Toque em **Ativar ou atualizar homologação**. Marque **Emitir a NFC-e de cada venda**.
4. Abra o caixa do operador e sincronize antes de desconectar. Atualize o catálogo diariamente pelo horário de São Paulo e após mudar produtos ou regras. Teste uma venda combinando dinheiro com troco, Pix estático e cartões de débito ou crédito em maquininha independente. Confirme cada recebimento fora do aplicativo antes de concluir. Apenas o crédito admite parcelas. A contingência admite consumidor anônimo ou CPF.
5. Consulte o documento em **Venda concluída** ou abra **Fila de envio → Consultar venda e comprovante**. Ao reconectar, aguarde a sincronização da venda e da NFC-e. O aceite pela API mantém a autorização pendente. O DANFE de homologação é identificado como sem valor fiscal.

A venda, a baixa, a numeração, o XML e as duas operações de envio são gravados na mesma transação SQLite. Um erro de emissão local desfaz a transação. Quando a conexão cai depois da escolha da série central, o aplicativo repete os pedidos com os mesmos identificadores. A fila bloqueia o descarte do documento e da venda de origem. Resolva pendências antes de sair, trocar de empresa ou revogar o aparelho. A revogação remota mantém a política de apagar a base local. Nunca copie a base nem reutilize a série de outro terminal.

Se a autorização ficar em revisão, toque em **Consultar situação** para ler o estado atual na API. Um gestor pode solicitar uma nova consulta pela chave na API de homologação, conforme o [roteiro histórico de revisão](../archive/backend-ef/README.md#revisão-da-autorização-de-nfc-e-em-sp). A sincronização volta a acompanhar a nota sem criar outra venda. Uma rejeição exige análise na central fiscal.

Na consulta de numeração da API, uma lacuna na série de um aparelho pode indicar uma nota ainda na fila. Sincronize o dispositivo e confira o recebimento antes de desativá-lo. A inutilização é restrita às séries centrais.

O cancelamento da NFC-e é solicitado na API. Em uma nota autorizada, toque em **Consultar situação** com conexão para atualizar o estado antes da reimpressão. Assim que o aplicativo identifica o cancelamento em andamento ou confirmado, o comprovante local deixa de incluir o DANFE. Uma cópia desconectada pode manter o estado antigo até a próxima consulta.

O perfil C# é opcional. Sem ele, permanecem os contratos anteriores. O emissor TypeScript cobre o subconjunto fiscal documentado no [backend arquivado](../archive/backend-ef/README.md#nfc-e-65-e-contingência-offline-em-são-paulo). A API reconstrói e valida o XML ao receber. A validação XSD completa não roda no telefone.

### Testes

Execute `npm ci`, `npm run typecheck` e `npm test -- --runInBand` em `mobile`. Para exercitar o cliente contra Kestrel e PostgreSQL descartáveis, execute `MOBILE_FISCAL_CONTRACTS=true CLIENT_CONTRACTS=true bash verify.sh` em `backend` com Node 24, .NET 11 e Docker. O teste usa o cliente TypeScript, SQLite em memória, certificado sintético e armazenamento de sessão simulado. Ainda é preciso validar Android e iOS físicos, o cofre do sistema, a impressão e a comunicação externa em homologação.
