package purchases

import (
	"github.com/gofiber/fiber/v3"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/sales"
)

// printOrder is GET /v1/purchase-orders/{id}/print: the data of the printed purchase order
// (04 §11.5, "v1 gera dados para PDF"), for the page the web prints and sends to the supplier:
// the company, the store, the supplier with its address, the order with its items, the payment
// term and the total in words.
func (h handlers) printOrder(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "purchase_orders.read", "id")
	if err != nil {
		return err
	}
	var order *core.Record
	var company, store, supplier, term any
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if order, err = core.Find(ctx, q, &Order, id, false); err != nil {
			return err
		}
		if order == nil {
			return core.NotFound()
		}
		if err := core.RequireVisible(h.app, caller, order); err != nil {
			return err
		}
		if company, err = sales.CompanyParty(ctx, q, tenant); err != nil {
			return err
		}
		if store, err = sales.StoreParty(ctx, q, uuidOf(order.Get("storeId"))); err != nil {
			return err
		}
		if supplier, err = sales.PartnerParty(ctx, q, uuidOf(order.Get("supplierId"))); err != nil {
			return err
		}
		if paymentTerm := uuidOf(order.Get("paymentTermId")); paymentTerm != nil {
			var name string
			err := q.QueryRow(ctx, "select name from payment_term where tenant_id = $1 and id = $2", q.TenantID(), *paymentTerm).Scan(&name)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
			if err == nil {
				term = name
			}
		}
		return nil
	})
	if err != nil {
		return err
	}
	view, err := core.Present(ctx, h.app, caller, order)
	if err != nil {
		return err
	}
	total, _ := order.Get("total").(decimal.Decimal)
	return core.OK(c, core.Obj("company", company, "store", store, "supplier", supplier, "order", view,
		"paymentTerm", term, "totalInWords", sales.InWords(total)))
}
