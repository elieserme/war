package auth

import (
	"github.com/gofiber/fiber/v3"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The settings of the company (02 §11, 04 §3): read by any active member, since the clients
// apply them (the discount limit of the POS, the validity of a quote); changed with
// settings.update. A field left out of the PUT keeps its value.

type settingsRequest struct {
	MaxDiscountPercentWithoutApproval *decimal.Decimal `json:"maxDiscountPercentWithoutApproval"`
	QuoteValidityDays                 *int64           `json:"quoteValidityDays"`
	DefaultWarrantyDays               *int64           `json:"defaultWarrantyDays"`
	AllowNegativeStock                *bool            `json:"allowNegativeStock"`
	RequireCashSession                *bool            `json:"requireCashSession"`
}

func (h *handlers) settingsOf(c fiber.Ctx, tenant string) error {
	ctx := c.Context()
	var settings core.CompanySettings
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		var err error
		settings, err = core.LoadCompanySettings(ctx, q, tenant)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, settings.View())
}

// getSettings is GET /v1/companies/current/settings
func (h *handlers) getSettings(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	return h.settingsOf(c, tenant)
}

// putSettings is PUT /v1/companies/current/settings, answered as GET answers it
func (h *handlers) putSettings(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r settingsRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	tenant, err := caller.Allow("settings.update")
	if err != nil {
		return err
	}
	var e core.Errors
	if v := r.MaxDiscountPercentWithoutApproval; v != nil && (v.IsNegative() || v.GreaterThan(decimal.NewFromInt(100)) || !v.Equal(v.Round(2))) {
		e.Add("maxDiscountPercentWithoutApproval", "Informe um percentual de 0 a 100, com até 2 casas.")
	}
	if v := r.QuoteValidityDays; v != nil && (*v < 1 || *v > 365) {
		e.Add("quoteValidityDays", "Informe de 1 a 365 dias.")
	}
	if v := r.DefaultWarrantyDays; v != nil && (*v < 0 || *v > 3650) {
		e.Add("defaultWarrantyDays", "Informe de 0 a 3650 dias.")
	}
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	var raw []byte
	if err := tx.Row("select settings from company where id = $1 for update", tenant).Scan(&raw); err != nil {
		return core.DBErr(err)
	}
	settings := core.ParseCompanySettings(raw)
	if v := r.MaxDiscountPercentWithoutApproval; v != nil {
		settings.MaxDiscountPercentWithoutApproval = *v
	}
	if v := r.QuoteValidityDays; v != nil {
		settings.QuoteValidityDays = int(*v)
	}
	if v := r.DefaultWarrantyDays; v != nil {
		settings.DefaultWarrantyDays = int(*v)
	}
	if v := r.AllowNegativeStock; v != nil {
		settings.AllowNegativeStock = *v
	}
	if v := r.RequireCashSession; v != nil {
		settings.RequireCashSession = *v
	}
	if err := tx.X("update company set settings = $2, updated_at = $3, updated_by = $4 where id = $1",
		tenant, string(settings.JSON()), tx.Now, caller.UserID); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.settingsOf(c, tenant)
}
