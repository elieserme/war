package auth

import (
	"context"
	"net/url"
	"slices"
	"strings"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The company of the token (04 §3): its registration data, read with company.read and edited
// with company.update. The CNPJ is the tenant and is never edited here (a change of CNPJ is a
// new company); the logo has routes of its own (putLogo, deleteLogo).

type companyRequest struct {
	LegalName         *string `json:"legalName"`
	TradeName         *string `json:"tradeName"`
	TaxRegime         *string `json:"taxRegime"`
	StateRegistration *string `json:"stateRegistration"`
	Email             *string `json:"email"`
	Phone             *string `json:"phone"`
	ZipCode           *string `json:"zipCode"`
	Street            *string `json:"street"`
	Number            *string `json:"number"`
	Complement        *string `json:"complement"`
	District          *string `json:"district"`
	City              *string `json:"city"`
	CityIbgeCode      *string `json:"cityIbgeCode"`
	State             *string `json:"state"`

	// The inscrição municipal, of the NFS-e (11 §3)
	MunicipalRegistration *string `json:"municipalRegistration"`
	// The main CNAE, 7 digits (the mask is taken out)
	Cnae *string `json:"cnae"`
	// The site; without a scheme it gets https://
	Website *string `json:"website"`
}

func (h *handlers) companyDetailView(ctx context.Context, c *dbq.CompanyDetailRow) *core.Object {
	images := h.app.Images
	return core.Obj("id", c.ID, "cnpj", c.ID, "legalName", c.LegalName, "tradeName", c.TradeName,
		"taxRegime", c.TaxRegime, "stateRegistration", c.StateRegistration,
		"municipalRegistration", c.MunicipalRegistration, "cnae", c.Cnae, "website", c.Website, "email", c.Email, "phone", c.Phone,
		"zipCode", c.ZipCode, "street", c.Street, "number", c.Number, "complement", c.Complement,
		"district", c.District, "city", c.City, "cityIbgeCode", c.CityIbgeCode, "state", c.State,
		"logoUrl", images.URL(ctx, c.LogoPath), "logoThumbUrl", images.ThumbnailURL(ctx, c.LogoPath),
		"createdAt", c.CreatedAt)
}

// company answers the company of the tenant
func (h *handlers) companyDetail(c fiber.Ctx, tenant string) error {
	ctx := c.Context()
	var row dbq.CompanyDetailRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		var err error
		row, err = dbq.New(db).CompanyDetail(ctx, tenant)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	return core.OK(c, h.companyDetailView(ctx, &row))
}

// getCompany is GET /v1/companies/current
func (h *handlers) getCompany(c fiber.Ctx) error {
	_, tenant, err := h.app.Start(c, "company.read")
	if err != nil {
		return err
	}
	return h.companyDetail(c, tenant)
}

// trimmed is the text without the spaces around it, nil when blank
func trimmed(p *string) *string {
	if p == nil {
		return nil
	}
	s := strings.TrimSpace(*p)
	if s == "" {
		return nil
	}
	return &s
}

// siteOf is the site with its scheme (https:// when typed without one); false when it is not
// an http(s) address with a host name
func siteOf(p *string) (*string, bool) {
	if p == nil {
		return nil, true
	}
	site := *p
	lower := strings.ToLower(site)
	if !strings.HasPrefix(lower, "http://") && !strings.HasPrefix(lower, "https://") {
		site = "https://" + site
	}
	u, err := url.Parse(site)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || !strings.Contains(u.Hostname(), ".") ||
		u.User != nil || len(site) > 255 {
		return nil, false
	}
	return &site, true
}

// putCompany is PUT /v1/companies/current: the whole registration (a field left out is
// emptied), answered as GET answers it
func (h *handlers) putCompany(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r companyRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	tenant, err := caller.Allow("company.update")
	if err != nil {
		return err
	}
	email := trimmed(r.Email)
	if email != nil {
		*email = core.NormalizeEmail(*email)
	}
	var e core.Errors
	core.Check(&e, "legalName", text(r.LegalName), notBlank255)
	core.Check(&e, "tradeName", text(r.TradeName), notBlank255)
	core.Check(&e, "stateRegistration", text(r.StateRegistration), max255)
	core.Check(&e, "municipalRegistration", text(r.MunicipalRegistration), []core.Rule{core.Max(50)})
	core.Check(&e, "email", text(email), []core.Rule{core.Email, core.Max(255)})
	core.Check(&e, "phone", text(r.Phone), max30)
	for _, f := range []struct {
		name  string
		value *string
		size  int
	}{{"zipCode", r.ZipCode, 8}, {"street", r.Street, 255}, {"number", r.Number, 255},
		{"complement", r.Complement, 255}, {"district", r.District, 255}, {"city", r.City, 255},
		{"cityIbgeCode", r.CityIbgeCode, 7}, {"state", r.State, 2}} {
		core.Check(&e, f.name, text(f.value), []core.Rule{core.Max(f.size)})
	}
	taxRegime := "simples_nacional"
	if r.TaxRegime != nil {
		taxRegime = *r.TaxRegime
	}
	if !slices.Contains(taxRegimes, taxRegime) {
		e.Add("taxRegime", "Regime tributário inválido.")
	}
	cnae := trimmed(r.Cnae)
	if cnae != nil {
		*cnae = strings.NewReplacer(".", "", "-", "", "/", "", " ", "").Replace(*cnae)
		if len(*cnae) != 7 || strings.Trim(*cnae, "0123456789") != "" {
			e.Add("cnae", "Informe o CNAE com 7 dígitos (4751-2/01).")
		}
	}
	website, ok := siteOf(trimmed(r.Website))
	if !ok {
		e.Add("website", "Informe um endereço válido (ex.: loja.com.br), com até 255 caracteres.")
	}
	if err := e.Check(); err != nil {
		return err
	}
	state := trimmed(r.State)
	if state != nil {
		*state = strings.ToUpper(*state)
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	user := caller.UserID
	if err := dbq.New(tx).UpdateCompany(ctx, dbq.UpdateCompanyParams{ID: tenant, Now: &tx.Now, UpdatedBy: &user,
		LegalName: strings.TrimSpace(*r.LegalName), TradeName: strings.TrimSpace(*r.TradeName), TaxRegime: taxRegime,
		StateRegistration: trimmed(r.StateRegistration), MunicipalRegistration: trimmed(r.MunicipalRegistration), Email: email, Phone: trimmed(r.Phone),
		ZipCode: trimmed(r.ZipCode), Street: trimmed(r.Street), Number: trimmed(r.Number),
		Complement: trimmed(r.Complement), District: trimmed(r.District), City: trimmed(r.City),
		CityIbgeCode: trimmed(r.CityIbgeCode), State: state, Cnae: cnae, Website: website}); err != nil {
		return core.DBErr(err)
	}
	// The ACBr API has the company as it was: the next fiscal write sends it again (11 §3)
	if err := tx.X("update fiscal_settings set acbr_synced_at = null where tenant_id = $1", tenant); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.companyDetail(c, tenant)
}
