package core

import (
	"context"
	"encoding/json"

	"github.com/shopspring/decimal"
)

// CompanySettings are the choices of a company that change the rules (02 §11, 04 §3),
// kept in company.settings (JSONB). A key the company never set takes its default, so a
// company of before the settings behaves as before.
type CompanySettings struct {
	// Above it, a discount needs sales.discount_override (04 §11.1)
	MaxDiscountPercentWithoutApproval decimal.Decimal `json:"maxDiscountPercentWithoutApproval"`
	// The validity of a quote, from its issue date
	QuoteValidityDays int `json:"quoteValidityDays"`
	// The warranty of a new service order
	DefaultWarrantyDays int `json:"defaultWarrantyDays"`
}

// DefaultCompanySettings are the values of a company that set nothing (the constants of
// before the settings)
func DefaultCompanySettings() CompanySettings {
	return CompanySettings{MaxDiscountPercentWithoutApproval: decimal.NewFromInt(10), QuoteValidityDays: 15,
		DefaultWarrantyDays: 90}
}

// storedSettings is the JSON of the column: pointers, so a missing key keeps the default
type storedSettings struct {
	MaxDiscountPercentWithoutApproval *decimal.Decimal `json:"maxDiscountPercentWithoutApproval"`
	QuoteValidityDays                 *int             `json:"quoteValidityDays"`
	DefaultWarrantyDays               *int             `json:"defaultWarrantyDays"`
}

// ParseCompanySettings reads the column over the defaults; what does not parse is ignored
func ParseCompanySettings(raw []byte) CompanySettings {
	s := DefaultCompanySettings()
	var stored storedSettings
	if len(raw) == 0 || json.Unmarshal(raw, &stored) != nil {
		return s
	}
	if v := stored.MaxDiscountPercentWithoutApproval; v != nil && !v.IsNegative() && !v.GreaterThan(decimal.NewFromInt(100)) {
		s.MaxDiscountPercentWithoutApproval = *v
	}
	if v := stored.QuoteValidityDays; v != nil && *v >= 1 && *v <= 365 {
		s.QuoteValidityDays = *v
	}
	if v := stored.DefaultWarrantyDays; v != nil && *v >= 0 && *v <= 3650 {
		s.DefaultWarrantyDays = *v
	}
	return s
}

// LoadCompanySettings reads the settings of the company of q (company is a global table, so
// it reads in any context)
func LoadCompanySettings(ctx context.Context, q Querier, tenant string) (CompanySettings, error) {
	var raw []byte
	err := q.QueryRow(ctx, "select settings from company where id = $1", tenant).Scan(&raw)
	if IsNoRows(err) {
		return DefaultCompanySettings(), nil
	}
	if err != nil {
		return CompanySettings{}, DBErr(err)
	}
	return ParseCompanySettings(raw), nil
}

// View is the settings as the API answers them
func (s CompanySettings) View() *Object {
	return Obj("maxDiscountPercentWithoutApproval", s.MaxDiscountPercentWithoutApproval.StringFixed(2),
		"quoteValidityDays", s.QuoteValidityDays, "defaultWarrantyDays", s.DefaultWarrantyDays)
}

// JSON is the settings as the column keeps them
func (s CompanySettings) JSON() []byte {
	return Marshal(storedSettings{MaxDiscountPercentWithoutApproval: &s.MaxDiscountPercentWithoutApproval,
		QuoteValidityDays: &s.QuoteValidityDays, DefaultWarrantyDays: &s.DefaultWarrantyDays})
}
