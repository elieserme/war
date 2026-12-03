package contracts

// The texts of the platform, used by a company that did not personalize its own. Kept the
// same in one/services/contracts.py (the Django API): a change goes to both.

// Default is the text of the platform for a kind
type Default struct {
	Kind string
	Name string
	Body string
}

var Defaults = []Default{
	{Sale, "Contrato de compra e venda", saleBody},
	{ServiceOrder, "Contrato de prestação de serviços", serviceOrderBody},
}

// DefaultOf is the text of the platform for the kind
func DefaultOf(kind string) Default {
	for _, d := range Defaults {
		if d.Kind == kind {
			return d
		}
	}
	return Default{Kind: kind}
}

const serviceOrderBody = `# Contrato de prestação de serviços

Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante CONTRATADA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante CONTRATANTE, firmam o presente contrato de prestação de serviços, referente à ordem de serviço **{{os.numero}}**, aberta em {{os.abertura}}, nas condições a seguir.

**1. Objeto.** A CONTRATADA recebe para diagnóstico e reparo o(s) equipamento(s) {{os.equipamentos}}, com o problema relatado pelo CONTRATANTE: {{os.problema}}. O estado de conservação, os acessórios deixados e as respostas do questionário de entrada constam desta ordem de serviço e foram conferidos pelo CONTRATANTE.

**2. Orçamento.** O serviço só é executado depois de aprovado o orçamento pelo CONTRATANTE. Não aprovado o orçamento, o equipamento é devolvido no estado em que foi recebido, podendo ser cobrada a taxa de diagnóstico informada no balcão.

**3. Prazo.** A previsão de entrega é {{os.previsao}}, podendo ser alterada pela espera de peças ou por defeitos não aparentes na entrada, com aviso ao CONTRATANTE.

**4. Dados e acessórios.** A CONTRATADA não se responsabiliza por dados, arquivos e programas armazenados no equipamento, cabendo ao CONTRATANTE a sua cópia de segurança, nem por acessórios que não constem desta ordem de serviço.

**5. Garantia.** O serviço executado e as peças trocadas têm garantia de {{os.garantia_dias}} dias a partir da entrega, que não cobre mau uso, quedas, contato com líquidos, oxidação ou a violação do equipamento por terceiros.

**6. Retirada.** Concluído o serviço ou recusado o orçamento, o CONTRATANTE será avisado e deverá retirar o equipamento em até 90 dias, apresentando esta ordem de serviço. Após esse prazo, o equipamento poderá ser considerado abandonado e ter a destinação prevista em lei.

**7. Pagamento.** O valor do serviço e das peças é pago na retirada do equipamento, salvo outra condição combinada nesta ordem de serviço.

**8. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}.`

const saleBody = `# Contrato de compra e venda

Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante VENDEDORA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante COMPRADOR, firmam o presente contrato de compra e venda, referente à venda **{{venda.numero}}**, de {{venda.data}}, nas condições a seguir.

**1. Objeto.** A VENDEDORA vende ao COMPRADOR os produtos e serviços relacionados nesta venda: {{venda.itens}}.

**2. Preço e pagamento.** O valor total é de {{venda.total}} ({{venda.total_extenso}}), pago da seguinte forma: {{venda.pagamento}}. O atraso no pagamento de uma parcela sujeita o COMPRADOR a multa de 2% e juros de 1% ao mês sobre o valor em atraso.

**3. Entrega.** Os produtos são entregues ao COMPRADOR na data combinada ({{venda.entrega}}), que confere o seu estado no recebimento.

**4. Garantia.** Os produtos têm a garantia legal prevista no Código de Defesa do Consumidor e, quando houver, a garantia do fabricante, que não cobrem o mau uso, a instalação inadequada ou a violação por terceiros.

**5. Trocas e devoluções.** As trocas e devoluções seguem o Código de Defesa do Consumidor e a política da VENDEDORA informada no momento da venda.

**6. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}.`
