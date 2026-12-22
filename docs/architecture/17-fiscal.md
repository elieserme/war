# Emissão fiscal e contingência

## Parcelamento na NFC-e SP

No modelo 65 de SP em homologação, o saldo de crediário próprio usa `tPag=05` e o boleto bancário usa `tPag=15`, conforme a [tabela nacional de 06/03/2026](https://www.nfe.fazenda.gov.br/portal/exibirArquivo.aspx?conteudo=uekMIW1ydFM=). Não usar 05 para cartão bandeirado. O XML registra o saldo com `indPag=1` e `vPag` igual à soma das parcelas, sem grupo de cartão. A entrada conserva seu meio e seu valor recebido. Apenas dinheiro admite troco. A D51 não emite boleto bancário.

A API reconstrói o pagamento a partir da venda concluída. O terminal usa a mesma regra na contingência e mantém o XML original para reenvio. O comprovante fiscal não substitui a consulta aos vencimentos no financeiro. O aceite da SEFAZ continua pendente.

[Índice](00-overview.md) · [Decisões](DECISIONS.md) · [Próximo capítulo](18-sync.md)

## Limite de implantação

O motor Lazarus/ACBr foi usado apenas em testes internos. O motor C# é independente e dispensa adaptador de compatibilidade, execução paralela e migração de sequências antigas. A [fundação fiscal](../../archive/backend-ef/README.md#fundação-fiscal) opera em simulação local. Avaliar Unimake.DFe para modelos 55 e 65 e comparar OpenAC.Net.NFSe.Nacional com Unimake para a SEFIN Nacional. Priorizar emissão nacional para o público inicial. Verificar regras por competência, inclusive [emissões anteriores à transição](https://www.gov.br/nfse/pt-br/noticias/nfs-e-informa-diretrizes-sobre-a-obrigatoriedade-da-emissao-da-nfs-e-nacional-para-optantes-do-simples-nacional/).

O [gerador experimental](../../core/src/Decisao.Core.Api/Features/Fiscal/LocalNfseService.cs) contém grupos e valores fixos. Substituir essas decisões pela [determinação tributária](16-tax.md). Manter separado o retrato comercial do retrato fiscal utilizado na emissão.

## Protocolo durável

1. Gravar a solicitação vinculada à origem e aos itens. Reservar numeração por emitente, ambiente, modelo e série, quando aplicável. Impedir colisões entre dispositivos.
2. Criar o pedido de transmissão na mesma transação. Confirmar o banco antes da chamada externa. API e Worker compartilham o controle de processamento.
3. Validar schema e assinar no contexto do emitente. Em timeout de resultado incerto, consultar a situação antes de repetir. Tratar rejeição, ausência de resposta e autorização como estados distintos.
4. Conservar XML, protocolo, eventos e identificador externo. Verificar o objeto persistido antes de concluir a etapa de arquivo. Reimprimir pelo documento autorizado. Tratar cancelamento, correção, inutilização, distribuição e manifestação conforme o modelo.

## NFC-e offline

A [decisão histórica](../DECISIONS.md) descreve QR Code local e montagem posterior pela ACBr. Essa abordagem foi descartada para o novo motor. Para o destino, testar geração, assinatura e persistência local do XML de contingência, impressão e transmissão posterior da mesma identidade. Manter uma série por caixa como escolha de projeto. Não reutilizar numeração já enviada em emissão normal. Transferir responsabilidade pela transmissão de maneira explícita.

Homologar separadamente Avalonia e Expo, inclusive a capacidade de assinatura local com A1. O prazo da autorização offline comercial não estende prazos fiscais. Conferir a [orientação do Portal NF-e](https://www.nfe.fazenda.gov.br/PORTAl/exibirArquivo.aspx?AspxAutoDetectCookieSupport=1&conteudo=tG8+fKpcfbM%3D) e regras da UF antes de liberar.

**Aceite** — dois emitentes simultâneos com A1 distintos em ARM64 e x64, resposta perdida, consulta, rejeição, reenvio controlado e recuperação após queda. A1 e senha ficam fora de logs, filas e revisões. Definir custódia e renovação antes do piloto. Antes de reenviar após falha, consultar o estado da autorização.
