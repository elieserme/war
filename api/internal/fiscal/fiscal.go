// Package fiscal is the emission of NF-e and NFS-e by the ACBr API (11): the fiscal settings
// of a company, its certificate A1 (kept at the ACBr) and the warnings of its expiry.
package fiscal

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"math"
	"net/http"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/dbq"
	"decisao/internal/util"
)

type handlers struct {
	app  *core.App
	acbr *ACBr
}

// Routes adds /v1/fiscal: fiscal.read sees the settings, fiscal.manage changes them and sends
// the certificate
func Routes(app *core.App, e *core.Router) {
	h := &handlers{app: app, acbr: clientOf(app)}
	g := e.Group("/v1/fiscal")
	g.GET("/settings", h.getSettings)
	g.PUT("/settings", h.putSettings)
	g.PUT("/certificate", h.putCertificate)
	g.DELETE("/certificate", h.deleteCertificate)
	g.PUT("/prefecture-credentials", h.putPrefecture)
	g.GET("/cities/:ibge", h.city)
	stationRoutes(h, g)
	documentRoutes(h, e)
	eventRoutes(h, e)
	platformRoutes(h, e)
}

// Environments of the documents
const (
	Homologation = "homologacao"
	Production   = "producao"
)

// settings is the row of fiscal_settings (the defaults when the company has none)
type settings struct {
	NFeEnabled                bool
	NFeEnvironment            string
	NFeSeries                 int16
	NFeNextNumberHomologacao  int32
	NFeNextNumberProducao     int32
	NFeOperationNature        string
	NFeCFOPInternal           string
	NFeCFOPInterstate         string
	NFeAdditionalInfo         *string
	NFCeEnabled               bool
	NFCeEnvironment           string
	NFCeSeries                int16
	NFCeNextNumberHomologacao int32
	NFCeNextNumberProducao    int32
	NFCeCSCID                 *int32
	NFCeCSCSealed             *string
	NFSeEnabled               bool
	NFSeEnvironment           string
	NFSeProvider              *string
	NFSeCityEnvironments      []string
	NFSeCityCredentials       []string
	NFSeNationalCode          *string
	NFSeMunicipalCode         *string
	NFSeISSRate               *decimal.Decimal
	NFSeSpecialRegime         int16
	NFSePrefectureSealed      *string
	CertificateSubject        *string
	CertificateCNPJ           *string
	CertificateIssuer         *string
	CertificateSerial         *string
	CertificateThumbprint     *string
	CertificateValidFrom      *time.Time
	CertificateValidUntil     *time.Time
	CertificateUploadedAt     *time.Time
	ACBrSyncedAt              *time.Time
}

const settingsColumns = `nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao, nfe_next_number_producao,
	nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info, nfce_enabled, nfce_environment,
	nfce_series, nfce_next_number_homologacao, nfce_next_number_producao, nfce_csc_id, nfce_csc_sealed, nfse_enabled, nfse_environment,
	nfse_provider, nfse_city_environments, nfse_city_credentials, nfse_national_code, nfse_municipal_code, nfse_iss_rate,
	nfse_special_regime, nfse_prefecture_sealed, certificate_subject, certificate_cnpj, certificate_issuer,
	certificate_serial, certificate_thumbprint, certificate_valid_from, certificate_valid_until, certificate_uploaded_at,
	acbr_synced_at`

func defaults() *settings {
	return &settings{NFeEnvironment: Homologation, NFeSeries: 1, NFeNextNumberHomologacao: 1, NFeNextNumberProducao: 1,
		NFeOperationNature: "Venda de mercadoria", NFeCFOPInternal: "5102", NFeCFOPInterstate: "6102",
		NFCeEnvironment: Homologation, NFCeSeries: 1, NFCeNextNumberHomologacao: 1, NFCeNextNumberProducao: 1,
		NFSeEnvironment: Homologation, NFSeCityEnvironments: []string{}, NFSeCityCredentials: []string{}}
}

// load is the settings of the company (lock: for update, in a transaction that writes them)
func load(ctx context.Context, q core.Querier, tenant string, lock bool) (*settings, error) {
	s := defaults()
	sql := "select " + settingsColumns + " from fiscal_settings where tenant_id = $1"
	if lock {
		sql += " for update"
	}
	err := q.QueryRow(ctx, sql, tenant).Scan(&s.NFeEnabled, &s.NFeEnvironment, &s.NFeSeries,
		&s.NFeNextNumberHomologacao, &s.NFeNextNumberProducao, &s.NFeOperationNature, &s.NFeCFOPInternal,
		&s.NFeCFOPInterstate, &s.NFeAdditionalInfo, &s.NFCeEnabled, &s.NFCeEnvironment, &s.NFCeSeries,
		&s.NFCeNextNumberHomologacao, &s.NFCeNextNumberProducao, &s.NFCeCSCID, &s.NFCeCSCSealed, &s.NFSeEnabled, &s.NFSeEnvironment, &s.NFSeProvider,
		&s.NFSeCityEnvironments, &s.NFSeCityCredentials, &s.NFSeNationalCode, &s.NFSeMunicipalCode, &s.NFSeISSRate,
		&s.NFSeSpecialRegime, &s.NFSePrefectureSealed, &s.CertificateSubject, &s.CertificateCNPJ, &s.CertificateIssuer,
		&s.CertificateSerial, &s.CertificateThumbprint, &s.CertificateValidFrom, &s.CertificateValidUntil,
		&s.CertificateUploadedAt, &s.ACBrSyncedAt)
	if errors.Is(err, pgx.ErrNoRows) {
		return s, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return s, nil
}

// save writes the settings edited by PUT /fiscal/settings (the row is made when missing)
func save(tx *core.Tx, s *settings) error {
	return tx.X(`insert into fiscal_settings (tenant_id, nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao,
			nfe_next_number_producao, nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info,
			nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
			created_at, created_by, updated_at, updated_by, nfce_enabled, nfce_environment, nfce_series,
			nfce_next_number_homologacao, nfce_next_number_producao, nfce_csc_id, nfce_csc_sealed)
		values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $17, $18, $19, $20, $21, $22,
			$23, $24, $25)
		on conflict (tenant_id) do update set nfe_enabled = excluded.nfe_enabled, nfe_environment = excluded.nfe_environment,
			nfe_series = excluded.nfe_series, nfe_next_number_homologacao = excluded.nfe_next_number_homologacao,
			nfe_next_number_producao = excluded.nfe_next_number_producao, nfe_operation_nature = excluded.nfe_operation_nature,
			nfe_cfop_internal = excluded.nfe_cfop_internal, nfe_cfop_interstate = excluded.nfe_cfop_interstate,
			nfe_additional_info = excluded.nfe_additional_info, nfse_enabled = excluded.nfse_enabled,
			nfse_environment = excluded.nfse_environment, nfse_national_code = excluded.nfse_national_code,
			nfse_municipal_code = excluded.nfse_municipal_code, nfse_iss_rate = excluded.nfse_iss_rate,
			nfse_special_regime = excluded.nfse_special_regime, nfce_enabled = excluded.nfce_enabled,
			nfce_environment = excluded.nfce_environment, nfce_series = excluded.nfce_series,
			nfce_next_number_homologacao = excluded.nfce_next_number_homologacao,
			nfce_next_number_producao = excluded.nfce_next_number_producao, nfce_csc_id = excluded.nfce_csc_id,
			nfce_csc_sealed = excluded.nfce_csc_sealed, updated_at = excluded.updated_at, updated_by = excluded.updated_by`,
		tx.Tenant, s.NFeEnabled, s.NFeEnvironment, s.NFeSeries, s.NFeNextNumberHomologacao, s.NFeNextNumberProducao,
		s.NFeOperationNature, s.NFeCFOPInternal, s.NFeCFOPInterstate, s.NFeAdditionalInfo, s.NFSeEnabled, s.NFSeEnvironment,
		s.NFSeNationalCode, s.NFSeMunicipalCode, s.NFSeISSRate, s.NFSeSpecialRegime, tx.Now, tx.Actor, s.NFCeEnabled,
		s.NFCeEnvironment, s.NFCeSeries, s.NFCeNextNumberHomologacao, s.NFCeNextNumberProducao, s.NFCeCSCID, s.NFCeCSCSealed)
}

// ensureRow makes the row of the company with the defaults, for the writes that set one part
func ensureRow(tx *core.Tx) error {
	return tx.X(`insert into fiscal_settings (tenant_id, created_at, created_by, updated_at, updated_by)
		values ($1, $2, $3, $2, $3) on conflict (tenant_id) do nothing`, tx.Tenant, tx.Now, tx.Actor)
}

// ---- the company as the ACBr API needs it

type company struct{ dbq.CompanyDetailRow }

func str(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

var (
	digits = regexp.MustCompile(`\D`)
	// The CNPJ may have letters (the alphanumeric CNPJ, from July 2026)
	notCNPJ = regexp.MustCompile(`[^0-9A-Z]`)
)

// CRT is the código de regime tributário of the NF-e
func CRT(regime string) int {
	switch regime {
	case "simples_nacional":
		return 1
	case "simples_excesso":
		return 2
	case "mei":
		return 4
	}
	return 3
}

// regTrib is the regime of the NFS-e: optante do Simples (ME/EPP 3, MEI 2) or not (1); the
// sublimite exceeded pays the ISS apart (regApTribSN 2)
func regTrib(regime string, special int16) RegTrib {
	r := RegTrib{OpSimpNac: 1, RegEspTrib: int(special)}
	switch regime {
	case "mei":
		r.OpSimpNac = 2
	case "simples_nacional", "simples_excesso":
		r.OpSimpNac = 3
		ap := 1
		if regime == "simples_excesso" {
			ap = 2
		}
		r.RegApTribSN = &ap
	}
	return r
}

func (c *company) empresa() *Empresa {
	return &Empresa{CNPJ: c.ID, StateRegistration: str(c.StateRegistration), MunicipalRegistration: str(c.MunicipalRegistration),
		LegalName: c.LegalName, TradeName: c.TradeName, Phone: digits.ReplaceAllString(str(c.Phone), ""), Email: str(c.Email),
		Address: Address{Street: str(c.Street), Number: str(c.Number), Complement: str(c.Complement), District: str(c.District),
			CityCode: str(c.CityIbgeCode), City: str(c.City), State: str(c.State), Country: "1058", CountryNm: "Brasil",
			ZipCode: digits.ReplaceAllString(str(c.ZipCode), "")}}
}

// incomplete is what the ACBr API requires of the company and it lacks
func (c *company) incomplete() []string {
	var missing []string
	if str(c.Email) == "" {
		missing = append(missing, "email")
	}
	for _, v := range []*string{c.Street, c.Number, c.District, c.ZipCode, c.CityIbgeCode, c.State} {
		if str(v) == "" {
			missing = append(missing, "address")
			break
		}
	}
	return missing
}

// missing is what the company lacks to issue (GET /fiscal/settings), in the order the screen
// shows it
func missing(c *company, s *settings, now time.Time) []string {
	list := c.incomplete()
	if s.NFeEnabled || s.NFCeEnabled {
		if str(c.StateRegistration) == "" {
			list = append(list, "stateRegistration")
		}
		if CRT(c.TaxRegime) == 3 {
			list = append(list, "taxRegime")
		}
	}
	if s.NFSeEnabled {
		if str(c.MunicipalRegistration) == "" {
			list = append(list, "municipalRegistration")
		}
		if str(s.NFSeNationalCode) == "" {
			list = append(list, "nationalCode")
		}
		if s.ACBrSyncedAt != nil && s.NFSeProvider == nil {
			list = append(list, "city")
		}
		if len(s.NFSeCityCredentials) > 0 && s.NFSePrefectureSealed == nil {
			list = append(list, "prefectureCredentials")
		}
	}
	switch {
	case s.CertificateValidUntil == nil:
		list = append(list, "certificate")
	case !now.Before(*s.CertificateValidUntil):
		list = append(list, "certificateExpired")
	}
	if list == nil {
		list = []string{}
	}
	return list
}

func (h *handlers) company(ctx context.Context, tenant string) (*company, error) {
	var c company
	err := h.app.DB.Global(ctx, func(q core.Querier) error {
		var err error
		c.CompanyDetailRow, err = dbq.New(q).CompanyDetail(ctx, tenant)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		return core.DBErr(err)
	})
	return &c, err
}

// ---- the views

func daysLeft(until, now time.Time) int {
	// rounded up, as the warnings count them: 20 days less a second is still 20
	return int(math.Ceil(until.Sub(now).Hours() / 24))
}

func (h *handlers) view(c *company, s *settings) *core.Object {
	now := core.Now()
	var certificate any
	if s.CertificateValidUntil != nil {
		certificate = core.Obj("subject", s.CertificateSubject, "cnpj", s.CertificateCNPJ, "issuer", s.CertificateIssuer,
			"serialNumber", s.CertificateSerial, "thumbprint", s.CertificateThumbprint, "validFrom", s.CertificateValidFrom,
			"validUntil", s.CertificateValidUntil, "daysLeft", daysLeft(*s.CertificateValidUntil, now),
			"expired", !now.Before(*s.CertificateValidUntil), "uploadedAt", s.CertificateUploadedAt)
	}
	var iss any
	if s.NFSeISSRate != nil {
		iss = core.Scaled(*s.NFSeISSRate, 2)
	}
	return core.Obj("available", h.acbr != nil,
		"nfe", core.Obj("enabled", s.NFeEnabled, "environment", s.NFeEnvironment, "series", s.NFeSeries,
			"nextNumberHomologacao", s.NFeNextNumberHomologacao, "nextNumberProducao", s.NFeNextNumberProducao,
			"operationNature", s.NFeOperationNature, "cfopInternal", s.NFeCFOPInternal, "cfopInterstate", s.NFeCFOPInterstate,
			"additionalInfo", s.NFeAdditionalInfo, "crt", CRT(c.TaxRegime)),
		"nfce", core.Obj("enabled", s.NFCeEnabled, "environment", s.NFCeEnvironment, "series", s.NFCeSeries,
			"nextNumberHomologacao", s.NFCeNextNumberHomologacao, "nextNumberProducao", s.NFCeNextNumberProducao,
			"cscId", s.NFCeCSCID, "cscSet", s.NFCeCSCSealed != nil),
		"nfse", core.Obj("enabled", s.NFSeEnabled, "environment", s.NFSeEnvironment, "nationalCode", s.NFSeNationalCode,
			"municipalCode", s.NFSeMunicipalCode, "issRate", iss, "specialRegime", s.NFSeSpecialRegime,
			"provider", s.NFSeProvider, "cityEnvironments", s.NFSeCityEnvironments, "cityCredentials", s.NFSeCityCredentials,
			"prefectureCredentialsSet", s.NFSePrefectureSealed != nil),
		"certificate", certificate, "syncedAt", s.ACBrSyncedAt, "missing", missing(c, s, now))
}

func (h *handlers) answer(c fiber.Ctx, tenant string) error {
	ctx := c.Context()
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	var s *settings
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err = load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, h.view(co, s))
}

// getSettings is GET /v1/fiscal/settings
func (h *handlers) getSettings(c fiber.Ctx) error {
	_, tenant, err := h.app.Start(c, "fiscal.read")
	if err != nil {
		return err
	}
	return h.answer(c, tenant)
}

// ---- PUT /v1/fiscal/settings

type nfeRequest struct {
	Enabled               *bool   `json:"enabled"`
	Environment           *string `json:"environment"`
	Series                *int64  `json:"series"`
	NextNumberHomologacao *int64  `json:"nextNumberHomologacao"`
	NextNumberProducao    *int64  `json:"nextNumberProducao"`
	OperationNature       *string `json:"operationNature"`
	CFOPInternal          *string `json:"cfopInternal"`
	CFOPInterstate        *string `json:"cfopInterstate"`
	AdditionalInfo        *string `json:"additionalInfo"`
}

type nfceRequest struct {
	Enabled               *bool   `json:"enabled"`
	Environment           *string `json:"environment"`
	Series                *int64  `json:"series"`
	NextNumberHomologacao *int64  `json:"nextNumberHomologacao"`
	NextNumberProducao    *int64  `json:"nextNumberProducao"`
	// CSCID and CSC are the código de segurança of the SEFAZ (QR code version 2); a CSC "" clears
	// both, and the QR code goes in version 3, which needs none
	CSCID *int64  `json:"cscId"`
	CSC   *string `json:"csc"`
}

type nfseRequest struct {
	Enabled       *bool            `json:"enabled"`
	Environment   *string          `json:"environment"`
	NationalCode  *string          `json:"nationalCode"`
	MunicipalCode *string          `json:"municipalCode"`
	ISSRate       *decimal.Decimal `json:"issRate"`
	SpecialRegime *int64           `json:"specialRegime"`
}

type settingsRequest struct {
	NFe               *nfeRequest  `json:"nfe"`
	NFCe              *nfceRequest `json:"nfce"`
	NFSe              *nfseRequest `json:"nfse"`
	ConfirmProduction bool         `json:"confirmProduction"`
}

var (
	cfopInternal   = regexp.MustCompile(`^5\d{3}$`)
	cfopInterstate = regexp.MustCompile(`^6\d{3}$`)
	nationalCode   = regexp.MustCompile(`^\d{6}$`)
)

func blank(p *string) *string {
	if p == nil {
		return nil
	}
	t := strings.TrimSpace(*p)
	if t == "" {
		return nil
	}
	return &t
}

// apply merges the request into the settings (a field left out keeps its value)
func apply(s *settings, r *settingsRequest, e *core.Errors) {
	environment := func(path string, p *string, into *string) {
		if p == nil {
			return
		}
		if *p != Homologation && *p != Production {
			e.Add(path, "Use homologacao ou producao.")
			return
		}
		*into = *p
	}
	number := func(path string, p *int64, low, high int64, set func(int64)) {
		if p == nil {
			return
		}
		if *p < low || *p > high {
			e.Add(path, fmt.Sprintf("deve estar entre %d e %d", low, high))
			return
		}
		set(*p)
	}
	if n := r.NFe; n != nil {
		if n.Enabled != nil {
			s.NFeEnabled = *n.Enabled
		}
		environment("nfe.environment", n.Environment, &s.NFeEnvironment)
		number("nfe.series", n.Series, 0, 889, func(v int64) { s.NFeSeries = int16(v) })
		number("nfe.nextNumberHomologacao", n.NextNumberHomologacao, 1, 999_999_999, func(v int64) { s.NFeNextNumberHomologacao = int32(v) })
		number("nfe.nextNumberProducao", n.NextNumberProducao, 1, 999_999_999, func(v int64) { s.NFeNextNumberProducao = int32(v) })
		if n.OperationNature != nil {
			t := strings.TrimSpace(*n.OperationNature)
			if t == "" || core.Length(t) > 60 {
				e.Add("nfe.operationNature", "Informe a natureza da operação (até 60 caracteres).")
			} else {
				s.NFeOperationNature = t
			}
		}
		if n.CFOPInternal != nil {
			if !cfopInternal.MatchString(*n.CFOPInternal) {
				e.Add("nfe.cfopInternal", "O CFOP de dentro do estado tem 4 dígitos e começa com 5.")
			} else {
				s.NFeCFOPInternal = *n.CFOPInternal
			}
		}
		if n.CFOPInterstate != nil {
			if !cfopInterstate.MatchString(*n.CFOPInterstate) {
				e.Add("nfe.cfopInterstate", "O CFOP interestadual tem 4 dígitos e começa com 6.")
			} else {
				s.NFeCFOPInterstate = *n.CFOPInterstate
			}
		}
		if n.AdditionalInfo != nil {
			s.NFeAdditionalInfo = blank(n.AdditionalInfo)
			if s.NFeAdditionalInfo != nil && core.Length(*s.NFeAdditionalInfo) > 2000 {
				e.Add("nfe.additionalInfo", "Até 2000 caracteres.")
			}
		}
	}
	if n := r.NFCe; n != nil {
		if n.Enabled != nil {
			s.NFCeEnabled = *n.Enabled
		}
		environment("nfce.environment", n.Environment, &s.NFCeEnvironment)
		number("nfce.series", n.Series, 0, 889, func(v int64) { s.NFCeSeries = int16(v) })
		number("nfce.nextNumberHomologacao", n.NextNumberHomologacao, 1, 999_999_999, func(v int64) { s.NFCeNextNumberHomologacao = int32(v) })
		number("nfce.nextNumberProducao", n.NextNumberProducao, 1, 999_999_999, func(v int64) { s.NFCeNextNumberProducao = int32(v) })
	}
	if n := r.NFSe; n != nil {
		if n.Enabled != nil {
			s.NFSeEnabled = *n.Enabled
		}
		environment("nfse.environment", n.Environment, &s.NFSeEnvironment)
		if n.NationalCode != nil {
			s.NFSeNationalCode = blank(n.NationalCode)
			if s.NFSeNationalCode != nil {
				*s.NFSeNationalCode = digits.ReplaceAllString(*s.NFSeNationalCode, "")
				if !nationalCode.MatchString(*s.NFSeNationalCode) {
					e.Add("nfse.nationalCode", "O código de tributação nacional tem 6 dígitos.")
				} else if _, known := util.FindServiceCode(*s.NFSeNationalCode); !known {
					e.Add("nfse.nationalCode", "Código fora da lista de serviços nacional da NFS-e.")
				}
			}
		}
		if n.MunicipalCode != nil {
			s.NFSeMunicipalCode = blank(n.MunicipalCode)
			if s.NFSeMunicipalCode != nil && core.Length(*s.NFSeMunicipalCode) > 20 {
				e.Add("nfse.municipalCode", "Até 20 caracteres.")
			}
		}
		if n.ISSRate != nil {
			if n.ISSRate.IsNegative() || n.ISSRate.GreaterThan(decimal.NewFromInt(5)) || n.ISSRate.Exponent() < -2 {
				e.Add("nfse.issRate", "A alíquota do ISS vai de 0 a 5%, com até 2 casas.")
			} else {
				rate := *n.ISSRate
				s.NFSeISSRate = &rate
			}
		}
		number("nfse.specialRegime", n.SpecialRegime, 0, 6, func(v int64) { s.NFSeSpecialRegime = int16(v) })
	}
}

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
	tenant, err := caller.Allow("fiscal.manage")
	if err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	s, err := load(ctx, tx, tenant, true)
	if err != nil {
		return err
	}
	before := *s
	var e core.Errors
	apply(s, &r, &e)
	// A prefecture without homologação at the ACBr API (11 §10): only produção, once the city is
	// known (the first sync brings its environments)
	if s.NFSeEnabled && s.NFSeEnvironment == Homologation && !offers(s.NFSeCityEnvironments, Homologation) {
		e.Add("nfse.environment", "A prefeitura da cidade não tem ambiente de homologação: emita a NFS-e em produção.")
	}
	if n := r.NFCe; n != nil {
		h.csc(s, n, &e)
		// The series of a PDV in contingência off-line is its own (11 §14.6)
		if s.NFCeSeries != before.NFCeSeries {
			var name string
			err := tx.QueryRow(ctx, "select name from nfce_station where tenant_id = $1 and series = $2", tenant, s.NFCeSeries).Scan(&name)
			if err == nil {
				e.Add("nfce.series", "A série "+strconv.Itoa(int(s.NFCeSeries))+" é da contingência do PDV "+name+".")
			} else if !core.IsNoRows(err) {
				return core.DBErr(err)
			}
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	// Production: the documents have fiscal value, so the change is confirmed
	toProduction := (s.NFeEnvironment == Production && before.NFeEnvironment != Production) ||
		(s.NFSeEnvironment == Production && before.NFSeEnvironment != Production) ||
		(s.NFCeEnvironment == Production && before.NFCeEnvironment != Production)
	if toProduction && !r.ConfirmProduction {
		return core.Invalid("confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal.")
	}
	if err := save(tx, s); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if err := h.sync(ctx, tenant, caller.UserID); err != nil && !errors.Is(err, errIncomplete) {
		return err
	}
	return h.answer(c, tenant)
}

// csc applies the código de segurança of the NFC-e: sealed, as it signs the QR code; "" clears
// it (the QR code version 3, without CSC)
func (h *handlers) csc(s *settings, n *nfceRequest, e *core.Errors) {
	if n.CSC != nil {
		value := strings.TrimSpace(*n.CSC)
		switch {
		case value == "":
			s.NFCeCSCID, s.NFCeCSCSealed = nil, nil
			return
		case core.Length(value) > 50:
			e.Add("nfce.csc", "O CSC tem até 50 caracteres.")
			return
		}
		sealed, err := h.app.Sealer.Seal(value)
		if err != nil {
			e.Add("nfce.csc", "O CSC não foi guardado.")
			return
		}
		s.NFCeCSCSealed = &sealed
	}
	if n.CSCID != nil {
		if *n.CSCID < 1 || *n.CSCID > 999_999 {
			e.Add("nfce.cscId", "O identificador do CSC vai de 1 a 999999.")
			return
		}
		id := int32(*n.CSCID)
		s.NFCeCSCID = &id
	}
	if (s.NFCeCSCID == nil) != (s.NFCeCSCSealed == nil) {
		e.Add("nfce.csc", "Informe o identificador e o CSC juntos.")
	}
}

// offers says whether the city has the environment; unknown (not synced yet) offers both
func offers(environments []string, environment string) bool {
	return len(environments) == 0 || slices.Contains(environments, environment)
}

// errIncomplete is a company the ACBr API does not take yet (no e-mail or address): its
// settings are kept, not sent
var errIncomplete = errors.New("company incomplete")

func incomplete(list []string) error {
	labels := map[string]string{"email": "o e-mail", "address": "o endereço completo, com o código IBGE da cidade"}
	parts := make([]string, len(list))
	for i, m := range list {
		parts[i] = labels[m]
	}
	p := core.NewProblem(http.StatusUnprocessableEntity, "fiscal_company_incomplete", "Cadastro da empresa incompleto",
		"Complete no cadastro da empresa "+strings.Join(parts, " e ")+".")
	return p
}

// sync sends the company and its configuration to the ACBr API: the empresa, the NF-e (CRT,
// environment), the city of the NFS-e and its configuration. errIncomplete when the company
// lacks what the ACBr API requires.
func (h *handlers) sync(ctx context.Context, tenant string, actor uuid.UUID) error {
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	if len(co.incomplete()) > 0 {
		return errIncomplete
	}
	var s *settings
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err = load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return err
	}
	if err := h.acbr.SaveEmpresa(ctx, co.empresa()); err != nil {
		return Problem(err)
	}
	if err := h.acbr.ConfigureNFe(ctx, tenant, &ConfigNFe{CRT: CRT(co.TaxRegime), Environment: s.NFeEnvironment}); err != nil {
		return Problem(err)
	}
	nfce := &ConfigNFCe{CRT: CRT(co.TaxRegime), Environment: s.NFCeEnvironment}
	if s.NFCeCSCID != nil && s.NFCeCSCSealed != nil {
		opened, err := h.app.Sealer.Open(*s.NFCeCSCSealed)
		if err != nil {
			return core.Internalf("csc: %w", err)
		}
		nfce.SEFAZ = CSC{ID: int(*s.NFCeCSCID), Code: opened}
	}
	if err := h.acbr.ConfigureNFCe(ctx, tenant, nfce); err != nil {
		return Problem(err)
	}
	var provider *string
	environments, credentials := []string{}, []string{}
	city, err := h.acbr.City(ctx, str(co.CityIbgeCode))
	switch {
	case errors.Is(err, ErrCityNotServed):
	case err != nil:
		return Problem(err)
	default:
		provider, environments, credentials = &city.Provider, city.Environments, city.Credentials
		config := &ConfigNFSe{RegTrib: regTrib(co.TaxRegime, s.NFSeSpecialRegime), AutoNumber: true,
			Environment: s.NFSeEnvironment}
		if s.NFSePrefectureSealed != nil {
			var p Prefecture
			opened, err := h.app.Sealer.Open(*s.NFSePrefectureSealed)
			if err != nil {
				return core.Internalf("prefecture credentials: %w", err)
			}
			if err := json.Unmarshal([]byte(opened), &p); err != nil {
				return core.Internalf("prefecture credentials: %w", err)
			}
			config.Prefecture = &p
		}
		if err := h.acbr.ConfigureNFSe(ctx, tenant, config); err != nil {
			return Problem(err)
		}
	}
	tx, err := core.Begin(ctx, h.app, tenant, actor)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := ensureRow(tx); err != nil {
		return err
	}
	if err := tx.X(`update fiscal_settings set acbr_synced_at = $2, nfse_provider = $3, nfse_city_environments = $4,
		nfse_city_credentials = $5 where tenant_id = $1`, tenant, tx.Now, provider, environments, credentials); err != nil {
		return err
	}
	return tx.Commit()
}

// synced makes sure the ACBr API has the company before a certificate or a credential
func (h *handlers) synced(ctx context.Context, tenant string, actor uuid.UUID) error {
	var s *settings
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		s, err = load(ctx, q, tenant, false)
		return err
	})
	if err != nil || s.ACBrSyncedAt != nil {
		return err
	}
	err = h.sync(ctx, tenant, actor)
	if errors.Is(err, errIncomplete) {
		co, cerr := h.company(ctx, tenant)
		if cerr != nil {
			return cerr
		}
		return incomplete(co.incomplete())
	}
	return err
}

// ---- the certificate

const maxCertificate = 64 << 10

// putCertificate is PUT /v1/fiscal/certificate: multipart with file (the A1, .pfx or .p12)
// and password. Both go to the ACBr API and are not kept; the certificate must be of the
// company (the root of its CNPJ) and valid.
func (h *handlers) putCertificate(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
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
	tenant, err := caller.Allow("fiscal.manage")
	if err != nil {
		return err
	}
	var e core.Errors
	// A PKCS #12 is a DER SEQUENCE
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
	if err := h.synced(ctx, tenant, caller.UserID); err != nil {
		return err
	}
	certificate, err := h.acbr.PutCertificate(ctx, tenant, data, password)
	if err != nil {
		var a *acbrError
		if errors.As(err, &a) && a.status >= 400 && a.status < 500 && a.status != 402 && a.status != 429 {
			return core.NewProblem(http.StatusUnprocessableEntity, "certificate_invalid", "Certificado recusado",
				"A ACBr API recusou o certificado: confira o arquivo e a senha. ("+a.message+")")
		}
		return Problem(err)
	}
	now := core.Now()
	cnpj := notCNPJ.ReplaceAllString(strings.ToUpper(certificate.CNPJ), "")
	var refused string
	switch {
	case len(cnpj) != 14 || cnpj[:8] != tenant[:8]:
		refused = fmt.Sprintf("O certificado é de outro CPF/CNPJ (%s). Envie o certificado A1 de %s.", cnpj, tenant)
	case !now.Before(certificate.ValidUntil):
		refused = "O certificado venceu em " + certificate.ValidUntil.In(brt).Format("02/01/2006") + ". Envie um certificado válido."
	}
	if refused != "" {
		// It is not of use: out of the ACBr API too, so no note goes with it
		if err := h.acbr.DeleteCertificate(ctx, tenant); err != nil {
			return Problem(err)
		}
		if err := h.clearCertificate(ctx, tenant, caller.UserID); err != nil {
			return err
		}
		return core.Invalid("file", refused)
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := ensureRow(tx); err != nil {
		return err
	}
	if err := tx.X(`update fiscal_settings set certificate_subject = $2, certificate_cnpj = $3, certificate_issuer = $4,
		certificate_serial = $5, certificate_thumbprint = $6, certificate_valid_from = $7, certificate_valid_until = $8,
		certificate_uploaded_at = $9, certificate_uploaded_by = $10, certificate_warned_days = null, updated_at = $9,
		updated_by = $10 where tenant_id = $1`, tenant, limit(certificate.Subject, 500), cnpj, limit(certificate.Issuer, 500),
		limit(certificate.Serial, 100), limit(certificate.Thumbprint, 100), certificate.ValidFrom, certificate.ValidUntil,
		tx.Now, caller.UserID); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, tenant)
}

func limit(s string, n int) string {
	r := []rune(s)
	if len(r) > n {
		return string(r[:n])
	}
	return s
}

var brt = time.FixedZone("BRT", -3*3600)

func (h *handlers) clearCertificate(ctx context.Context, tenant string, actor uuid.UUID) error {
	tx, err := core.Begin(ctx, h.app, tenant, actor)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := tx.X(`update fiscal_settings set certificate_subject = null, certificate_cnpj = null, certificate_issuer = null,
		certificate_serial = null, certificate_thumbprint = null, certificate_valid_from = null, certificate_valid_until = null,
		certificate_uploaded_at = null, certificate_uploaded_by = null, certificate_warned_days = null, updated_at = $2,
		updated_by = $3 where tenant_id = $1`, tenant, tx.Now, actor); err != nil {
		return err
	}
	return tx.Commit()
}

// deleteCertificate is DELETE /v1/fiscal/certificate
func (h *handlers) deleteCertificate(c fiber.Ctx) error {
	caller, tenant, err := h.app.Start(c, "fiscal.manage")
	if err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	if err := h.acbr.DeleteCertificate(c.Context(), tenant); err != nil {
		return Problem(err)
	}
	if err := h.clearCertificate(c.Context(), tenant, caller.UserID); err != nil {
		return err
	}
	return core.NoContent(c)
}

// ---- the prefecture and the cities

type prefectureRequest struct {
	Login    *string `json:"login"`
	Password *string `json:"password"`
	Token    *string `json:"token"`
}

// putPrefecture is PUT /v1/fiscal/prefecture-credentials: the login of the prefecture of the
// cities that ask one, sealed here (the configuration of the NFS-e at the ACBr API is replaced
// whole, so it goes with every change) and never answered back. All blank removes it.
func (h *handlers) putPrefecture(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r prefectureRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.manage")
	if err != nil {
		return err
	}
	p := Prefecture{Login: str(blank(r.Login)), Password: str(r.Password), Token: str(blank(r.Token))}
	var e core.Errors
	for _, f := range []struct{ name, value string }{{"login", p.Login}, {"password", p.Password}, {"token", p.Token}} {
		if len(f.value) > 255 {
			e.Add(f.name, "Até 255 caracteres.")
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	var sealed *string
	if p != (Prefecture{}) {
		text, err := h.app.Sealer.Seal(string(core.Marshal(p)))
		if err != nil {
			return core.Internalf("seal the prefecture credentials: %w", err)
		}
		sealed = &text
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := ensureRow(tx); err != nil {
		return err
	}
	if err := tx.X(`update fiscal_settings set nfse_prefecture_sealed = $2, acbr_synced_at = null, updated_at = $3,
		updated_by = $4 where tenant_id = $1`, tenant, sealed, tx.Now, caller.UserID); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if err := h.synced(ctx, tenant, caller.UserID); err != nil {
		return err
	}
	return h.answer(c, tenant)
}

var ibgeCode = regexp.MustCompile(`^\d{7}$`)

// city is GET /v1/fiscal/cities/{ibge}: how the ACBr API issues the NFS-e of the municipality
func (h *handlers) city(c fiber.Ctx) error {
	if _, _, err := h.app.Start(c, "fiscal.read"); err != nil {
		return err
	}
	ibge := c.Params("ibge")
	if !ibgeCode.MatchString(ibge) {
		return core.Invalid("ibge", "O código IBGE do município tem 7 dígitos.")
	}
	if h.acbr == nil {
		return Unavailable()
	}
	city, err := h.acbr.City(c.Context(), ibge)
	if errors.Is(err, ErrCityNotServed) {
		return core.NotFoundBecause("A ACBr API não emite NFS-e neste município.")
	}
	if err != nil {
		return Problem(err)
	}
	return core.OK(c, core.Obj("ibgeCode", city.IBGECode, "state", city.State, "name", city.Name, "provider", city.Provider,
		"environments", city.Environments, "credentials", city.Credentials))
}

// ---- the expiry of the certificates

// warnings are the days before the expiry of a certificate when the owners are told; 0 is
// the day it expires
var warnings = []int{30, 7, 1, 0}

// Run is the job of the certificates (hourly, one replica at a time): an e-mail to the owners
// 30, 7 and 1 day before the expiry and on the day. The e-mails enqueued.
func Run(ctx context.Context, app *core.App, now time.Time) (int, error) {
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return 0, err
	}
	defer conn.Release()
	var locked bool
	if err := conn.QueryRow(ctx, "select pg_try_advisory_lock($1)", core.FiscalLock).Scan(&locked); err != nil || !locked {
		return 0, err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", core.FiscalLock)
	rows, err := conn.Query(ctx, `select f.tenant_id, c.trade_name, f.certificate_valid_until, f.certificate_warned_days
		from fiscal_settings f join company c on c.id = f.tenant_id
		where f.certificate_valid_until is not null and f.certificate_valid_until < $1::timestamptz + interval '31 days'
			and c.status = 'active' and coalesce(f.certificate_warned_days, 999) > 0 order by f.tenant_id`, now)
	if err != nil {
		return 0, core.DBErr(err)
	}
	type due struct {
		tenant, name string
		until        time.Time
		warned       *int16
	}
	list, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (due, error) {
		var d due
		return d, row.Scan(&d.tenant, &d.name, &d.until, &d.warned)
	})
	if err != nil {
		return 0, core.DBErr(err)
	}
	sent := 0
	for _, d := range list {
		// The nearest warning reached (0 once expired); the ones before it, not sent, are skipped
		left := int(math.Ceil(d.until.Sub(now).Hours() / 24))
		level := -1
		if !now.Before(d.until) {
			level = 0
		} else {
			for _, w := range warnings[:len(warnings)-1] {
				if left <= w {
					level = w
				}
			}
		}
		if level < 0 || (d.warned != nil && int(*d.warned) <= level) {
			continue
		}
		n, err := warn(ctx, app, d.tenant, d.name, d.until, level, max(left, 0), now)
		if err != nil {
			return sent, err
		}
		sent += n
	}
	return sent, nil
}

func warn(ctx context.Context, app *core.App, tenant, name string, until time.Time, level, left int, now time.Time) (int, error) {
	tx, err := core.Begin(ctx, app, "", uuid.Nil)
	if err != nil {
		return 0, err
	}
	defer tx.Close()
	tx.Now = now
	if err := tx.X("update fiscal_settings set certificate_warned_days = $2 where tenant_id = $1", tenant, level); err != nil {
		return 0, err
	}
	rows, err := tx.Query(ctx, `select u.name, u.email from public.user_company uc join public.custom_user u on u.id = uc.user_id
		where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) and u.blocked_at is null order by u.email`,
		tenant)
	if err != nil {
		return 0, core.DBErr(err)
	}
	type owner struct{ name, email string }
	owners, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (owner, error) {
		var o owner
		return o, row.Scan(&o.name, &o.email)
	})
	if err != nil {
		return 0, core.DBErr(err)
	}
	template := "certificate_expiring"
	if level == 0 {
		template = "certificate_expired"
	}
	for _, o := range owners {
		if err := core.Enqueue(tx, tenant, o.email, template, map[string]string{"name": o.name, "company": name,
			"days": fmt.Sprint(left), "validUntil": until.In(brt).Format("02/01/2006"),
			"link": app.Settings.WebURL + "/settings/fiscal"}); err != nil {
			return 0, err
		}
	}
	return len(owners), tx.Commit()
}
