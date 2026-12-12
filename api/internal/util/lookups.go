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

// maxLookupBytes is the most read of an answer of the CEP and CNPJ services
const maxLookupBytes = 1 << 20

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
	// The answers are a few KB; a server that sends more is cut (API-26)
	data, err := io.ReadAll(io.LimitReader(response.Body, maxLookupBytes))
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

func blank(v *string) any {
	if v == nil {
		return nil
	}
	if t := strings.TrimSpace(*v); t != "" {
		return t
	}
	return nil
}

func digits(v *string) any {
	if v == nil {
		return nil
	}
	if d, ok := core.OnlyDigits(*v); ok && d != "" {
		return d
	}
	return nil
}

func orNil(v *string) any {
	if v == nil {
		return nil
	}
	return *v
}

// CEP looks in BrasilAPI first; in ViaCEP when BrasilAPI fails for another reason than an
// unknown CEP
func (l *Lookups) CEP(ctx context.Context, cep string) (any, error) {
	if found, ok := l.ceps.get(cep); ok {
		return found, nil
	}
	if err := l.requireEnabled(); err != nil {
		return nil, err
	}
	var brasil map[string]any
	var address *core.Object
	err := l.get(ctx, fmt.Sprintf("%s/cep/v2/%s", l.brasilAPI, cep), &brasil)
	switch {
	case err == nil:
		s := func(key string) *string { return text(brasil[key]) }
		var ibge any
		if i, ok := brasil["ibge"].(map[string]any); ok {
			ibge = blank(text(i["city"]))
		}
		address = core.Obj("zipCode", digits(s("cep")), "street", blank(s("street")), "district", blank(s("neighborhood")),
			"city", blank(s("city")), "cityIbgeCode", ibge, "state", orNil(s("state")))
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
			v, _ := via[key].(string)
			if _, ok := via[key].(string); !ok {
				return nil
			}
			return &v
		}
		address = core.Obj("zipCode", digits(s("cep")), "street", blank(s("logradouro")), "district", blank(s("bairro")),
			"city", blank(s("localidade")), "cityIbgeCode", blank(s("ibge")), "state", orNil(s("uf")))
	}
	l.ceps.put(cep, address)
	return address, nil
}

func (l *Lookups) CNPJ(ctx context.Context, cnpj string) (any, error) {
	if found, ok := l.cnpjs.get(cnpj); ok {
		return found, nil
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
	var cnae any
	if n, ok := found["cnae_fiscal"].(json.Number); ok {
		if code, err := n.Int64(); err == nil {
			cnae = core.Obj("code", fmt.Sprintf("%07d", code), "description", blank(s("cnae_fiscal_descricao")))
		}
	}
	data := core.Obj("cnpj", orNil(s("cnpj")), "legalName", blank(s("razao_social")), "tradeName", blank(s("nome_fantasia")),
		"status", blank(s("descricao_situacao_cadastral")), "openedAt", orNil(s("data_inicio_atividade")), "cnae", cnae,
		"email", blank(s("email")), "phone", digits(s("ddd_telefone_1")),
		"address", core.Obj("zipCode", digits(s("cep")), "street", blank(street), "number", blank(s("numero")),
			"complement", blank(s("complemento")), "district", blank(s("bairro")), "city", blank(s("municipio")),
			"cityIbgeCode", orNil(s("codigo_municipio_ibge")), "state", orNil(s("uf"))))
	l.cnpjs.put(cnpj, data)
	return data, nil
}

func (l *Lookups) Cities(ctx context.Context, state string) (any, error) {
	key := "cities:" + state
	if found, ok := l.lists.get(key); ok {
		return found, nil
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
	list := []any{}
	for _, c := range cities {
		list = append(list, core.Obj("ibgeCode", c.ID.String(), "name", orNil(c.Nome)))
	}
	l.lists.put(key, list)
	return list, nil
}

// Banks are only the banks with a COMPE code, by code
func (l *Lookups) Banks(ctx context.Context) (any, error) {
	if found, ok := l.lists.get("banks"); ok {
		return found, nil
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
	type coded struct {
		code                 string
		name, fullName, ispb *string
	}
	var list []coded
	for _, b := range banks {
		if b.Code == nil {
			continue
		}
		n, err := b.Code.Int64()
		if err != nil {
			continue
		}
		list = append(list, coded{fmt.Sprintf("%03d", n), b.Name, b.FullName, b.ISPB})
	}
	sort.SliceStable(list, func(i, j int) bool { return list[i].code < list[j].code })
	out := []any{}
	for _, b := range list {
		out = append(out, core.Obj("code", b.code, "name", orNil(b.name), "fullName", orNil(b.fullName), "ispb", orNil(b.ispb)))
	}
	l.lists.put("banks", out)
	return out, nil
}
