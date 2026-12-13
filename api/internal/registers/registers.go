// Package registers is the registers of the catalog (03 §5): stores, units, brands with
// their models, colors, the warehouses of the stores (03 §6), product categories, payment
// methods and terms, partners and products.
package registers

import (
	"context"
	"fmt"
	"slices"

	"github.com/google/uuid"

	"decisao/internal/billing"
	"decisao/internal/core"
)

var name = core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)).As(core.Upper)

var Store = core.Spec{
	Entity:     "Store",
	Table:      "store",
	Permission: "stores",
	Fields: []core.Field{
		name,
		// Optional; checked by the hooks and kept without punctuation
		core.F("cnpj", "cnpj", core.Text).As(core.CNPJ),
		// Free text printed on the service orders and the quotes, e.g. "Seg a sex 8h às 18h"
		core.F("openingHours", "opening_hours", core.Text).With(core.Max(500)),
		core.F("stateRegistration", "state_registration", core.Text).With(core.Max(30)),
		core.F("email", "email", core.Text).With(core.Email, core.Max(255)).As(core.EmailTransform),
		core.F("phone", "phone", core.Text).With(core.Max(20)),
		// The address of the store, printed on its documents instead of the company's
		core.F("zipCode", "zip_code", core.Text).With(core.PatternMsg("[0-9]{8}", "CEP deve ter 8 dígitos.")).As(core.DigitsTransform),
		core.F("street", "street", core.Text).With(core.Max(255)),
		core.F("number", "number", core.Text).With(core.Max(20)),
		core.F("complement", "complement", core.Text).With(core.Max(255)),
		core.F("district", "district", core.Text).With(core.Max(255)),
		core.F("city", "city", core.Text).With(core.Max(255)),
		core.F("cityIbgeCode", "city_ibge_code", core.Text).With(core.Pattern("[0-9]{7}")),
		core.F("state", "state", core.Text).With(core.PatternMsg(states, "UF inválida.")).As(core.TrimUpper),
		// The photo of the store, set by PUT/DELETE /{id}/image
		core.F("imagePath", "image_path", core.Text).In(core.Hidden),
		// One per company at most: marking a store takes the mark off the other
		core.F("isHeadquarters", "is_headquarters", core.Bool).Value(false),
	},
	Search: []string{"name", "cnpj", "city"},
	Hooks:  storeHooks{},
}

type storeHooks struct{ core.NoHooks }

// A branch may have its own CNPJ; when given, it must be valid (numeric or alphanumeric). The
// headquarters is one: a store marked as it takes the mark off the one that had it
func (storeHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	// A PUT without the mark (a client older than it) keeps it
	if _, given := record.Body["isHeadquarters"]; !given && existing != nil {
		record.Set("isHeadquarters", existing.Get("isHeadquarters"))
	}
	if cnpj, ok := record.Text("cnpj"); ok && !core.IsValidCNPJ(cnpj) {
		return core.Invalid("cnpj", "CNPJ inválido.")
	}
	if headquarters, _ := record.Get("isHeadquarters").(bool); headquarters {
		if record.ID == nil {
			id := core.NewID()
			record.ID = &id
		}
		if err := tx.X("update store set is_headquarters = false where tenant_id = $1 and is_headquarters and id <> $2",
			tx.Tenant, record.Id()); err != nil {
			return err
		}
	}
	return nil
}

func (storeHooks) Present(ctx context.Context, app *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
	path := record.Get("imagePath")
	view.Set("imageUrl", app.Images.URLOf(ctx, path))
	view.Set("imageThumbUrl", app.Images.ThumbnailURLOf(ctx, path))
	return nil
}

// A new or restored store must fit the plan (10 §3.3), and gets its default warehouse (04 §4)
// when it has none
func (storeHooks) AfterCreate(tx *core.Tx, store *core.Record) error {
	if err := billing.CheckStores(tx); err != nil {
		return err
	}
	var any bool
	if err := tx.Row("select exists (select 1 from warehouse where tenant_id = $1 and store_id = $2)", tx.Tenant, store.Id()).Scan(&any); err != nil {
		return core.DBErr(err)
	}
	if any {
		return nil
	}
	code, err := nextWarehouseCode(tx)
	if err != nil {
		return err
	}
	warehouse := core.EmptyRecord(&Warehouse)
	warehouse.Set("storeId", store.Id())
	warehouse.Set("code", code)
	warehouse.Set("name", "Principal")
	warehouse.Set("isDefault", true)
	return core.Insert(tx, warehouse)
}

// The warehouses go with the store, when they never had stock (the FKs keep the others: 409)
func (storeHooks) BeforeDelete(tx *core.Tx, store *core.Record) error {
	ids, err := uuids(tx, "select id from warehouse where tenant_id = $1 and store_id = $2 order by id", tx.Tenant, store.Id())
	if err != nil {
		return err
	}
	for _, id := range ids {
		warehouse, err := core.Find(tx.Ctx(), tx, &Warehouse, id, true)
		if err != nil {
			return err
		}
		if warehouse != nil {
			if err := core.Delete(tx, warehouse); err != nil {
				return err
			}
		}
	}
	return nil
}

func uuids(tx *core.Tx, sql string, args ...any) ([]uuid.UUID, error) {
	rows, err := tx.Query(tx.Ctx(), sql, args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	var list []uuid.UUID
	for rows.Next() {
		var id uuid.UUID
		if err := rows.Scan(&id); err != nil {
			return nil, core.DBErr(err)
		}
		list = append(list, id)
	}
	return list, core.DBErr(rows.Err())
}

// D01, D02, ...: the first code no warehouse of the company uses
func nextWarehouseCode(tx *core.Tx) (string, error) {
	rows, err := tx.Query(tx.Ctx(), "select code from warehouse where tenant_id = $1", tx.Tenant)
	if err != nil {
		return "", core.DBErr(err)
	}
	var used []string
	for rows.Next() {
		var code string
		if err := rows.Scan(&code); err != nil {
			rows.Close()
			return "", core.DBErr(err)
		}
		used = append(used, code)
	}
	rows.Close()
	for n := 1; ; n++ {
		if code := fmt.Sprintf("D%02d", n); !slices.Contains(used, code) {
			return code, nil
		}
	}
}

var Unit = core.Spec{
	Entity:     "Unit",
	Table:      "unit",
	Permission: "units",
	Fields: []core.Field{
		// 'UN', 'KG': kept in upper case
		core.F("code", "code", core.Text).With(core.NotBlank, core.Max(10)).As(core.TrimUpper),
		core.F("description", "description", core.Text).With(core.NotBlank, core.Max(255)),
		// Decimal places of the quantities in this unit
		core.F("decimals", "decimals", core.SmallInt).With(core.Min(0), core.MaxValue(4)).Value(0),
	},
	Search: []string{"code", "description"},
	Hooks:  core.NoHooks{},
}

var Brand = core.Spec{
	Entity:     "Brand",
	Table:      "brand",
	Permission: "brands",
	Fields:     []core.Field{name},
	Children: []core.Child{{Name: "models", Table: "brand_model", ParentColumn: "brand_id", Order: "id",
		Fields: []core.Field{name}}},
	Hooks: core.NoHooks{},
}

var Color = core.Spec{
	Entity:     "Color",
	Table:      "color",
	Permission: "colors",
	Fields: []core.Field{
		name,
		// #rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it
		core.F("rgb", "rgb", core.Text).With(core.Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})")),
	},
	Hooks: core.NoHooks{},
}

var Warehouse = core.Spec{
	Entity:     "Warehouse",
	Table:      "warehouse",
	Permission: "warehouses",
	Fields: []core.Field{
		core.F("storeId", "store_id", core.UUID).With(core.NotNull),
		// Kept in upper case
		core.F("code", "code", core.Text).With(core.NotBlank, core.Max(20)).As(core.TrimUpper),
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		// Setting a default unsets the previous one of the store
		core.F("isDefault", "is_default", core.Bool).Value(false),
		// Sales may take from it
		core.F("allowSale", "allow_sale", core.Bool).Value(true),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"code", "name"},
	Hooks:  warehouseHooks{},
}

type warehouseHooks struct{ core.NoHooks }

// The store exists; a new default replaces the previous one of the store
func (warehouseHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	store, _ := record.UUIDOf("storeId")
	found, err := core.Exists(tx.Ctx(), tx, &Store, store)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	if existing != nil && existing.Bool("isDefault") && !record.Bool("isDefault") {
		return core.Invalid("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.")
	}
	if record.Bool("isDefault") {
		self := uuid.Nil
		if record.ID != nil {
			self = *record.ID
		}
		others, err := uuids(tx, "select id from warehouse where tenant_id = $1 and store_id = $2 and is_default and id <> $3", tx.Tenant, store, self)
		if err != nil {
			return err
		}
		for _, id := range others {
			other, err := core.Find(tx.Ctx(), tx, &Warehouse, id, true)
			if err != nil {
				return err
			}
			if other != nil {
				unset := other.Clone()
				unset.Set("isDefault", false)
				if err := core.Update(tx, other, unset); err != nil {
					return err
				}
			}
		}
	}
	return nil
}

// Never the default, nor one with stock; one with movements is kept by the FKs (409)
func (warehouseHooks) BeforeDelete(tx *core.Tx, record *core.Record) error {
	if record.Bool("isDefault") {
		return core.Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.")
	}
	var stocked bool
	if err := tx.Row("select exists (select 1 from stock_balance where tenant_id = $1 and warehouse_id = $2 and quantity <> 0)",
		tx.Tenant, record.Id()).Scan(&stocked); err != nil {
		return core.DBErr(err)
	}
	if stocked {
		return core.Conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.")
	}
	return nil
}

// Routes adds the registers
func Routes(app *core.App, e *core.Router) {
	stores := e.Group("/v1/stores")
	imageRoutes(app, stores, &Store, "stores")
	core.Routes(app, stores, &Store)
	core.Routes(app, e.Group("/v1/units"), &Unit)
	core.Routes(app, e.Group("/v1/brands"), &Brand)
	core.Routes(app, e.Group("/v1/colors"), &Color)
	core.Routes(app, e.Group("/v1/warehouses"), &Warehouse)
	catalogRoutes(app, e)
	partnerRoutes(app, e)
	productRoutes(app, e)
}
