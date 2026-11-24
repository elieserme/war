// Package catalog is the catalog of permissions and the system roles of a new company
// (04 §2.1), kept by hand.
//
// At every start the API writes Permissions to the table permission (auth.SyncPermissions):
// a new code is added and one removed from here is deleted. The owner role passes every
// check, so it has a new permission at once. The other roles keep their codes in
// role.permission_codes, written once, by the signup of the company from Roles: a new
// permission reaches the roles of the new companies only. For the companies that exist, a
// migration adds it to the roles that should have it, for example
//
//	update role set permission_codes = array_append(permission_codes, 'sales.refund')
//	where is_system and code in ('admin', 'manager');
//
// A route checks its permission by code (caller.Require); a code missing from here is never
// granted to anyone but the owner.
package catalog

// Permission is (code, module, description)
type Permission struct{ Code, Module, Description string }

var Permissions = []Permission{
	{"company.read", "company", "Ver a empresa"},
	{"company.update", "company", "Editar a empresa"},
	{"settings.update", "company", "Editar as configurações"},
	{"billing.manage", "company", "Gerenciar a assinatura e os pagamentos"},
	{"support.manage", "company", "Ver e responder todos os chamados de suporte da empresa"},
	{"fiscal.read", "fiscal", "Ver a configuração fiscal e o certificado digital"},
	{"fiscal.manage", "fiscal", "Configurar a emissão fiscal, enviar o certificado digital e cancelar notas"},
	{"fiscal.issue", "fiscal", "Emitir notas fiscais e reenviá-las por e-mail"},
	{"users.read", "users", "Ver usuários"},
	{"users.invite", "users", "Convidar usuários"},
	{"users.update", "users", "Editar usuários"},
	{"users.audit", "users", "Ver o histórico de usuários"},
	{"roles.read", "users", "Ver perfis"},
	{"roles.create", "users", "Criar perfis"},
	{"roles.update", "users", "Editar perfis"},
	{"roles.delete", "users", "Excluir perfis"},
	{"roles.audit", "users", "Ver o histórico de perfis"},
	{"stores.read", "stores", "Ver lojas"},
	{"stores.create", "stores", "Criar lojas"},
	{"stores.update", "stores", "Editar lojas"},
	{"stores.delete", "stores", "Excluir lojas"},
	{"stores.trash", "stores", "Ver a lixeira e restaurar lojas"},
	{"stores.audit", "stores", "Ver o histórico lojas"},
	{"partners.read", "partners", "Ver parceiros"},
	{"partners.create", "partners", "Criar parceiros"},
	{"partners.update", "partners", "Editar parceiros"},
	{"partners.delete", "partners", "Excluir parceiros"},
	{"partners.trash", "partners", "Ver a lixeira e restaurar parceiros"},
	{"partners.audit", "partners", "Ver o histórico parceiros"},
	{"units.read", "catalog", "Ver unidades"},
	{"units.create", "catalog", "Criar unidades"},
	{"units.update", "catalog", "Editar unidades"},
	{"units.delete", "catalog", "Excluir unidades"},
	{"units.trash", "catalog", "Ver a lixeira e restaurar unidades"},
	{"units.audit", "catalog", "Ver o histórico unidades"},
	{"brands.read", "catalog", "Ver marcas"},
	{"brands.create", "catalog", "Criar marcas"},
	{"brands.update", "catalog", "Editar marcas"},
	{"brands.delete", "catalog", "Excluir marcas"},
	{"brands.trash", "catalog", "Ver a lixeira e restaurar marcas"},
	{"brands.audit", "catalog", "Ver o histórico marcas"},
	{"categories.read", "catalog", "Ver categorias"},
	{"categories.create", "catalog", "Criar categorias"},
	{"categories.update", "catalog", "Editar categorias"},
	{"categories.delete", "catalog", "Excluir categorias"},
	{"categories.trash", "catalog", "Ver a lixeira e restaurar categorias"},
	{"categories.audit", "catalog", "Ver o histórico categorias"},
	{"products.read", "catalog", "Ver produtos"},
	{"products.create", "catalog", "Criar produtos"},
	{"products.update", "catalog", "Editar produtos"},
	{"products.delete", "catalog", "Excluir produtos"},
	{"products.trash", "catalog", "Ver a lixeira e restaurar produtos"},
	{"products.audit", "catalog", "Ver o histórico produtos"},
	{"colors.read", "catalog", "Ver cores"},
	{"colors.create", "catalog", "Criar cores"},
	{"colors.update", "catalog", "Editar cores"},
	{"colors.delete", "catalog", "Excluir cores"},
	{"colors.trash", "catalog", "Ver a lixeira e restaurar cores"},
	{"colors.audit", "catalog", "Ver o histórico cores"},
	{"products.view_cost", "catalog", "Ver o custo dos produtos"},
	{"warehouses.read", "stock", "Ver depósitos"},
	{"warehouses.create", "stock", "Criar depósitos"},
	{"warehouses.update", "stock", "Editar depósitos"},
	{"warehouses.delete", "stock", "Excluir depósitos"},
	{"warehouses.trash", "stock", "Ver a lixeira e restaurar depósitos"},
	{"warehouses.audit", "stock", "Ver o histórico depósitos"},
	{"stock.read", "stock", "Ver o estoque"},
	{"stock.adjust", "stock", "Ajustar o estoque"},
	{"stock.transfer", "stock", "Transferir estoque"},
	{"stock.inventory", "stock", "Fazer inventário"},
	{"purchase_orders.read", "purchases", "Ver pedidos de compra"},
	{"purchase_orders.create", "purchases", "Criar pedidos de compra"},
	{"purchase_orders.update", "purchases", "Editar pedidos de compra"},
	{"purchase_orders.delete", "purchases", "Excluir pedidos de compra"},
	{"purchase_orders.trash", "purchases", "Ver a lixeira e restaurar pedidos de compra"},
	{"purchase_orders.audit", "purchases", "Ver o histórico pedidos de compra"},
	{"purchase_orders.approve", "purchases", "Aprovar pedidos de compra"},
	{"purchase_receipts.read", "purchases", "Ver recebimentos de compra"},
	{"purchase_receipts.create", "purchases", "Criar recebimentos de compra"},
	{"purchase_receipts.update", "purchases", "Editar recebimentos de compra"},
	{"purchase_receipts.delete", "purchases", "Excluir recebimentos de compra"},
	{"purchase_receipts.trash", "purchases", "Ver a lixeira e restaurar recebimentos de compra"},
	{"purchase_receipts.audit", "purchases", "Ver o histórico recebimentos de compra"},
	{"purchase_receipts.confirm", "purchases", "Confirmar recebimentos de compra"},
	{"sales.read", "sales", "Ver vendas"},
	{"sales.create", "sales", "Criar vendas"},
	{"sales.update", "sales", "Editar vendas"},
	{"sales.delete", "sales", "Excluir vendas"},
	{"sales.trash", "sales", "Ver a lixeira e restaurar vendas"},
	{"sales.audit", "sales", "Ver o histórico vendas"},
	{"sales.complete", "sales", "Concluir vendas"},
	{"sales.cancel", "sales", "Cancelar vendas"},
	{"sales.discount_override", "sales", "Dar desconto acima do limite"},
	{"sales.view_all", "sales", "Ver vendas de todos os vendedores"},
	{"sales.offline", "sales", "Vender sem conexão (desktop e celular)"},
	{"payment_methods.read", "sales", "Ver formas de pagamento"},
	{"payment_methods.create", "sales", "Criar formas de pagamento"},
	{"payment_methods.update", "sales", "Editar formas de pagamento"},
	{"payment_methods.delete", "sales", "Excluir formas de pagamento"},
	{"payment_methods.trash", "sales", "Ver a lixeira e restaurar formas de pagamento"},
	{"payment_methods.audit", "sales", "Ver o histórico formas de pagamento"},
	{"payment_terms.read", "sales", "Ver condições de pagamento"},
	{"payment_terms.create", "sales", "Criar condições de pagamento"},
	{"payment_terms.update", "sales", "Editar condições de pagamento"},
	{"payment_terms.delete", "sales", "Excluir condições de pagamento"},
	{"payment_terms.trash", "sales", "Ver a lixeira e restaurar condições de pagamento"},
	{"payment_terms.audit", "sales", "Ver o histórico condições de pagamento"},
	{"cash_sessions.open", "sales", "Abrir caixa"},
	{"cash_sessions.close", "sales", "Fechar caixa"},
	{"cash_sessions.read_all", "sales", "Ver todos os caixas"},
	{"service_orders.read", "service_orders", "Ver ordens de serviço"},
	{"service_orders.create", "service_orders", "Criar ordens de serviço"},
	{"service_orders.update", "service_orders", "Editar ordens de serviço"},
	{"service_orders.delete", "service_orders", "Excluir ordens de serviço"},
	{"service_orders.trash", "service_orders", "Ver a lixeira e restaurar ordens de serviço"},
	{"service_orders.audit", "service_orders", "Ver o histórico ordens de serviço"},
	{"service_orders.assign", "service_orders", "Atribuir ordens de serviço"},
	{"service_orders.complete", "service_orders", "Concluir ordens de serviço"},
	{"service_orders.cancel", "service_orders", "Cancelar ordens de serviço"},
	{"service_orders.view_all", "service_orders", "Ver ordens de serviço de todos os técnicos"},
	{"service_orders.offline", "service_orders", "Abrir ordens de serviço sem conexão (desktop e celular)"},
	{"financial_accounts.read", "finance", "Ver contas financeiras"},
	{"financial_accounts.create", "finance", "Criar contas financeiras"},
	{"financial_accounts.update", "finance", "Editar contas financeiras"},
	{"financial_accounts.delete", "finance", "Excluir contas financeiras"},
	{"financial_accounts.trash", "finance", "Ver a lixeira e restaurar contas financeiras"},
	{"financial_accounts.audit", "finance", "Ver o histórico contas financeiras"},
	{"financial_categories.read", "finance", "Ver categorias financeiras"},
	{"financial_categories.create", "finance", "Criar categorias financeiras"},
	{"financial_categories.update", "finance", "Editar categorias financeiras"},
	{"financial_categories.delete", "finance", "Excluir categorias financeiras"},
	{"financial_categories.trash", "finance", "Ver a lixeira e restaurar categorias financeiras"},
	{"financial_categories.audit", "finance", "Ver o histórico categorias financeiras"},
	{"cost_centers.read", "finance", "Ver centros de custo"},
	{"cost_centers.create", "finance", "Criar centros de custo"},
	{"cost_centers.update", "finance", "Editar centros de custo"},
	{"cost_centers.delete", "finance", "Excluir centros de custo"},
	{"cost_centers.trash", "finance", "Ver a lixeira e restaurar centros de custo"},
	{"cost_centers.audit", "finance", "Ver o histórico centros de custo"},
	{"financial_titles.read", "finance", "Ver títulos financeiros"},
	{"financial_titles.create", "finance", "Criar títulos financeiros"},
	{"financial_titles.update", "finance", "Editar títulos financeiros"},
	{"financial_titles.delete", "finance", "Excluir títulos financeiros"},
	{"financial_titles.trash", "finance", "Ver a lixeira e restaurar títulos financeiros"},
	{"financial_titles.audit", "finance", "Ver o histórico títulos financeiros"},
	{"financial_titles.settle", "finance", "Baixar títulos financeiros"},
	{"financial_titles.cancel", "finance", "Cancelar títulos financeiros"},
	{"financial_transactions.read", "finance", "Ver lançamentos financeiros"},
	{"financial_transactions.create", "finance", "Criar lançamentos financeiros"},
	{"financial_transactions.reverse", "finance", "Estornar lançamentos financeiros"},
	{"financial_transfers.read", "finance", "Ver transferências entre contas"},
	{"financial_transfers.create", "finance", "Criar transferências entre contas"},
	{"financial_transfers.update", "finance", "Editar transferências entre contas"},
	{"financial_transfers.delete", "finance", "Excluir transferências entre contas"},
	{"financial_transfers.trash", "finance", "Ver a lixeira e restaurar transferências entre contas"},
	{"financial_transfers.audit", "finance", "Ver o histórico transferências entre contas"},
	{"reports.sales", "reports", "Relatórios de vendas"},
	{"reports.stock", "reports", "Relatórios de estoque"},
	{"reports.financial", "reports", "Relatórios financeiros"},
	{"dashboard.read", "reports", "Ver o painel"},
	{"audit.read", "audit", "Ver a auditoria"},
}

// Role is a system role of the seed
type Role struct {
	Code, Name, Description string
	Permissions             []string
}

var Roles = []Role{
	{"owner", "Proprietário", "Acesso total, inclusive aos usuários e perfis. Não pode ser editado.", []string{}},
	{"admin", "Administrador", "Acesso total.", []string{"company.read", "company.update", "settings.update", "support.manage", "fiscal.read", "fiscal.manage", "fiscal.issue", "users.read", "users.invite", "users.update", "users.audit", "roles.read", "roles.create", "roles.update", "roles.delete", "roles.audit", "stores.read", "stores.create", "stores.update", "stores.delete", "stores.trash", "stores.audit", "partners.read", "partners.create", "partners.update", "partners.delete", "partners.trash", "partners.audit", "units.read", "units.create", "units.update", "units.delete", "units.trash", "units.audit", "brands.read", "brands.create", "brands.update", "brands.delete", "brands.trash", "brands.audit", "categories.read", "categories.create", "categories.update", "categories.delete", "categories.trash", "categories.audit", "products.read", "products.create", "products.update", "products.delete", "products.trash", "products.audit", "colors.read", "colors.create", "colors.update", "colors.delete", "colors.trash", "colors.audit", "products.view_cost", "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete", "warehouses.trash", "warehouses.audit", "stock.read", "stock.adjust", "stock.transfer", "stock.inventory", "purchase_orders.read", "purchase_orders.create", "purchase_orders.update", "purchase_orders.delete", "purchase_orders.trash", "purchase_orders.audit", "purchase_orders.approve", "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.update", "purchase_receipts.delete", "purchase_receipts.trash", "purchase_receipts.audit", "purchase_receipts.confirm", "sales.read", "sales.create", "sales.update", "sales.delete", "sales.trash", "sales.audit", "sales.complete", "sales.cancel", "sales.discount_override", "sales.view_all", "sales.offline", "payment_methods.read", "payment_methods.create", "payment_methods.update", "payment_methods.delete", "payment_methods.trash", "payment_methods.audit", "payment_terms.read", "payment_terms.create", "payment_terms.update", "payment_terms.delete", "payment_terms.trash", "payment_terms.audit", "cash_sessions.open", "cash_sessions.close", "cash_sessions.read_all", "service_orders.read", "service_orders.create", "service_orders.update", "service_orders.delete", "service_orders.trash", "service_orders.audit", "service_orders.assign", "service_orders.complete", "service_orders.cancel", "service_orders.view_all", "service_orders.offline", "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete", "financial_accounts.trash", "financial_accounts.audit", "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete", "financial_categories.trash", "financial_categories.audit", "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete", "cost_centers.trash", "cost_centers.audit", "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete", "financial_titles.trash", "financial_titles.audit", "financial_titles.settle", "financial_titles.cancel", "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse", "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete", "financial_transfers.trash", "financial_transfers.audit", "reports.sales", "reports.stock", "reports.financial", "dashboard.read", "audit.read"}},
	{"manager", "Gerente", "Opera a empresa toda; vê usuários e perfis sem editar.", []string{"company.read", "fiscal.read", "fiscal.issue", "users.read", "roles.read", "stores.read", "stores.create", "stores.update", "stores.delete", "stores.trash", "stores.audit", "partners.read", "partners.create", "partners.update", "partners.delete", "partners.trash", "partners.audit", "units.read", "units.create", "units.update", "units.delete", "units.trash", "units.audit", "brands.read", "brands.create", "brands.update", "brands.delete", "brands.trash", "brands.audit", "categories.read", "categories.create", "categories.update", "categories.delete", "categories.trash", "categories.audit", "products.read", "products.create", "products.update", "products.delete", "products.trash", "products.audit", "colors.read", "colors.create", "colors.update", "colors.delete", "colors.trash", "colors.audit", "products.view_cost", "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete", "warehouses.trash", "warehouses.audit", "stock.read", "stock.adjust", "stock.transfer", "stock.inventory", "purchase_orders.read", "purchase_orders.create", "purchase_orders.update", "purchase_orders.delete", "purchase_orders.trash", "purchase_orders.audit", "purchase_orders.approve", "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.update", "purchase_receipts.delete", "purchase_receipts.trash", "purchase_receipts.audit", "purchase_receipts.confirm", "sales.read", "sales.create", "sales.update", "sales.delete", "sales.trash", "sales.audit", "sales.complete", "sales.cancel", "sales.discount_override", "sales.view_all", "sales.offline", "payment_methods.read", "payment_methods.create", "payment_methods.update", "payment_methods.delete", "payment_methods.trash", "payment_methods.audit", "payment_terms.read", "payment_terms.create", "payment_terms.update", "payment_terms.delete", "payment_terms.trash", "payment_terms.audit", "cash_sessions.open", "cash_sessions.close", "cash_sessions.read_all", "service_orders.read", "service_orders.create", "service_orders.update", "service_orders.delete", "service_orders.trash", "service_orders.audit", "service_orders.assign", "service_orders.complete", "service_orders.cancel", "service_orders.view_all", "service_orders.offline", "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete", "financial_accounts.trash", "financial_accounts.audit", "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete", "financial_categories.trash", "financial_categories.audit", "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete", "cost_centers.trash", "cost_centers.audit", "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete", "financial_titles.trash", "financial_titles.audit", "financial_titles.settle", "financial_titles.cancel", "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse", "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete", "financial_transfers.trash", "financial_transfers.audit", "reports.sales", "reports.stock", "reports.financial", "dashboard.read", "audit.read"}},
	{"seller", "Vendedor", "Vende, abre caixa e ordens de serviço; vê só as próprias.", []string{"stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read", "payment_methods.read", "payment_terms.read", "partners.read", "partners.create", "partners.update", "stock.read", "sales.read", "sales.create", "sales.update", "sales.complete", "sales.offline", "cash_sessions.open", "cash_sessions.close", "service_orders.read", "service_orders.create", "service_orders.offline", "reports.sales", "dashboard.read"}},
	{"technician", "Técnico", "Atende as ordens de serviço atribuídas a ele.", []string{"stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read", "partners.read", "partners.create", "partners.update", "stock.read", "service_orders.read", "service_orders.update", "service_orders.complete", "dashboard.read"}},
	{"stock_keeper", "Estoquista", "Cuida do catálogo, do estoque e dos recebimentos de compra.", []string{"stores.read", "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete", "units.read", "units.create", "units.update", "units.delete", "brands.read", "brands.create", "brands.update", "brands.delete", "categories.read", "categories.create", "categories.update", "categories.delete", "products.read", "products.create", "products.update", "products.delete", "colors.read", "colors.create", "colors.update", "colors.delete", "partners.read", "products.view_cost", "stock.read", "stock.adjust", "stock.transfer", "stock.inventory", "purchase_orders.read", "purchase_orders.create", "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.confirm", "reports.stock", "dashboard.read"}},
	{"finance", "Financeiro", "Cuida do financeiro e vê as vendas e compras.", []string{"stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read", "partners.read", "partners.create", "partners.update", "partners.delete", "products.view_cost", "stock.read", "purchase_orders.read", "purchase_receipts.read", "sales.read", "service_orders.read", "reports.financial", "dashboard.read", "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete", "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete", "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete", "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete", "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete", "financial_titles.settle", "financial_titles.cancel", "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse"}},
}

var known = func() map[string]bool {
	m := map[string]bool{}
	for _, p := range Permissions {
		m[p.Code] = true
	}
	return m
}()

// Known is whether the code is in the catalog
func Known(code string) bool { return known[code] }
