package purchases

import "decisao/internal/core"

// The OpenAPI operations of the import of the NF-e (nfe.go)

type object = core.JSONObject

func problemDoc(description string) object {
	return object{"description": description, "content": object{"application/problem+json": object{
		"schema": object{"$ref": "#/components/schemas/Problem"}}}}
}

func jsonBody(schema object) object {
	return object{"required": true, "content": object{"application/json": object{"schema": schema}}}
}

func answer(description, ref string) object {
	return object{"description": description, "content": object{"application/json": object{
		"schema": object{"$ref": "#/components/schemas/" + ref}}}}
}

func str(description string) object { return object{"type": "string", "description": description} }

func nullable(kind, description string) object {
	return object{"type": []any{kind, "null"}, "description": description}
}

func uuidField(description string, null bool) object {
	if null {
		return object{"type": []any{"string", "null"}, "format": "uuid", "description": description}
	}
	return object{"type": "string", "format": "uuid", "description": description}
}

var previewSchemas = map[string]object{
	"NfeImportProduct": {"type": "object", "description": "Produto da empresa que corresponde ao item",
		"required": []any{"id", "name", "sku", "barcode", "salePrice", "unit"},
		"properties": object{"id": uuidField("O produto", false), "name": str("Nome"), "sku": str("SKU"),
			"barcode": nullable("string", "Código de barras"), "salePrice": str("Preço de venda (decimal)"),
			"unit": str("Código da unidade")}},
	"NfeImportItem": {"type": "object", "required": []any{"number", "code", "barcode", "description", "ncm", "cest",
		"cfop", "unit", "unitId", "quantity", "unitCost", "discountAmount", "total", "product", "match"},
		"properties": object{
			"number":         object{"type": "integer", "description": "Número do item na nota (nItem)"},
			"code":           str("Código do produto no fornecedor (cProd)"),
			"barcode":        nullable("string", "GTIN válido do item"),
			"description":    str("Descrição na nota (xProd)"),
			"ncm":            nullable("string", "NCM"),
			"cest":           nullable("string", "CEST"),
			"cfop":           str("CFOP do fornecedor"),
			"unit":           str("Unidade comercial (uCom)"),
			"unitId":         uuidField("A unidade da empresa com o mesmo código", true),
			"quantity":       str("Quantidade (qCom)"),
			"unitCost":       str("vProd / quantidade, 4 casas"),
			"discountAmount": str("Desconto do item"),
			"total":          str("Valor do item (vProd)"),
			"product": object{"oneOf": []any{object{"$ref": "#/components/schemas/NfeImportProduct"}, object{"type": "null"}},
				"description": "O produto sugerido"},
			"match": object{"type": []any{"string", "null"}, "enum": []any{"barcode", "history", "supplier_code", nil},
				"description": "Como foi achado: código de barras, descrição de um recebimento anterior do fornecedor, código do fornecedor num pedido"},
		}},
	"NfeImportSupplier": {"type": "object", "required": []any{"document", "personType", "name", "tradeName",
		"stateRegistration", "city", "state", "partnerId", "partnerName", "isSupplier"},
		"properties": object{"document": str("CNPJ ou CPF do emitente"), "personType": str("company ou individual"),
			"name": str("Razão social"), "tradeName": nullable("string", "Nome fantasia"),
			"stateRegistration": nullable("string", "IE"), "city": nullable("string", "Cidade"), "state": nullable("string", "UF"),
			"partnerId":   uuidField("O parceiro com o documento; null: será cadastrado", true),
			"partnerName": nullable("string", "Nome do parceiro"), "isSupplier": object{"type": "boolean"}}},
	"NfeImportReceipt": {"type": "object", "required": []any{"id", "code", "status"},
		"properties": object{"id": uuidField("O recebimento", false), "code": str("Código"), "status": str("Situação")}},
	"NfeImportPreview": {"type": "object", "description": "A NF-e do fornecedor lida, com o que corresponde na empresa",
		"required": []any{"xml", "key", "number", "series", "issueDate", "supplier", "recipientDocument", "forThisCompany",
			"productsTotal", "discountAmount", "freightAmount", "otherCosts", "total", "items", "receipt"},
		"properties": object{
			"xml": str("O XML da nota (para o import-nfe)"), "key": str("Chave de acesso"), "number": str("Número"),
			"series": str("Série"), "issueDate": object{"type": []any{"string", "null"}, "format": "date"},
			"supplier":          object{"$ref": "#/components/schemas/NfeImportSupplier"},
			"recipientDocument": str("CNPJ ou CPF do destinatário"),
			"forThisCompany":    object{"type": "boolean", "description": "O destinatário é a empresa (ou a mesma raiz do CNPJ)"},
			"productsTotal":     str("vProd"), "discountAmount": str("vDesc"), "freightAmount": str("vFrete"),
			"otherCosts": str("vNF − vProd + vDesc − vFrete (IPI, ST, seguro, outras despesas)"), "total": str("vNF"),
			"items": object{"type": "array", "items": object{"$ref": "#/components/schemas/NfeImportItem"}},
			"receipt": object{"oneOf": []any{object{"$ref": "#/components/schemas/NfeImportReceipt"}, object{"type": "null"}},
				"description": "Recebimento não cancelado que já tem a nota"},
		}},
	"NfeImportRequest": {"type": "object", "required": []any{"xml", "items"},
		"properties": object{
			"xml":                 str("O XML da NF-e"),
			"supplierId":          uuidField("O fornecedor; null: o parceiro com o documento do emitente, ou um novo", true),
			"warehouseId":         uuidField("O depósito", true),
			"paymentTermId":       uuidField("Condição de pagamento", true),
			"financialCategoryId": uuidField("Categoria da conta a pagar", true),
			"generatePayable":     object{"type": []any{"boolean", "null"}},
			"notes":               nullable("string", "Observações"),
			"items": object{"type": "array", "description": "Cada item da nota uma vez: productId ou newProduct",
				"items": object{"type": "object", "required": []any{"number"}, "properties": object{
					"number":       object{"type": "integer", "description": "nItem"},
					"productId":    uuidField("Produto já cadastrado", true),
					"quantity":     nullable("string", "Quantidade no estoque (padrão: a da nota); o custo é o valor do item / quantidade"),
					"newSalePrice": nullable("string", "Novo preço de venda ao confirmar"),
					"newProduct": object{"type": []any{"object", "null"}, "description": "Cadastrar o produto com os dados da nota",
						"properties": object{"sku": nullable("string", "SKU (padrão: o código do fornecedor)"),
							"name":       nullable("string", "Nome (padrão: a descrição da nota)"),
							"unitId":     uuidField("Unidade (padrão: a do código da nota, ou UN)", true),
							"categoryId": uuidField("Categoria", true), "brandId": uuidField("Marca", true),
							"salePrice": nullable("string", "Preço de venda")}},
				}}},
		}},
}

func documentImport(g *core.Router) {
	bearer := []any{object{"Bearer": []any{}}}
	common := func(op object) object {
		op["tags"] = []any{"PurchaseReceipts"}
		op["security"] = bearer
		responses := op["responses"].(object)
		responses["401"] = problemDoc("Autenticação necessária")
		responses["403"] = problemDoc("Sem a permissão")
		return op
	}
	g.Document("POST", "/parse-nfe-xml", core.Doc{Schemas: previewSchemas, Op: common(object{
		"summary":     "Lê o XML da NF-e do fornecedor (purchase_receipts.create)",
		"description": "A nota com o fornecedor e os produtos da empresa que correspondem a cada item, para o import-nfe.",
		"requestBody": jsonBody(object{"type": "object", "required": []any{"xml"}, "properties": object{"xml": str("O XML (nfeProc ou NFe)")}}),
		"responses": object{"200": answer("A nota", "NfeImportPreview"),
			"422": problemDoc("XML inválido, nota não autorizada ou sem itens")},
	})})
	g.Document("POST", "/nfe-by-key", core.Doc{Op: common(object{
		"summary": "Busca a NF-e do fornecedor pela chave na SEFAZ (purchase_receipts.create)",
		"description": "Pela distribuição de DF-e da ACBr API, com o certificado da empresa. Só com o resumo, registra a ciência da " +
			"operação e responde 409 nfe_awaiting_manifest (o XML completo vem em alguns minutos).",
		"requestBody": jsonBody(object{"type": "object", "required": []any{"key"}, "properties": object{"key": str("Chave de acesso, 44 dígitos")}}),
		"responses": object{"200": answer("A nota", "NfeImportPreview"),
			"409": problemDoc("nfe_awaiting_manifest ou nfe_distribution_pending"),
			"422": problemDoc("Chave inválida, fiscal_not_ready ou nfe_not_found"),
			"503": problemDoc("fiscal_unavailable")},
	})})
	g.Document("POST", "/import-nfe", core.Doc{Op: common(object{
		"summary": "Cria o recebimento da NF-e (purchase_receipts.create)",
		"description": "Rascunho com os itens da nota, o fornecedor (cadastrado quando novo, partners.create) e os produtos marcados " +
			"para cadastro (products.create), numa transação. O frete e os outros custos vêm da nota.",
		"requestBody": jsonBody(object{"$ref": "#/components/schemas/NfeImportRequest"}),
		"responses": object{"201": answer("O recebimento", "PurchaseReceipt"),
			"409": problemDoc("nfe_already_received"),
			"422": problemDoc("Itens sem produto, dados inválidos")},
	})})
}
