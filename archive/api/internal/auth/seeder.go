package auth

import (
	"context"

	"decisao/internal/auth/catalog"
	"decisao/internal/core"
	"decisao/internal/dbq"
	"decisao/internal/users"

	"github.com/google/uuid"
)

// The rows every new company starts with (02 §11): the system roles, units, the cash and bank
// accounts, payment methods and terms, the chart of accounts, the document numbering and the
// head office with its warehouse. Runs in the signup transaction, in the new schema, without
// history.

var units = []struct {
	code, description string
	decimals          int16
}{
	{"UN", "Unidade", 0}, {"KG", "Quilograma", 3}, {"G", "Grama", 0}, {"L", "Litro", 3},
	{"ML", "Mililitro", 0}, {"M", "Metro", 2}, {"M2", "Metro quadrado", 2}, {"CX", "Caixa", 0},
	{"PC", "Peça", 0}, {"PAR", "Par", 0}, {"HR", "Hora", 2},
}

var methods = []struct {
	name, kind   string
	days         int32
	installments int16
	receivable   bool
}{
	{"Dinheiro", "cash", 0, 1, false},
	{"PIX", "pix", 0, 1, false},
	{"Cartão de débito", "debit_card", 1, 1, false},
	{"Cartão de crédito", "credit_card", 30, 12, false},
	{"Boleto", "bank_slip", 0, 1, true},
	{"Transferência", "bank_transfer", 0, 1, false},
	{"Crediário", "store_credit", 0, 12, true},
}

type installment struct {
	days    int
	percent string
}

var terms = []struct {
	name         string
	installments []installment
}{
	{"À vista", []installment{{0, "100"}}},
	{"30 dias", []installment{{30, "100"}}},
	{"30/60", []installment{{30, "50"}, {60, "50"}}},
	{"30/60/90", []installment{{30, "33.3334"}, {60, "33.3333"}, {90, "33.3333"}}},
}

var categories = [][4]string{
	{"1", "1.01", "Vendas de mercadorias", "gross_revenue"},
	{"1", "1.02", "Prestação de serviços", "gross_revenue"},
	{"1", "1.03", "Outras receitas", "other"},
	{"2", "2.01", "Compras de mercadorias", "cogs"},
	{"2", "2.02", "Fornecedores", "operating_expenses"},
	{"2", "2.03", "Salários", "operating_expenses"},
	{"2", "2.04", "Pró-labore", "operating_expenses"},
	{"2", "2.05", "Aluguel", "operating_expenses"},
	{"2", "2.06", "Energia", "operating_expenses"},
	{"2", "2.07", "Água", "operating_expenses"},
	{"2", "2.08", "Internet/Telefone", "operating_expenses"},
	{"2", "2.09", "Impostos (DAS)", "deductions"},
	{"2", "2.10", "Tarifas bancárias", "financial_expenses"},
	{"2", "2.11", "Taxas de cartão", "financial_expenses"},
	{"2", "2.12", "Marketing", "operating_expenses"},
	{"2", "2.13", "Manutenção", "operating_expenses"},
	{"2", "2.14", "Outras despesas", "other"},
}

var sequences = [][2]string{
	{"sales_order", "PV-"}, {"sales_quote", "ORC-"}, {"purchase_order", "PC-"}, {"purchase_receipt", "REC-"},
	{"service_order", "OS-"}, {"financial_title", "TIT-"}, {"stock_transfer", "TRF-"}, {"inventory_count", "INV-"},
}

func ptr[T any](v T) *T { return &v }

// Seed adds the seed in the company of tx; answers the owner role, for the first membership
func Seed(tx *core.Tx, company string) (users.RoleRef, error) {
	q := dbq.New(tx)
	ctx := tx.Ctx()
	now, actor := &tx.Now, &tx.Actor
	var owner users.RoleRef
	for _, r := range catalog.Roles {
		id := core.NewID()
		if err := q.SeedRole(ctx, dbq.SeedRoleParams{TenantID: tx.Tenant, ID: id, Now: now, Actor: actor, Code: r.Code, Name: r.Name,
			Description: ptr(r.Description), PermissionCodes: append([]string{}, r.Permissions...)}); err != nil {
			return owner, core.DBErr(err)
		}
		if r.Code == core.OwnerRole {
			owner = users.RoleRef{ID: id, Code: r.Code, Name: r.Name}
		}
	}
	for _, u := range units {
		if err := q.SeedUnit(ctx, dbq.SeedUnitParams{TenantID: tx.Tenant, ID: core.NewID(), Now: now, Actor: actor, Code: u.code,
			Description: u.description, Decimals: u.decimals}); err != nil {
			return owner, core.DBErr(err)
		}
	}
	accounts := map[string]uuid.UUID{}
	for _, a := range [][2]string{{"Caixa da loja", "cash"}, {"Conta bancária", "checking"}, {"Cartões a receber", "card_receivables"}} {
		id := core.NewID()
		if err := q.SeedAccount(ctx, dbq.SeedAccountParams{TenantID: tx.Tenant, ID: id, Now: now, Actor: actor, Name: a[0], Kind: a[1],
			OpeningDate: core.Today()}); err != nil {
			return owner, core.DBErr(err)
		}
		accounts[a[1]] = id
	}
	for i, m := range methods {
		var account *uuid.UUID
		switch m.kind {
		case "cash":
			account = ptr(accounts["cash"])
		case "pix", "bank_transfer":
			account = ptr(accounts["checking"])
		case "debit_card", "credit_card":
			account = ptr(accounts["card_receivables"])
		}
		if err := q.SeedPaymentMethod(ctx, dbq.SeedPaymentMethodParams{TenantID: tx.Tenant, ID: core.NewID(), Now: now, Actor: actor,
			Name: m.name, Kind: m.kind, FinancialAccountID: account, DaysToSettle: m.days, MaxInstallments: m.installments,
			GeneratesReceivable: m.receivable, AllowsChange: m.kind == "cash", SortOrder: int32(i + 1)}); err != nil {
			return owner, core.DBErr(err)
		}
	}
	for _, t := range terms {
		list := []any{}
		for _, each := range t.installments {
			list = append(list, core.Obj("days", each.days, "percent", each.percent))
		}
		if err := q.SeedPaymentTerm(ctx, dbq.SeedPaymentTermParams{TenantID: tx.Tenant, ID: core.NewID(), Now: now, Actor: actor,
			Name: t.name, Installments: core.Marshal(list)}); err != nil {
			return owner, core.DBErr(err)
		}
	}
	type root struct {
		id   uuid.UUID
		kind string
	}
	roots := map[string]root{}
	for _, r := range [][3]string{{"1", "Receitas", "income"}, {"2", "Despesas", "expense"}} {
		id := core.NewID()
		if err := q.SeedCategory(ctx, dbq.SeedCategoryParams{TenantID: tx.Tenant, ID: id, Now: now, Actor: actor, Code: ptr(r[0]),
			Name: r[1], Kind: r[2]}); err != nil {
			return owner, core.DBErr(err)
		}
		roots[r[0]] = root{id, r[2]}
	}
	for _, c := range categories {
		parent := roots[c[0]]
		if err := q.SeedCategory(ctx, dbq.SeedCategoryParams{TenantID: tx.Tenant, ID: core.NewID(), Now: now, Actor: actor,
			ParentID: ptr(parent.id), Code: ptr(c[1]), Name: c[2], Kind: parent.kind, DreGroup: ptr(c[3])}); err != nil {
			return owner, core.DBErr(err)
		}
	}
	for _, s := range sequences {
		if err := q.SeedSequence(ctx, dbq.SeedSequenceParams{TenantID: tx.Tenant, Key: s[0], Prefix: s[1]}); err != nil {
			return owner, core.DBErr(err)
		}
	}
	store := core.NewID()
	var cnpj *string
	if len(company) == 14 {
		cnpj = &company
	}
	if err := q.SeedStore(ctx, dbq.SeedStoreParams{TenantID: tx.Tenant, ID: store, Now: now, Actor: actor, Cnpj: cnpj}); err != nil {
		return owner, core.DBErr(err)
	}
	if err := q.SeedWarehouse(ctx, dbq.SeedWarehouseParams{TenantID: tx.Tenant, ID: core.NewID(), Now: now, Actor: actor, StoreID: store}); err != nil {
		return owner, core.DBErr(err)
	}
	return owner, nil
}

// SyncPermissions keeps the permission table in step with the catalog, at every start
func SyncPermissions(ctx context.Context, app *core.App) error {
	tx, err := core.Begin(ctx, app, "", uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	codes := []string{}
	for _, p := range catalog.Permissions {
		if err := q.UpsertPermission(tx.Ctx(), dbq.UpsertPermissionParams{Code: p.Code, Module: p.Module,
			Description: p.Description}); err != nil {
			return core.DBErr(err)
		}
		codes = append(codes, p.Code)
	}
	if err := q.DeleteOtherPermissions(tx.Ctx(), codes); err != nil {
		return core.DBErr(err)
	}
	return tx.Commit()
}
