package util

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"sort"
	"strings"
	"sync"
	"time"

	"decisao/internal/core"
)

// Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
// CNPJ 7 days, cities and banks 30 days. Failures are not cached. With
// EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.

const day = 24 * time.Hour

type cache struct {
	mu      sync.Mutex
	ttl     time.Duration
	entries map[string]cached
}

type cached struct {
	value   any
	expires time.Time
}

func newCache(ttl time.Duration) *cache { return &cache{ttl: ttl, entries: map[string]cached{}} }

func (c *cache) get(key string) (any, bool) {
	c.mu.Lock()
	defer c.mu.Unlock()
	e, ok := c.entries[key]
	if !ok || time.Now().After(e.expires) {
		return nil, false
	}
	return e.value, true
}

func (c *cache) put(key string, value any) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if len(c.entries) >= 50_000 {
		c.entries = map[string]cached{}
	}
	c.entries[key] = cached{value: value, expires: time.Now().Add(c.ttl)}
}

type Lookups struct {
	http                    *http.Client
	enabled                 bool
	brasilAPI, viaCEP, ibge string
	ceps, cnpjs, lists      *cache
}

func NewLookups(s *core.Settings) *Lookups {
	trim := func(url string) string { return strings.TrimRight(url, "/") }
	return &Lookups{http: &http.Client{Timeout: 5 * time.Second}, enabled: s.ExternalLookupsEnabled,
		brasilAPI: trim(s.BrasilAPIURL), viaCEP: trim(s.ViaCEPURL), ibge: trim(s.IBGEURL),
		ceps: newCache(30 * day), cnpjs: newCache(7 * day), lists: newCache(30 * day)}
}

func (l *Lookups) requireEnabled() error {
	if !l.enabled {
		return core.NewProblem(503, "lookups_disabled", "Consulta indisponível",
			"As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).")
	}
	return nil
}

// errNotFound is a 404 of the service; any other failure is an error with its message
var errNotFound = fmt.Errorf("not found")

func (l *Lookups) get(ctx context.Context, url string, dst any) error {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return err
	}
	response, err := l.http.Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode == 404 {
		return errNotFound
	}
	if response.StatusCode < 200 || response.StatusCode > 299 {
		return fmt.Errorf("%s answered %s", url, response.Status)
	}
	data, err := io.ReadAll(response.Body)
	if err != nil {
		return err
	}
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.UseNumber()
	return decoder.Decode(dst)
}

func fail(err error, notFound string) error {
	if err == errNotFound {
		return core.NotFoundBecause(notFound)
	}
	slog.Warn("External lookup failed", "error", err)
	return core.NewProblem(503, "lookup_unavailable", "Consulta indisponível",
		"O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.")
}

// text is a JSON string or number as text
func text(v any) *string {
	switch t := v.(type) {
	case string:
		return &t
	case json.Number:
		s := t.String()
		return &s
	}
	return nil
}

// blank is the text trimmed, nil when empty
func blank(v *string) *string {
	if v == nil {
		return nil
	}
	if t := strings.TrimSpace(*v); t != "" {
		return &t
	}
	return nil
}

// digits is the digits of the text, nil when it has none
func digits(v *string) *string {
	if v == nil {
		return nil
	}
	if d, ok := core.OnlyDigits(*v); ok && d != "" {
		return &d
	}
	return nil
}

// Address is a CEP looked up
type Address struct {
	ZipCode      *string `json:"zipCode" doc:"CEP, só os dígitos" example:"01310100"`
	Street       *string `json:"street" example:"Avenida Paulista"`
	District     *string `json:"district" example:"Bela Vista"`
	City         *string `json:"city" example:"São Paulo"`
	CityIbgeCode *string `json:"cityIbgeCode" doc:"Código IBGE do município" example:"3550308"`
	State        *string `json:"state" doc:"UF" example:"SP"`
}

// Company is a CNPJ looked up
type Company struct {
	CNPJ      *string        `json:"cnpj" example:"19131243000197"`
	LegalName *string        `json:"legalName" doc:"Razão social"`
	TradeName *string        `json:"tradeName" doc:"Nome fantasia"`
	Status    *string        `json:"status" doc:"Situação cadastral" example:"ATIVA"`
	OpenedAt  *string        `json:"openedAt" doc:"Início da atividade" example:"2013-10-03"`
	CNAE      *CNAE          `json:"cnae" doc:"Atividade principal"`
	Email     *string        `json:"email"`
	Phone     *string        `json:"phone" doc:"Só os dígitos"`
	Address   CompanyAddress `json:"address"`
}

type CNAE struct {
	Code        string  `json:"code" example:"9430800"`
	Description *string `json:"description"`
}

type CompanyAddress struct {
	ZipCode      *string `json:"zipCode"`
	Street       *string `json:"street"`
	Number       *string `json:"number"`
	Complement   *string `json:"complement"`
	District     *string `json:"district"`
	City         *string `json:"city"`
	CityIbgeCode *string `json:"cityIbgeCode"`
	State        *string `json:"state"`
}

// City is a city of a state in IBGE
type City struct {
	IbgeCode string  `json:"ibgeCode" example:"3550308"`
	Name     *string `json:"name" example:"São Paulo"`
}

// Bank is a bank with a COMPE code
type Bank struct {
	Code     string  `json:"code" doc:"Código COMPE, 3 dígitos" example:"001"`
	Name     *string `json:"name"`
	FullName *string `json:"fullName"`
	ISPB     *string `json:"ispb"`
}

// CEP looks in BrasilAPI first; in ViaCEP when BrasilAPI fails for another reason than an
// unknown CEP
func (l *Lookups) CEP(ctx context.Context, cep string) (*Address, error) {
	if found, ok := l.ceps.get(cep); ok {
		return found.(*Address), nil
	}
	if err := l.requireEnabled(); err != nil {
		return nil, err
	}
	var brasil map[string]any
	var address *Address
	err := l.get(ctx, fmt.Sprintf("%s/cep/v2/%s", l.brasilAPI, cep), &brasil)
	switch {
	case err == nil:
		s := func(key string) *string { return text(brasil[key]) }
		var ibge *string
		if i, ok := brasil["ibge"].(map[string]any); ok {
			ibge = blank(text(i["city"]))
		}
		address = &Address{ZipCode: digits(s("cep")), Street: blank(s("street")), District: blank(s("neighborhood")),
			City: blank(s("city")), CityIbgeCode: ibge, State: s("state")}
	case err == errNotFound:
		return nil, core.NotFoundBecause("CEP não encontrado.")
	default:
		slog.Warn("BrasilAPI failed for a CEP, trying ViaCEP", "cep", cep, "error", err)
		var via map[string]any
		if err := l.get(ctx, fmt.Sprintf("%s/ws/%s/json/", l.viaCEP, cep), &via); err != nil {
			return nil, fail(err, "CEP não encontrado.")
		}
		if e, ok := via["erro"]; ok && e != nil {
			return nil, core.NotFoundBecause("CEP não encontrado.")
		}
		s := func(key string) *string {
			v, ok := via[key].(string)
			if !ok {
				return nil
			}
			return &v
		}
		address = &Address{ZipCode: digits(s("cep")), Street: blank(s("logradouro")), District: blank(s("bairro")),
			City: blank(s("localidade")), CityIbgeCode: blank(s("ibge")), State: s("uf")}
	}
	l.ceps.put(cep, address)
	return address, nil
}

func (l *Lookups) CNPJ(ctx context.Context, cnpj string) (*Company, error) {
	if found, ok := l.cnpjs.get(cnpj); ok {
		return found.(*Company), nil
	}
	if err := l.requireEnabled(); err != nil {
		return nil, err
	}
	var found map[string]any
	if err := l.get(ctx, fmt.Sprintf("%s/cnpj/v1/%s", l.brasilAPI, cnpj), &found); err != nil {
		return nil, fail(err, "CNPJ não encontrado.")
	}
	s := func(key string) *string { return text(found[key]) }
	street := s("logradouro")
	if kind := s("descricao_tipo_de_logradouro"); kind != nil && street != nil &&
		!strings.HasPrefix(strings.ToUpper(*street), strings.ToUpper(*kind)) {
		joined := *kind + " " + *street
		street = &joined
	}
	var cnae *CNAE
	if n, ok := found["cnae_fiscal"].(json.Number); ok {
		if code, err := n.Int64(); err == nil {
			cnae = &CNAE{Code: fmt.Sprintf("%07d", code), Description: blank(s("cnae_fiscal_descricao"))}
		}
	}
	data := &Company{CNPJ: s("cnpj"), LegalName: blank(s("razao_social")), TradeName: blank(s("nome_fantasia")),
		Status: blank(s("descricao_situacao_cadastral")), OpenedAt: s("data_inicio_atividade"), CNAE: cnae,
		Email: blank(s("email")), Phone: digits(s("ddd_telefone_1")),
		Address: CompanyAddress{ZipCode: digits(s("cep")), Street: blank(street), Number: blank(s("numero")),
			Complement: blank(s("complemento")), District: blank(s("bairro")), City: blank(s("municipio")),
			CityIbgeCode: s("codigo_municipio_ibge"), State: s("uf")}}
	l.cnpjs.put(cnpj, data)
	return data, nil
}

func (l *Lookups) Cities(ctx context.Context, state string) ([]City, error) {
	key := "cities:" + state
	if found, ok := l.lists.get(key); ok {
		return found.([]City), nil
	}
	if err := l.requireEnabled(); err != nil {
		return nil, err
	}
	var cities []struct {
		ID   json.Number `json:"id"`
		Nome *string     `json:"nome"`
	}
	if err := l.get(ctx, fmt.Sprintf("%s/api/v1/localidades/estados/%s/municipios", l.ibge, state), &cities); err != nil {
		return nil, fail(err, "UF não encontrada.")
	}
	name := func(n *string) string {
		if n == nil {
			return ""
		}
		return *n
	}
	// None before any name, as Option<String> sorts
	sort.SliceStable(cities, func(i, j int) bool {
		a, b := cities[i].Nome, cities[j].Nome
		if a == nil || b == nil {
			return a == nil && b != nil
		}
		return name(a) < name(b)
	})
	list := []City{}
	for _, c := range cities {
		list = append(list, City{IbgeCode: c.ID.String(), Name: c.Nome})
	}
	l.lists.put(key, list)
	return list, nil
}

// Banks are only the banks with a COMPE code, by code
func (l *Lookups) Banks(ctx context.Context) ([]Bank, error) {
	if found, ok := l.lists.get("banks"); ok {
		return found.([]Bank), nil
	}
	if err := l.requireEnabled(); err != nil {
		return nil, err
	}
	var banks []struct {
		ISPB     *string      `json:"ispb"`
		Name     *string      `json:"name"`
		Code     *json.Number `json:"code"`
		FullName *string      `json:"fullName"`
	}
	if err := l.get(ctx, l.brasilAPI+"/banks/v1", &banks); err != nil {
		return nil, fail(err, "Lista de bancos indisponível.")
	}
	list := []Bank{}
	for _, b := range banks {
		if b.Code == nil {
			continue
		}
		n, err := b.Code.Int64()
		if err != nil {
			continue
		}
		list = append(list, Bank{Code: fmt.Sprintf("%03d", n), Name: b.Name, FullName: b.FullName, ISPB: b.ISPB})
	}
	sort.SliceStable(list, func(i, j int) bool { return list[i].Code < list[j].Code })
	l.lists.put("banks", list)
	return list, nil
}
