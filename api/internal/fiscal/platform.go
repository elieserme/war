package fiscal

// The NFS-e of the subscriptions (11 §8): decisao.net issues it to the company when an invoice
// is paid. Its issuer is one row of platform_fiscal_settings (one more empresa of the same ACBr
// account), kept by the operators in Admin › Fiscal with its certificate; the documents are in
// platform_fiscal_document and follow the job of the documents of the companies.

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// platformRoutes adds /v1/platform/fiscal, /v1/platform/fiscal-documents and the issue on the
// invoice (operators), and the files of the NFS-e of an invoice for the company (billing.manage)
func platformRoutes(h *handlers, e *core.Router) {
	g := e.Group("/v1/platform/fiscal")
	g.GET("/settings", h.getPlatformSettings)
	g.PUT("/settings", h.putPlatformSettings)
	g.PUT("/certificate", h.putPlatformCertificate)
	g.DELETE("/certificate", h.deletePlatformCertificate)
	d := e.Group("/v1/platform/fiscal-documents")
	d.GET("", h.listPlatformDocuments)
	d.GET("/:id", h.getPlatformDocument)
	d.POST("/:id/refresh", h.refreshPlatformDocument)
	d.POST("/:id/cancel", h.cancelPlatformDocument)
	d.GET("/:id/pdf", func(c fiber.Ctx) error { return h.platformDocumentFile(c, "pdf") })
	d.GET("/:id/xml", func(c fiber.Ctx) error { return h.platformDocumentFile(c, "xml") })
	e.Group("/v1/platform/invoices").POST("/:id/nfse", h.issueInvoiceNFSe)
	b := e.Group("/v1/billing/invoices")
	b.GET("/:id/nfse/pdf", func(c fiber.Ctx) error { return h.invoiceNFSeFile(c, "pdf") })
	b.GET("/:id/nfse/xml", func(c fiber.Ctx) error { return h.invoiceNFSeFile(c, "xml") })
}

// The description of the service when the settings have none
const defaultPlatformDescription = "Licença de uso do software decisao.net (SaaS)"

// platformSettings is the row of platform_fiscal_settings (the defaults when there is none)
type platformSettings struct {
	CNPJ, LegalName, TradeName, MunicipalRegistration       *string
	TaxRegime                                               string
	Email, Phone                                            *string
	ZipCode, Street, Number, Complement, District, City     *string
	CityIbgeCode, State                                     *string
	NFSeEnabled                                             bool
	NFSeEnvironment                                         string
	NFSeProvider                                            *string
	NFSeCityEnvironments, NFSeCityCredentials               []string
	NFSeNationalCode, NFSeMunicipalCode                     *string
	NFSeISSRate                                             *decimal.Decimal
	NFSeSpecialRegime                                       int16
	NFSeDescription                                         *string
	CertificateSubject, CertificateCNPJ, CertificateIssuer  *string
	CertificateSerial, CertificateThumbprint                *string
	CertificateValidFrom, CertificateValidUntil, UploadedAt *time.Time
	ACBrSyncedAt                                            *time.Time
}

const platformColumns = `cnpj, legal_name, trade_name, municipal_registration, tax_regime, email, phone, zip_code, street,
	number, complement, district, city, city_ibge_code, state, nfse_enabled, nfse_environment, nfse_provider,
	nfse_city_environments, nfse_city_credentials, nfse_national_code, nfse_municipal_code, nfse_iss_rate,
	nfse_special_regime, nfse_description, certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial,
	certificate_thumbprint, certificate_valid_from, certificate_valid_until, certificate_uploaded_at, acbr_synced_at`

func loadPlatform(ctx context.Context, q core.Querier, lock bool) (*platformSettings, error) {
	p := &platformSettings{TaxRegime: "simples_nacional", NFSeEnvironment: Homologation, NFSeCityEnvironments: []string{},
		NFSeCityCredentials: []string{}}
	sql := "select " + platformColumns + " from public.platform_fiscal_settings where id = 1"
	if lock {
		sql += " for update"
	}
	err := q.QueryRow(ctx, sql).Scan(&p.CNPJ, &p.LegalName, &p.TradeName, &p.MunicipalRegistration, &p.TaxRegime, &p.Email,
		&p.Phone, &p.ZipCode, &p.Street, &p.Number, &p.Complement, &p.District, &p.City, &p.CityIbgeCode, &p.State,
		&p.NFSeEnabled, &p.NFSeEnvironment, &p.NFSeProvider, &p.NFSeCityEnvironments, &p.NFSeCityCredentials,
		&p.NFSeNationalCode, &p.NFSeMunicipalCode, &p.NFSeISSRate, &p.NFSeSpecialRegime, &p.NFSeDescription,
		&p.CertificateSubject, &p.CertificateCNPJ, &p.CertificateIssuer, &p.CertificateSerial, &p.CertificateThumbprint,
		&p.CertificateValidFrom, &p.CertificateValidUntil, &p.UploadedAt, &p.ACBrSyncedAt)
	if errors.Is(err, pgx.ErrNoRows) {
		return p, nil
	}
	return p, core.DBErr(err)
}

func savePlatform(tx *core.Tx, p *platformSettings) error {
	return tx.X(`insert into public.platform_fiscal_settings (id, cnpj, legal_name, trade_name, municipal_registration,
			tax_regime, email, phone, zip_code, street, number, complement, district, city, city_ibge_code, state,
			nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
			nfse_description, updated_at, updated_by)
		values (1, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24)
		on conflict (id) do update set cnpj = excluded.cnpj, legal_name = excluded.legal_name, trade_name = excluded.trade_name,
			municipal_registration = excluded.municipal_registration, tax_regime = excluded.tax_regime, email = excluded.email,
			phone = excluded.phone, zip_code = excluded.zip_code, street = excluded.street, number = excluded.number,
			complement = excluded.complement, district = excluded.district, city = excluded.city,
			city_ibge_code = excluded.city_ibge_code, state = excluded.state, nfse_enabled = excluded.nfse_enabled,
			nfse_environment = excluded.nfse_environment, nfse_national_code = excluded.nfse_national_code,
			nfse_municipal_code = excluded.nfse_municipal_code, nfse_iss_rate = excluded.nfse_iss_rate,
			nfse_special_regime = excluded.nfse_special_regime, nfse_description = excluded.nfse_description,
			updated_at = excluded.updated_at, updated_by = excluded.updated_by`,
		p.CNPJ, p.LegalName, p.TradeName, p.MunicipalRegistration, p.TaxRegime, p.Email, p.Phone, p.ZipCode, p.Street,
		p.Number, p.Complement, p.District, p.City, p.CityIbgeCode, p.State, p.NFSeEnabled, p.NFSeEnvironment,
		p.NFSeNationalCode, p.NFSeMunicipalCode, p.NFSeISSRate, p.NFSeSpecialRegime, p.NFSeDescription, tx.Now, tx.Actor)
}

// incomplete is what the ACBr API requires of the issuer and it lacks
func (p *platformSettings) incomplete() []string {
	var list []string
	if str(p.CNPJ) == "" {
		list = append(list, "cnpj")
	}
	if str(p.LegalName) == "" {
		list = append(list, "legalName")
	}
	if str(p.Email) == "" {
		list = append(list, "email")
	}
	for _, v := range []*string{p.Street, p.Number, p.District, p.ZipCode, p.CityIbgeCode, p.State} {
		if str(v) == "" {
			list = append(list, "address")
			break
		}
	}
	return list
}

// missing is what the issuer lacks to issue, in the order the screen shows it
func (p *platformSettings) missing(now time.Time) []string {
	list := p.incomplete()
	if str(p.MunicipalRegistration) == "" {
		list = append(list, "municipalRegistration")
	}
	if str(p.NFSeNationalCode) == "" {
		list = append(list, "nationalCode")
	}
	if p.ACBrSyncedAt != nil && p.NFSeProvider == nil {
		list = append(list, "city")
	}
	// The credentials of a prefecture are not kept for the platform yet: a city that asks
	// them does not issue
	if len(p.NFSeCityCredentials) > 0 {
		list = append(list, "prefectureCredentials")
	}
	switch {
	case p.CertificateValidUntil == nil:
		list = append(list, "certificate")
	case !now.Before(*p.CertificateValidUntil):
		list = append(list, "certificateExpired")
	}
	if list == nil {
		list = []string{}
	}
	return list
}

func (h *handlers) platformView(p *platformSettings) *core.Object {
	now := core.Now()
	var certificate any
	if p.CertificateValidUntil != nil {
		certificate = core.Obj("subject", p.CertificateSubject, "cnpj", p.CertificateCNPJ, "issuer", p.CertificateIssuer,
			"serialNumber", p.CertificateSerial, "thumbprint", p.CertificateThumbprint, "validFrom", p.CertificateValidFrom,
			"validUntil", p.CertificateValidUntil, "daysLeft", daysLeft(*p.CertificateValidUntil, now),
			"expired", !now.Before(*p.CertificateValidUntil), "uploadedAt", p.UploadedAt)
	}
	var iss any
	if p.NFSeISSRate != nil {
		iss = core.Scaled(*p.NFSeISSRate, 2)
	}
	description := str(p.NFSeDescription)
	if description == "" {
		description = defaultPlatformDescription
	}
	return core.Obj("available", h.acbr != nil, "cnpj", p.CNPJ, "legalName", p.LegalName, "tradeName", p.TradeName,
		"municipalRegistration", p.MunicipalRegistration, "taxRegime", p.TaxRegime, "email", p.Email, "phone", p.Phone,
		"address", core.Obj("zipCode", p.ZipCode, "street", p.Street, "number", p.Number, "complement", p.Complement,
			"district", p.District, "city", p.City, "cityIbgeCode", p.CityIbgeCode, "state", p.State),
		"nfse", core.Obj("enabled", p.NFSeEnabled, "environment", p.NFSeEnvironment, "nationalCode", p.NFSeNationalCode,
			"municipalCode", p.NFSeMunicipalCode, "issRate", iss, "specialRegime", p.NFSeSpecialRegime,
			"description", description, "provider", p.NFSeProvider, "cityEnvironments", p.NFSeCityEnvironments,
			"cityCredentials", p.NFSeCityCredentials),
		"certificate", certificate, "syncedAt", p.ACBrSyncedAt, "missing", p.missing(now))
}

// operator is the platform operator of the request
func (h *handlers) operator(c fiber.Ctx) (*core.PlatformCaller, error) {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return nil, err
	}
	return caller, caller.Operator()
}

func (h *handlers) platformAnswer(c fiber.Ctx) error {
	var p *platformSettings
	if err := h.app.DB.Global(c.Context(), func(q core.Querier) error {
		var err error
		p, err = loadPlatform(c.Context(), q, false)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, h.platformView(p))
}

// getPlatformSettings is GET /v1/platform/fiscal/settings
func (h *handlers) getPlatformSettings(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	return h.platformAnswer(c)
}

type platformAddress struct {
	ZipCode      *string `json:"zipCode"`
	Street       *string `json:"street"`
	Number       *string `json:"number"`
	Complement   *string `json:"complement"`
	District     *string `json:"district"`
	City         *string `json:"city"`
	CityIbgeCode *string `json:"cityIbgeCode"`
	State        *string `json:"state"`
}

type platformNFSe struct {
	nfseRequest
	Description *string `json:"description"`
}

type platformRequest struct {
	CNPJ                  *string          `json:"cnpj"`
	LegalName             *string          `json:"legalName"`
	TradeName             *string          `json:"tradeName"`
	MunicipalRegistration *string          `json:"municipalRegistration"`
	TaxRegime             *string          `json:"taxRegime"`
	Email                 *string          `json:"email"`
	Phone                 *string          `json:"phone"`
	Address               *platformAddress `json:"address"`
	NFSe                  *platformNFSe    `json:"nfse"`
	ConfirmProduction     bool             `json:"confirmProduction"`
}

var taxRegimes = []string{"mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"}

// applyPlatform merges the request into the settings (a field left out keeps its value)
func applyPlatform(p *platformSettings, r *platformRequest, e *core.Errors) {
	text := func(path string, v *string, size int, into **string) {
		if v == nil {
			return
		}
		*into = blank(v)
		if *into != nil && core.Length(**into) > size {
			e.Add(path, fmt.Sprintf("Até %d caracteres.", size))
		}
	}
	if r.CNPJ != nil {
		cnpj := core.NormalizeCNPJ(*r.CNPJ)
		switch {
		case !core.IsValidCNPJ(cnpj):
			e.Add("cnpj", "CNPJ inválido.")
		case p.CertificateValidUntil != nil && str(p.CNPJ) != cnpj:
			e.Add("cnpj", "Remova o certificado digital antes de trocar o CNPJ.")
		default:
			p.CNPJ = &cnpj
		}
	}
	text("legalName", r.LegalName, 255, &p.LegalName)
	text("tradeName", r.TradeName, 255, &p.TradeName)
	text("municipalRegistration", r.MunicipalRegistration, 50, &p.MunicipalRegistration)
	if r.TaxRegime != nil {
		found := false
		for _, t := range taxRegimes {
			found = found || t == *r.TaxRegime
		}
		if !found {
			e.Add("taxRegime", "Use "+strings.Join(taxRegimes, ", ")+".")
		} else {
			p.TaxRegime = *r.TaxRegime
		}
	}
	text("email", r.Email, 255, &p.Email)
	if p.Email != nil && r.Email != nil && !strings.Contains(*p.Email, "@") {
		e.Add("email", "E-mail inválido.")
	}
	text("phone", r.Phone, 30, &p.Phone)
	if a := r.Address; a != nil {
		if a.ZipCode != nil {
			p.ZipCode = blank(a.ZipCode)
			if p.ZipCode != nil {
				*p.ZipCode = digits.ReplaceAllString(*p.ZipCode, "")
				if len(*p.ZipCode) != 8 {
					e.Add("address.zipCode", "O CEP tem 8 dígitos.")
				}
			}
		}
		text("address.street", a.Street, 255, &p.Street)
		text("address.number", a.Number, 255, &p.Number)
		text("address.complement", a.Complement, 255, &p.Complement)
		text("address.district", a.District, 255, &p.District)
		text("address.city", a.City, 255, &p.City)
		if a.CityIbgeCode != nil {
			p.CityIbgeCode = blank(a.CityIbgeCode)
			if p.CityIbgeCode != nil && (len(*p.CityIbgeCode) != 7 || digits.MatchString(*p.CityIbgeCode)) {
				e.Add("address.cityIbgeCode", "O código IBGE da cidade tem 7 dígitos.")
			}
		}
		if a.State != nil {
			p.State = blank(a.State)
			if p.State != nil {
				*p.State = strings.ToUpper(*p.State)
				valid := false
				for _, s := range core.States {
					valid = valid || s == *p.State
				}
				if !valid {
					e.Add("address.state", "UF inválida.")
				}
			}
		}
	}
	if n := r.NFSe; n != nil {
		s := &settings{NFSeEnabled: p.NFSeEnabled, NFSeEnvironment: p.NFSeEnvironment, NFSeNationalCode: p.NFSeNationalCode,
			NFSeMunicipalCode: p.NFSeMunicipalCode, NFSeISSRate: p.NFSeISSRate, NFSeSpecialRegime: p.NFSeSpecialRegime}
		apply(s, &settingsRequest{NFSe: &n.nfseRequest}, e)
		p.NFSeEnabled, p.NFSeEnvironment, p.NFSeNationalCode = s.NFSeEnabled, s.NFSeEnvironment, s.NFSeNationalCode
		p.NFSeMunicipalCode, p.NFSeISSRate, p.NFSeSpecialRegime = s.NFSeMunicipalCode, s.NFSeISSRate, s.NFSeSpecialRegime
		text("nfse.description", n.Description, 500, &p.NFSeDescription)
	}
}

// putPlatformSettings is PUT /v1/platform/fiscal/settings: the issuer and its NFS-e; sent to
// the ACBr API once complete
func (h *handlers) putPlatformSettings(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r platformRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	p, err := loadPlatform(ctx, tx, true)
	if err != nil {
		return err
	}
	before := *p
	var e core.Errors
	applyPlatform(p, &r, &e)
	if err := e.Check(); err != nil {
		return err
	}
	if p.NFSeEnvironment == Production && before.NFSeEnvironment != Production && !r.ConfirmProduction {
		return core.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.")
	}
	if err := savePlatform(tx, p); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "fiscal.settings_updated", "platform_fiscal_settings", "1",
		map[string]any{"nfseEnabled": p.NFSeEnabled, "environment": p.NFSeEnvironment}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if err := h.syncPlatform(ctx, caller.AccountID); err != nil && !errors.Is(err, errIncomplete) {
		return err
	}
	return h.platformAnswer(c)
}

// syncPlatform sends the issuer and its NFS-e configuration to the ACBr API
func (h *handlers) syncPlatform(ctx context.Context, actor uuid.UUID) error {
	var p *platformSettings
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		var err error
		p, err = loadPlatform(ctx, q, false)
		return err
	}); err != nil {
		return err
	}
	if len(p.incomplete()) > 0 {
		return errIncomplete
	}
	cnpj := *p.CNPJ
	empresa := &Empresa{CNPJ: cnpj, MunicipalRegistration: str(p.MunicipalRegistration), LegalName: *p.LegalName,
		TradeName: str(p.TradeName), Phone: digits.ReplaceAllString(str(p.Phone), ""), Email: *p.Email,
		Address: Address{Street: str(p.Street), Number: str(p.Number), Complement: str(p.Complement), District: str(p.District),
			CityCode: str(p.CityIbgeCode), City: str(p.City), State: str(p.State), Country: "1058", CountryNm: "Brasil",
			ZipCode: str(p.ZipCode)}}
	if err := h.acbr.SaveEmpresa(ctx, empresa); err != nil {
		return Problem(err)
	}
	var provider *string
	environments, credentials := []string{}, []string{}
	city, err := h.acbr.City(ctx, str(p.CityIbgeCode))
	switch {
	case errors.Is(err, ErrCityNotServed):
	case err != nil:
		return Problem(err)
	default:
		provider, environments, credentials = &city.Provider, city.Environments, city.Credentials
		config := &ConfigNFSe{RegTrib: regTrib(p.TaxRegime, p.NFSeSpecialRegime), AutoNumber: true, Environment: p.NFSeEnvironment}
		if err := h.acbr.ConfigureNFSe(ctx, cnpj, config); err != nil {
			return Problem(err)
		}
	}
	tx, err := core.Begin(ctx, h.app, "", actor)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := tx.X(`update public.platform_fiscal_settings set acbr_synced_at = $1, nfse_provider = $2,
		nfse_city_environments = $3, nfse_city_credentials = $4 where id = 1`, tx.Now, provider, environments, credentials); err != nil {
		return err
	}
	return tx.Commit()
}

// putPlatformCertificate is PUT /v1/platform/fiscal/certificate: multipart with file (the A1
// of decisao.net) and password, as PUT /v1/fiscal/certificate
func (h *handlers) putPlatformCertificate(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	data, fields, err := core.Upload(c)
	if err != nil {
		var p *core.Problem
		if errors.As(err, &p) && p.Errors["file"] != nil {
			return core.Invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.")
		}
		return err
	}
	var e core.Errors
	if len(data) == 0 || len(data) > maxCertificate || data[0] != 0x30 {
		e.Add("file", "Envie o certificado A1 (.pfx ou .p12, até 64 KB).")
	}
	password := fields["password"]
	if password == "" {
		e.Add("password", "Informe a senha do certificado.")
	} else if len(password) > 255 {
		e.Add("password", "Até 255 caracteres.")
	}
	if err := e.Check(); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	var p *platformSettings
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		p, err = loadPlatform(ctx, q, false)
		return err
	}); err != nil {
		return err
	}
	if p.ACBrSyncedAt == nil {
		if err := h.syncPlatform(ctx, caller.AccountID); errors.Is(err, errIncomplete) {
			return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_company_incomplete", "Emitente incompleto",
				"Preencha o CNPJ, a razão social, o e-mail e o endereço completo do emitente antes do certificado.")
		} else if err != nil {
			return err
		}
	}
	cnpj := str(p.CNPJ)
	certificate, err := h.acbr.PutCertificate(ctx, cnpj, data, password)
	if err != nil {
		var a *acbrError
		if errors.As(err, &a) && a.status >= 400 && a.status < 500 && a.status != 402 && a.status != 429 {
			return core.NewProblem(http.StatusUnprocessableEntity, "certificate_invalid", "Certificado recusado",
				"A ACBr API recusou o certificado: confira o arquivo e a senha. ("+a.message+")")
		}
		return Problem(err)
	}
	now := core.Now()
	owner := notCNPJ.ReplaceAllString(strings.ToUpper(certificate.CNPJ), "")
	var refused string
	switch {
	case len(owner) != 14 || owner[:8] != cnpj[:8]:
		refused = fmt.Sprintf("O certificado é de outro CPF/CNPJ (%s). Envie o certificado A1 de %s.", owner, cnpj)
	case !now.Before(certificate.ValidUntil):
		refused = "O certificado venceu em " + certificate.ValidUntil.In(brt).Format("02/01/2006") + ". Envie um certificado válido."
	}
	tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if refused != "" {
		if err := h.acbr.DeleteCertificate(ctx, cnpj); err != nil {
			return Problem(err)
		}
		if err := clearPlatformCertificate(tx); err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return core.Invalid("file", refused)
	}
	if err := tx.X(`update public.platform_fiscal_settings set certificate_subject = $1, certificate_cnpj = $2,
		certificate_issuer = $3, certificate_serial = $4, certificate_thumbprint = $5, certificate_valid_from = $6,
		certificate_valid_until = $7, certificate_uploaded_at = $8, certificate_uploaded_by = $9, updated_at = $8,
		updated_by = $9 where id = 1`, limit(certificate.Subject, 500), owner, limit(certificate.Issuer, 500),
		limit(certificate.Serial, 100), limit(certificate.Thumbprint, 100), certificate.ValidFrom, certificate.ValidUntil,
		tx.Now, caller.AccountID); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "fiscal.certificate_uploaded", "platform_fiscal_settings", "1",
		map[string]any{"validUntil": certificate.ValidUntil, "serialNumber": limit(certificate.Serial, 100)}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.platformAnswer(c)
}

func clearPlatformCertificate(tx *core.Tx) error {
	return tx.X(`update public.platform_fiscal_settings set certificate_subject = null, certificate_cnpj = null,
		certificate_issuer = null, certificate_serial = null, certificate_thumbprint = null, certificate_valid_from = null,
		certificate_valid_until = null, certificate_uploaded_at = null, certificate_uploaded_by = null, updated_at = $1,
		updated_by = $2 where id = 1`, tx.Now, tx.Actor)
}

// deletePlatformCertificate is DELETE /v1/platform/fiscal/certificate
func (h *handlers) deletePlatformCertificate(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	var p *platformSettings
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		p, err = loadPlatform(ctx, q, false)
		return err
	}); err != nil {
		return err
	}
	if p.CNPJ != nil && p.ACBrSyncedAt != nil {
		if err := h.acbr.DeleteCertificate(ctx, *p.CNPJ); err != nil && !IsNotFound(err) {
			return Problem(err)
		}
	}
	tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := clearPlatformCertificate(tx); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "fiscal.certificate_removed", "platform_fiscal_settings", "1", nil); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// ---- the NFS-e of an invoice

// platformMissing are the codes of missing that stop the NFS-e of an invoice
var platformMissing = map[string]string{
	"cnpj": "o CNPJ", "legalName": "a razão social", "email": "o e-mail", "address": "o endereço completo",
	"municipalRegistration": "a inscrição municipal", "nationalCode": "o código de tributação nacional do serviço",
	"city": "uma cidade atendida pela emissão", "prefectureCredentials": "uma cidade que não peça as credenciais da prefeitura",
	"certificate": "o certificado digital", "certificateExpired": "um certificado digital dentro da validade",
}

// paidInvoice is what the NFS-e of an invoice needs of it and of its company
type paidInvoice struct {
	ID                     uuid.UUID
	Number                 int64
	CompanyID, CompanyName string
	PlanName               string
	PeriodStart, PeriodEnd time.Time
	Status                 string
	Paid                   decimal.Decimal
	PaidAt                 *time.Time
	LegalName, Email       *string
	Phone, IM              *string
	ZipCode, Street        *string
	Number2, Complement    *string
	District, IBGE         *string
}

func loadPaidInvoice(ctx context.Context, q core.Querier, id uuid.UUID, lock bool) (*paidInvoice, error) {
	sql := `select i.id, i.number, i.company_id, i.company_name, coalesce((select p.name from public.plan p where p.id = i.plan_id), ''),
		i.period_start, i.period_end, i.status, coalesce(i.paid_amount, i.total), i.paid_at, c.legal_name,
		coalesce(nullif(c.email, ''), (select u.email from public.user_company uc join public.custom_user u on u.id = uc.user_id
			where uc.company_id = i.company_id and uc.status = 'active' and 'owner' = any(uc.roles) order by u.email limit 1)),
		c.phone, c.municipal_registration, c.zip_code, c.street, c.number, c.complement, c.district, c.city_ibge_code
		from public.invoice i left join public.company c on c.id = i.company_id where i.id = $1`
	if lock {
		sql += " for update of i"
	}
	var v paidInvoice
	err := q.QueryRow(ctx, sql, id).Scan(&v.ID, &v.Number, &v.CompanyID, &v.CompanyName, &v.PlanName, &v.PeriodStart,
		&v.PeriodEnd, &v.Status, &v.Paid, &v.PaidAt, &v.LegalName, &v.Email, &v.Phone, &v.IM, &v.ZipCode, &v.Street,
		&v.Number2, &v.Complement, &v.District, &v.IBGE)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	return &v, core.DBErr(err)
}

// invoiceDPS is the body of POST /nfse/dps for the invoice: decisao.net the prestador, the
// company the tomador, the paid amount the service
func invoiceDPS(id uuid.UUID, p *platformSettings, v *paidInvoice, now time.Time) map[string]any {
	description := str(p.NFSeDescription)
	if description == "" {
		description = defaultPlatformDescription
	}
	end := v.PeriodEnd.Add(-time.Second)
	text := fmt.Sprintf("%s\nAssinatura decisao.net, plano %s, período de %s a %s\nFatura %d", description, v.PlanName,
		v.PeriodStart.In(brt).Format("02/01/2006"), end.In(brt).Format("02/01/2006"), v.Number)
	competence := now
	if v.PaidAt != nil {
		competence = *v.PaidAt
	}
	tribMun := map[string]any{"tribISSQN": 1, "tpRetISSQN": 1}
	if p.NFSeISSRate != nil {
		tribMun["pAliq"] = json.Number(p.NFSeISSRate.String())
	}
	cServ := map[string]any{"cTribNac": str(p.NFSeNationalCode), "xDescServ": limit(text, 2000)}
	if p.NFSeMunicipalCode != nil {
		cServ["cTribMun"] = *p.NFSeMunicipalCode
	}
	prest := map[string]any{"CNPJ": str(p.CNPJ)}
	if p.NFSeSpecialRegime != 0 {
		prest["regTrib"] = map[string]any{"regEspTrib": p.NFSeSpecialRegime}
	}
	name := v.CompanyName
	if v.LegalName != nil && *v.LegalName != "" {
		name = *v.LegalName
	}
	toma := map[string]any{"CNPJ": v.CompanyID, "xNome": limit(name, 300)}
	if email := strings.TrimSpace(str(v.Email)); email != "" && core.Length(email) <= 80 {
		toma["email"] = email
	}
	if phone := digits.ReplaceAllString(str(v.Phone), ""); len(phone) >= 10 {
		toma["fone"] = phone
	}
	if im := strings.TrimSpace(str(v.IM)); im != "" && core.Length(im) <= 15 {
		toma["IM"] = im
	}
	if str(v.IBGE) != "" && str(v.Street) != "" {
		number := strings.TrimSpace(str(v.Number2))
		if number == "" {
			number = "S/N"
		}
		address := map[string]any{"endNac": map[string]any{"cMun": str(v.IBGE), "CEP": digits.ReplaceAllString(str(v.ZipCode), "")},
			"xLgr": limit(str(v.Street), 255), "nro": limit(number, 60)}
		if c := strings.TrimSpace(str(v.Complement)); c != "" {
			address["xCpl"] = limit(c, 156)
		}
		if d := strings.TrimSpace(str(v.District)); d != "" {
			address["xBairro"] = limit(d, 60)
		}
		toma["end"] = address
	}
	inf := map[string]any{
		"dhEmi":   now.In(brt).Format("2006-01-02T15:04:05-07:00"),
		"dCompet": competence.In(brt).Format("2006-01-02"),
		"prest":   prest,
		"toma":    toma,
		"serv": map[string]any{
			"locPrest":  map[string]any{"cLocPrestacao": str(p.CityIbgeCode)},
			"cServ":     cServ,
			"infoCompl": map[string]any{"xPed": fmt.Sprintf("Fatura %d", v.Number)},
		},
		"valores": map[string]any{
			"vServPrest": map[string]any{"vServ": money(v.Paid)},
			"trib":       map[string]any{"tribMun": tribMun, "totTrib": map[string]any{"indTotTrib": 0}},
		},
	}
	provider := "padrao"
	if s := strings.ToLower(str(p.NFSeProvider)); s == "nacional" || s == "padraonacional" {
		provider = "nacional"
	}
	return map[string]any{"provedor": provider, "ambiente": p.NFSeEnvironment, "referencia": id.String(), "infDPS": inf}
}

var errInvoiceIssued = errors.New("the invoice has its NFS-e")

// queue writes the pending NFS-e of the paid invoice, in the transaction (the job sends it)
func queue(tx *core.Tx, p *platformSettings, v *paidInvoice, id uuid.UUID) error {
	var live bool
	if err := tx.QueryRow(tx.Ctx(), `select exists (select 1 from public.platform_fiscal_document where invoice_id = $1
		and status in ('pending', 'authorized', 'cancelling'))`, v.ID).Scan(&live); err != nil {
		return core.DBErr(err)
	}
	if live {
		return errInvoiceIssued
	}
	body, err := json.Marshal(invoiceDPS(id, p, v, tx.Now))
	if err != nil {
		return err
	}
	name := v.CompanyName
	if v.LegalName != nil && *v.LegalName != "" {
		name = *v.LegalName
	}
	var actor *uuid.UUID
	if tx.Actor != uuid.Nil {
		actor = &tx.Actor
	}
	return tx.X(`insert into public.platform_fiscal_document (id, company_id, invoice_id, invoice_number, kind, environment,
		status, customer_name, amount, request, next_check_at, created_at, created_by, updated_at, updated_by)
		values ($1, $2, $3, $4, 'nfse', $5, 'pending', $6, $7, $8, $9, $9, $10, $9, $10)`,
		id, v.CompanyID, v.ID, v.Number, p.NFSeEnvironment, limit(name, 300), v.Paid, body, tx.Now, actor)
}

// QueueInvoiceNFSe is called by billing when an invoice is paid: its NFS-e is written pending,
// in the same transaction, when the emission of the platform is on and complete. Otherwise
// (or for an invoice paid by the credits) nothing is issued; the operator issues it later.
func QueueInvoiceNFSe(tx *core.Tx, invoice uuid.UUID) error {
	if clientOf(tx.App) == nil {
		return nil
	}
	p, err := loadPlatform(tx.Ctx(), tx, false)
	if err != nil {
		return err
	}
	if !p.NFSeEnabled || len(p.missing(tx.Now)) > 0 {
		return nil
	}
	v, err := loadPaidInvoice(tx.Ctx(), tx, invoice, false)
	if err != nil {
		return err
	}
	if !v.Paid.IsPositive() {
		return nil
	}
	if err := queue(tx, p, v, core.NewID()); err != nil && !errors.Is(err, errInvoiceIssued) {
		return err
	}
	return nil
}

// issueInvoiceNFSe is POST /v1/platform/invoices/{id}/nfse: the NFS-e of a paid invoice,
// by the operator (not issued when it was paid, or again after a rejection). 202.
func (h *handlers) issueInvoiceNFSe(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	docID := core.NewID()
	tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	v, err := loadPaidInvoice(ctx, tx, id, true)
	if err != nil {
		return err
	}
	if v.Status != "paid" {
		return core.Conflict("invoice_not_paid", fmt.Sprintf("A fatura %d não está paga.", v.Number))
	}
	if !v.Paid.IsPositive() {
		return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_no_services", "Fatura sem valor",
			"A fatura foi paga com os créditos: não há valor para a NFS-e.")
	}
	p, err := loadPlatform(ctx, tx, true)
	if err != nil {
		return err
	}
	if !p.NFSeEnabled {
		return notReady("A emissão da NFS-e da plataforma não está ligada em Admin › Fiscal.")
	}
	var lacks []string
	for _, m := range p.missing(tx.Now) {
		lacks = append(lacks, platformMissing[m])
	}
	if len(lacks) > 0 {
		return notReady("Para emitir a NFS-e da plataforma, falta " + strings.Join(lacks, ", ") + ". Complete em Admin › Fiscal.")
	}
	if err := queue(tx, p, v, docID); errors.Is(err, errInvoiceIssued) {
		return core.Conflict("fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento.")
	} else if err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "fiscal.invoice_nfse_issued", "invoice", v.ID.String(),
		map[string]any{"document": docID, "number": v.Number}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	d, err := h.check(ctx, true, v.CompanyID, docID, caller.AccountID, time.Now(), true)
	if err != nil {
		return err
	}
	return core.JSONStatus(c, http.StatusAccepted, d.platformView())
}

// platformView is the view of a document of the platform: the company it was issued to
func (d *document) platformView() *core.Object {
	return d.view().Set("companyId", d.Tenant)
}

func (h *handlers) platformDocument(c fiber.Ctx) (*core.PlatformCaller, *document, error) {
	caller, err := h.operator(c)
	if err != nil {
		return nil, nil, err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return nil, nil, err
	}
	var d *document
	err = h.app.DB.Global(c.Context(), func(q core.Querier) error {
		d, err = loadPlatformDocument(c.Context(), q, "", id, false)
		return err
	})
	return caller, d, err
}

// getPlatformDocument is GET /v1/platform/fiscal-documents/{id}
func (h *handlers) getPlatformDocument(c fiber.Ctx) error {
	_, d, err := h.platformDocument(c)
	if err != nil {
		return err
	}
	return core.OK(c, d.platformView())
}

// refreshPlatformDocument is POST /v1/platform/fiscal-documents/{id}/refresh
func (h *handlers) refreshPlatformDocument(c fiber.Ctx) error {
	caller, d, err := h.platformDocument(c)
	if err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	d, err = h.check(c.Context(), true, d.Tenant, d.ID, caller.AccountID, time.Now(), false)
	if err != nil {
		return err
	}
	return core.OK(c, d.platformView())
}

// cancelPlatformDocument is POST /v1/platform/fiscal-documents/{id}/cancel: { reason, code },
// as the cancellation of a company's (after a refund of the invoice, say)
func (h *handlers) cancelPlatformDocument(c fiber.Ctx) error {
	caller, d, err := h.platformDocument(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r cancelRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	var e core.Errors
	r.Reason = strings.TrimSpace(r.Reason)
	if n := core.Length(r.Reason); n < 15 || n > 255 {
		e.Add("reason", "O motivo tem de 15 a 255 caracteres.")
	}
	code := strings.TrimSpace(str(r.Code))
	if core.Length(code) > 10 {
		e.Add("code", "Até 10 caracteres.")
	}
	if err := e.Check(); err != nil {
		return err
	}
	d, err = h.cancel(c.Context(), d, r.Reason, code, caller.AccountID)
	if err != nil {
		return err
	}
	tx, err := core.Begin(c.Context(), h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := core.PlatformAudit(tx, caller, "fiscal.invoice_nfse_cancelled", "invoice", d.SourceID.String(),
		map[string]any{"document": d.ID, "reason": r.Reason}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, d.platformView())
}

func (h *handlers) platformDocumentFile(c fiber.Ctx, kind string) error {
	caller, d, err := h.platformDocument(c)
	if err != nil {
		return err
	}
	return h.file(c, d, kind, caller.AccountID)
}

// invoiceNFSeFile is GET /v1/billing/invoices/{id}/nfse/pdf (and /xml): the latest authorized
// (or cancelled) NFS-e of the company's invoice
func (h *handlers) invoiceNFSeFile(c fiber.Ctx, kind string) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "billing.manage", "id")
	if err != nil {
		return err
	}
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var docID uuid.UUID
		err := q.QueryRow(ctx, `select id from public.platform_fiscal_document where invoice_id = $1 and company_id = $2
			and status in ('authorized', 'cancelling', 'cancelled') order by created_at desc limit 1`, id, tenant).Scan(&docID)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		d, err = loadPlatformDocument(ctx, q, tenant, docID, false)
		return err
	}); err != nil {
		return err
	}
	return h.file(c, d, kind, caller.UserID)
}

// listPlatformDocuments is GET /v1/platform/fiscal-documents: newest first, by status,
// company and invoice
func (h *handlers) listPlatformDocuments(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	where := []string{"true"}
	var args []any
	add := func(clause string, value any) {
		args = append(args, value)
		where = append(where, strings.ReplaceAll(clause, "?", fmt.Sprintf("$%d", len(args))))
	}
	if v, ok := origin.Param("status"); ok && v != "" {
		found := false
		for _, x := range []string{Pending, Authorized, Rejected, Failed, Cancelling, Cancelled} {
			found = found || x == v
		}
		if !found {
			return core.Invalid("status", "Valor inválido.")
		}
		add("status = ?", v)
	}
	if v, ok := origin.Param("companyId"); ok && v != "" {
		add("company_id = ?", core.NormalizeCNPJ(v))
	}
	invoice, err := origin.UUIDParam("invoiceId")
	if err != nil {
		return err
	}
	if invoice != nil {
		add("invoice_id = ?", *invoice)
	}
	filter := strings.Join(where, " and ")
	items := []any{}
	var total int64
	n := len(args)
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		if err := q.QueryRow(ctx, "select count(*) from public.platform_fiscal_document where "+filter, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+platformDocumentColumns+" from public.platform_fiscal_document where "+filter+
			fmt.Sprintf(" order by created_at desc, id desc limit $%d offset $%d", n+1, n+2), append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			d, err := scanDocument(rows)
			if err != nil {
				return core.DBErr(err)
			}
			d.Platform = true
			items = append(items, d.platformView())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}
