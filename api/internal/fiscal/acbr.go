package fiscal

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"net/url"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

// ACBr is the client of the ACBr API (11 §2): the account of decisao.net, where every company
// is an empresa with its certificate. The OAuth token lasts 30 days and its endpoint takes 4
// requests an hour, so it is kept in acbr_token (sealed), shared by the replicas, and asked
// again only a day before its end or after a 401.
type ACBr struct {
	base, auth, id, secret string
	http                   *http.Client
	db                     *core.DB
	sealer                 *core.Sealer

	mu      sync.Mutex
	token   string
	expires time.Time

	cities sync.Map // codigo_ibge -> cityEntry
}

// NewACBr is the client of the settings, or nil when the emission is off (no credentials)
func NewACBr(s *core.Settings, db *core.DB, sealer *core.Sealer) *ACBr {
	if s.ACBrClientID == "" || s.ACBrClientSecret == "" {
		return nil
	}
	return &ACBr{base: s.ACBrBaseURL, auth: s.ACBrAuthURL, id: s.ACBrClientID, secret: s.ACBrClientSecret,
		http: &http.Client{Timeout: 30 * time.Second}, db: db, sealer: sealer}
}

// Unavailable is 503 fiscal_unavailable: no account of the ACBr API
func Unavailable() error {
	return core.NewProblem(http.StatusServiceUnavailable, "fiscal_unavailable", "Emissão fiscal indisponível",
		"A emissão de notas fiscais não está disponível no momento. Fale com o suporte.")
}

// acbrError is an answer of the ACBr API other than 2xx
type acbrError struct {
	status  int
	code    string
	message string
}

func (e *acbrError) Error() string {
	return fmt.Sprintf("ACBr API %d %s: %s", e.status, e.code, e.message)
}

// IsNotFound is a 404 of the ACBr API
func IsNotFound(err error) bool {
	var e *acbrError
	return errors.As(err, &e) && e.status == http.StatusNotFound
}

// Problem is the error of the ACBr API as the clients read it: what it refused (4xx) is 422
// with its message; no credits is 503; the rest is 502
func Problem(err error) error {
	var e *acbrError
	if !errors.As(err, &e) {
		var p *core.Problem
		if errors.As(err, &p) {
			return err
		}
		slog.Warn("ACBr API", "error", err)
		return core.NewProblem(http.StatusBadGateway, "fiscal_provider_error", "Falha na ACBr API",
			"O serviço de emissão não respondeu. Tente de novo em instantes.")
	}
	switch {
	case e.status == http.StatusPaymentRequired:
		slog.Error("ACBr API: no credits", "code", e.code, "message", e.message)
		return core.NewProblem(http.StatusServiceUnavailable, "fiscal_credits_exhausted", "Emissão fiscal indisponível",
			"A emissão de notas está suspensa no momento. Fale com o suporte.")
	case e.status >= 400 && e.status < 500 && e.status != http.StatusUnauthorized && e.status != http.StatusTooManyRequests:
		return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_rejected", "Recusado pela ACBr API", e.message)
	}
	slog.Warn("ACBr API", "status", e.status, "code", e.code, "message", e.message)
	return core.NewProblem(http.StatusBadGateway, "fiscal_provider_error", "Falha na ACBr API",
		"O serviço de emissão não respondeu como esperado. Tente de novo em instantes.")
}

// errorOf reads the body of an error: {"error": {"code", "message", "errors": [{"message"}]}},
// or a message at the top
func errorOf(status int, data []byte) *acbrError {
	var body struct {
		Error *struct {
			Code    string `json:"code"`
			Message string `json:"message"`
			Errors  []struct {
				Message string `json:"message"`
			} `json:"errors"`
		} `json:"error"`
		Message string `json:"message"`
		Detail  string `json:"detail"`
	}
	e := &acbrError{status: status}
	if json.Unmarshal(data, &body) == nil {
		if body.Error != nil {
			e.code = body.Error.Code
			parts := []string{}
			if m := strings.TrimSpace(body.Error.Message); m != "" {
				parts = append(parts, m)
			}
			for _, x := range body.Error.Errors {
				if m := strings.TrimSpace(x.Message); m != "" {
					parts = append(parts, m)
				}
			}
			e.message = strings.Join(parts, " ")
		}
		if e.message == "" {
			e.message = strings.TrimSpace(body.Message + " " + body.Detail)
		}
	}
	if e.message == "" {
		text := strings.TrimSpace(string(data))
		if len(text) > 300 {
			text = text[:300]
		}
		e.message = text
	}
	if e.message == "" {
		e.message = http.StatusText(status)
	}
	return e
}

// bearer is the token: the one in memory, the one of acbr_token, or a new one. stale is a
// token the API refused, never used again. The OAuth HTTP call runs outside any DB transaction
// so pool connections and advisory locks are never held across network I/O.
func (a *ACBr) bearer(ctx context.Context, stale string) (string, error) {
	a.mu.Lock()
	defer a.mu.Unlock()
	fresh := func(token string, expires time.Time) bool {
		return token != "" && token != stale && time.Until(expires) > 24*time.Hour
	}
	if fresh(a.token, a.expires) {
		return a.token, nil
	}
	// Short read outside any transaction
	if conn, err := a.db.Acquire(ctx); err != nil {
		return "", err
	} else {
		var sealed string
		var expires time.Time
		qErr := conn.QueryRow(ctx, "select access_token, expires_at from acbr_token where id = 1").Scan(&sealed, &expires)
		conn.Release()
		if qErr != nil && !errors.Is(qErr, pgx.ErrNoRows) {
			return "", qErr
		}
		if qErr == nil {
			if token, err := a.sealer.Open(sealed); err == nil && fresh(token, expires) {
				a.token, a.expires = token, expires
				return token, nil
			}
		}
	}
	// Fetch new OAuth token with no DB connection or transaction held
	token, expires, err := a.newToken(ctx)
	if err != nil {
		return "", err
	}
	sealed, sealErr := a.sealer.Seal(token)
	if sealErr != nil {
		slog.Warn("acbr token seal failed", "err", sealErr)
	} else {
		saveCtx := context.WithoutCancel(ctx)
		conn, err := a.db.Acquire(saveCtx)
		if err != nil {
			return "", err
		}
		defer conn.Release()
		tx, err := conn.Begin(saveCtx)
		if err != nil {
			return "", err
		}
		defer tx.Rollback(saveCtx)
		if _, err := tx.Exec(saveCtx, "select pg_advisory_xact_lock(hashtext('acbr_token'))"); err != nil {
			return "", err
		}
		if _, err := tx.Exec(saveCtx, `insert into acbr_token (id, access_token, expires_at, updated_at) values (1, $1, $2, now())
			on conflict (id) do update set access_token = excluded.access_token, expires_at = excluded.expires_at, updated_at = now()`,
			sealed, expires); err != nil {
			return "", err
		}
		if err := tx.Commit(saveCtx); err != nil {
			return "", err
		}
	}
	a.token, a.expires = token, expires
	return token, nil
}

// newToken asks the endpoint of tokens (client_credentials)
func (a *ACBr) newToken(ctx context.Context) (string, time.Time, error) {
	form := url.Values{"grant_type": {"client_credentials"}, "client_id": {a.id}, "client_secret": {a.secret},
		"scope": {"empresa nfe nfse"}}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, a.auth, strings.NewReader(form.Encode()))
	if err != nil {
		return "", time.Time{}, err
	}
	request.Header.Set("Content-Type", "application/x-www-form-urlencoded")
	request.Header.Set("Accept", "application/json")
	response, err := a.http.Do(request)
	if err != nil {
		return "", time.Time{}, err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, 1<<20))
	if err != nil {
		return "", time.Time{}, err
	}
	if response.StatusCode != http.StatusOK {
		// The body of a refused token says why (invalid_client), never the secret
		return "", time.Time{}, fmt.Errorf("ACBr token: %d %s", response.StatusCode, strings.TrimSpace(string(data)))
	}
	var body struct {
		AccessToken string `json:"access_token"`
		ExpiresIn   int64  `json:"expires_in"`
	}
	if err := json.Unmarshal(data, &body); err != nil || body.AccessToken == "" {
		return "", time.Time{}, errors.New("ACBr token: no access_token in the answer")
	}
	if body.ExpiresIn <= 0 {
		body.ExpiresIn = 30 * 24 * 3600
	}
	return body.AccessToken, time.Now().Add(time.Duration(body.ExpiresIn) * time.Second), nil
}

// do sends a request with JSON (or none) and decodes the JSON of the answer into out (a
// *[]byte takes the body as it is: a PDF, an XML). A 401
// asks a new token once; a 429 waits for its Retry-After (up to 5 s) once.
func (a *ACBr) do(ctx context.Context, method, path string, body, out any) error {
	var payload []byte
	if body != nil {
		var err error
		if payload, err = json.Marshal(body); err != nil {
			return err
		}
	}
	stale := ""
	for attempt := 0; ; attempt++ {
		token, err := a.bearer(ctx, stale)
		if err != nil {
			return err
		}
		var reader io.Reader
		if payload != nil {
			reader = bytes.NewReader(payload)
		}
		request, err := http.NewRequestWithContext(ctx, method, a.base+path, reader)
		if err != nil {
			return err
		}
		request.Header.Set("Authorization", "Bearer "+token)
		if _, raw := out.(*[]byte); raw {
			request.Header.Set("Accept", "*/*")
		} else {
			request.Header.Set("Accept", "application/json")
		}
		if payload != nil {
			request.Header.Set("Content-Type", "application/json")
		}
		response, err := a.http.Do(request)
		if err != nil {
			return err
		}
		data, err := io.ReadAll(io.LimitReader(response.Body, 8<<20))
		response.Body.Close()
		if err != nil {
			return err
		}
		switch {
		case response.StatusCode == http.StatusUnauthorized && attempt == 0:
			stale = token
			continue
		case response.StatusCode == http.StatusTooManyRequests && attempt == 0:
			wait, _ := strconv.Atoi(response.Header.Get("Retry-After"))
			wait = min(max(wait, 1), 5)
			select {
			case <-ctx.Done():
				return ctx.Err()
			case <-time.After(time.Duration(wait) * time.Second):
			}
			continue
		case response.StatusCode >= 300:
			e := errorOf(response.StatusCode, data)
			slog.Info("ACBr API", "method", method, "path", redact(path), "status", e.status, "code", e.code,
				"request", response.Header.Get("x-request-id"))
			return e
		}
		if raw, ok := out.(*[]byte); ok {
			*raw = data
			return nil
		}
		if out == nil || len(bytes.TrimSpace(data)) == 0 {
			return nil
		}
		return json.Unmarshal(data, out)
	}
}

// A CPF, or a CNPJ (alphanumeric from July 2026)
var cnpjLike = regexp.MustCompile(`^[0-9A-Z]{14}$|^[0-9]{11}$`)

// redact is the path without the CNPJ of the company, for the log
func redact(path string) string {
	parts := strings.Split(path, "/")
	for i, p := range parts {
		if cnpjLike.MatchString(p) {
			parts[i] = "{cpf_cnpj}"
		}
	}
	return strings.Join(parts, "/")
}

// ---- the empresa of a company and its configuration

// Address is the endereco of an empresa
type Address struct {
	Street     string `json:"logradouro"`
	Number     string `json:"numero"`
	Complement string `json:"complemento,omitempty"`
	District   string `json:"bairro"`
	CityCode   string `json:"codigo_municipio"`
	City       string `json:"cidade,omitempty"`
	State      string `json:"uf"`
	Country    string `json:"codigo_pais"`
	CountryNm  string `json:"pais"`
	ZipCode    string `json:"cep"`
}

// Empresa is a company as the ACBr API keeps it
type Empresa struct {
	CNPJ                  string  `json:"cpf_cnpj"`
	StateRegistration     string  `json:"inscricao_estadual,omitempty"`
	MunicipalRegistration string  `json:"inscricao_municipal,omitempty"`
	LegalName             string  `json:"nome_razao_social"`
	TradeName             string  `json:"nome_fantasia,omitempty"`
	Phone                 string  `json:"fone,omitempty"`
	Email                 string  `json:"email"`
	Address               Address `json:"endereco"`
}

// SaveEmpresa writes the empresa: PUT replaces it, POST creates it when it is not there yet
func (a *ACBr) SaveEmpresa(ctx context.Context, e *Empresa) error {
	err := a.do(ctx, http.MethodPut, "/empresas/"+e.CNPJ, e, nil)
	if IsNotFound(err) {
		return a.do(ctx, http.MethodPost, "/empresas", e, nil)
	}
	return err
}

// ConfigNFe is the configuration of the NF-e of an empresa
type ConfigNFe struct {
	CRT         int    `json:"CRT"`
	Environment string `json:"ambiente"`
}

func (a *ACBr) ConfigureNFe(ctx context.Context, cnpj string, c *ConfigNFe) error {
	return a.do(ctx, http.MethodPut, "/empresas/"+cnpj+"/nfe", c, nil)
}

// RegTrib is the tax regime of the NFS-e
// ConfigNFCe is the configuration of the NFC-e at the ACBr API: the CSC of the SEFAZ (QR code
// version 2), or id 0 and "" (version 3, NT 2025.001, without CSC)
type ConfigNFCe struct {
	CRT         int    `json:"CRT"`
	Environment string `json:"ambiente"`
	SEFAZ       CSC    `json:"sefaz"`
}

// CSC is the código de segurança do contribuinte
type CSC struct {
	ID   int    `json:"id_csc"`
	Code string `json:"csc"`
}

// ConfigureNFCe is PUT /empresas/{cnpj}/nfce
func (a *ACBr) ConfigureNFCe(ctx context.Context, cnpj string, c *ConfigNFCe) error {
	return a.do(ctx, http.MethodPut, "/empresas/"+url.PathEscape(cnpj)+"/nfce", c, nil)
}

type RegTrib struct {
	OpSimpNac   int  `json:"opSimpNac"`
	RegApTribSN *int `json:"regApTribSN,omitempty"`
	RegEspTrib  int  `json:"regEspTrib"`
}

// Prefecture is the login of the prefecture, for the cities that do not take the certificate
type Prefecture struct {
	Login    string `json:"login,omitempty"`
	Password string `json:"senha,omitempty"`
	Token    string `json:"token,omitempty"`
}

// ConfigNFSe is the configuration of the NFS-e of an empresa: the ACBr API numbers the DPS
type ConfigNFSe struct {
	RegTrib     RegTrib     `json:"regTrib"`
	Prefecture  *Prefecture `json:"prefeitura,omitempty"`
	AutoNumber  bool        `json:"numeracao_automatica"`
	Environment string      `json:"ambiente"`
}

func (a *ACBr) ConfigureNFSe(ctx context.Context, cnpj string, c *ConfigNFSe) error {
	return a.do(ctx, http.MethodPut, "/empresas/"+cnpj+"/nfse", c, nil)
}

// Certificate is what the ACBr API answers of a certificate
type Certificate struct {
	Serial     string    `json:"serial_number"`
	Issuer     string    `json:"issuer_name"`
	ValidFrom  time.Time `json:"not_valid_before"`
	ValidUntil time.Time `json:"not_valid_after"`
	Thumbprint string    `json:"thumbprint"`
	Subject    string    `json:"subject_name"`
	CNPJ       string    `json:"cpf_cnpj"`
	Name       string    `json:"nome_razao_social"`
}

// PutCertificate sends the A1 (.pfx) and its password; neither is kept here
func (a *ACBr) PutCertificate(ctx context.Context, cnpj string, pfx []byte, password string) (*Certificate, error) {
	var c Certificate
	err := a.do(ctx, http.MethodPut, "/empresas/"+cnpj+"/certificado",
		map[string]any{"certificado": pfx, "password": password}, &c)
	if err != nil {
		return nil, err
	}
	return &c, nil
}

// DeleteCertificate removes the certificate (none is fine)
func (a *ACBr) DeleteCertificate(ctx context.Context, cnpj string) error {
	err := a.do(ctx, http.MethodDelete, "/empresas/"+cnpj+"/certificado", nil, nil)
	if IsNotFound(err) {
		return nil
	}
	return err
}

// City is what the NFS-e of a municipality needs: its provider, environments and credentials
type City struct {
	IBGECode     string   `json:"codigo_ibge"`
	State        string   `json:"uf"`
	Name         string   `json:"municipio"`
	Provider     string   `json:"provedor"`
	Environments []string `json:"ambientes"`
	Credentials  []string `json:"credenciais"`
}

type cityEntry struct {
	city *City // nil: the city is not served
	at   time.Time
}

// ErrCityNotServed is a municipality without NFS-e at the ACBr API
var ErrCityNotServed = errors.New("city not served")

// City is the municipality of the IBGE code, kept a day
func (a *ACBr) City(ctx context.Context, ibge string) (*City, error) {
	if v, ok := a.cities.Load(ibge); ok {
		if e := v.(cityEntry); time.Since(e.at) < 24*time.Hour {
			if e.city == nil {
				return nil, ErrCityNotServed
			}
			return e.city, nil
		}
	}
	var c City
	err := a.do(ctx, http.MethodGet, "/nfse/cidades/"+url.PathEscape(ibge), nil, &c)
	if IsNotFound(err) {
		a.cities.Store(ibge, cityEntry{at: time.Now()})
		return nil, ErrCityNotServed
	}
	if err != nil {
		return nil, err
	}
	if c.Environments == nil {
		c.Environments = []string{}
	}
	if c.Credentials == nil {
		c.Credentials = []string{}
	}
	a.cities.Store(ibge, cityEntry{city: &c, at: time.Now()})
	return &c, nil
}

// ---- the NFS-e (11 §6)

// Message is a message of the SEFAZ or of the prefecture about a document
type Message struct {
	Code        string `json:"codigo"`
	Description string `json:"descricao"`
	Correction  string `json:"correcao,omitempty"`
}

// NFSe is a nota of the ACBr API: status processando, autorizada, negada, cancelada,
// substituida or erro
type NFSe struct {
	ID               string    `json:"id"`
	Status           string    `json:"status"`
	Number           string    `json:"numero"`
	VerificationCode string    `json:"codigo_verificacao"`
	LinkURL          string    `json:"link_url"`
	IssuedAt         string    `json:"data_emissao"`
	Messages         []Message `json:"mensagens"`
	DPS              *struct {
		Series string `json:"serie"`
		Number string `json:"nDPS"`
	} `json:"DPS"`
}

// Cancellation is the cancelamento of an NFS-e: pendente, concluido, rejeitado or erro
type Cancellation struct {
	ID       string    `json:"id"`
	Status   string    `json:"status"`
	Messages []Message `json:"mensagens"`
}

// IssueNFSe sends a DPS (POST /nfse/dps)
func (a *ACBr) IssueNFSe(ctx context.Context, dps json.RawMessage) (*NFSe, error) {
	var n NFSe
	return &n, a.do(ctx, http.MethodPost, "/nfse/dps", dps, &n)
}

// NFSe is the nota as the ACBr API has it now
func (a *ACBr) NFSe(ctx context.Context, id string) (*NFSe, error) {
	var n NFSe
	return &n, a.do(ctx, http.MethodGet, "/nfse/"+url.PathEscape(id), nil, &n)
}

// CancelNFSe asks the cancellation (the code only where the prefecture asks one)
func (a *ACBr) CancelNFSe(ctx context.Context, id, code, reason string) (*Cancellation, error) {
	body := map[string]string{"motivo": reason}
	if code != "" {
		body["codigo"] = code
	}
	var c Cancellation
	return &c, a.do(ctx, http.MethodPost, "/nfse/"+url.PathEscape(id)+"/cancelamento", body, &c)
}

// NFSeCancellation is the state of the cancellation asked
func (a *ACBr) NFSeCancellation(ctx context.Context, id string) (*Cancellation, error) {
	var c Cancellation
	return &c, a.do(ctx, http.MethodGet, "/nfse/"+url.PathEscape(id)+"/cancelamento", nil, &c)
}

// File is the PDF (DANFE, DANFSe) or the XML of an authorized nota; kind is "nfe" or "nfse"
func (a *ACBr) File(ctx context.Context, kind, id, what string) ([]byte, error) {
	var data []byte
	return data, a.do(ctx, http.MethodGet, "/"+kind+"/"+url.PathEscape(id)+"/"+what, nil, &data)
}

// Email sends the nota by e-mail (no address: the one of the customer)
func (a *ACBr) Email(ctx context.Context, kind, id string, emails []string) error {
	to := make([]map[string]string, len(emails))
	for i, e := range emails {
		to[i] = map[string]string{"email": e}
	}
	return a.do(ctx, http.MethodPost, "/"+kind+"/"+url.PathEscape(id)+"/email", map[string]any{"destinatarios": to}, nil)
}

// NFe is an NF-e of the ACBr API (a Dfe): status pendente, autorizado, rejeitado, denegado,
// cancelado or erro; the answer of the SEFAZ in autorizacao
type NFe struct {
	ID            string `json:"id"`
	Status        string `json:"status"`
	Series        int    `json:"serie"`
	Number        int    `json:"numero"`
	Key           string `json:"chave"`
	IssuedAt      string `json:"data_emissao"`
	Authorization *Event `json:"autorizacao"`
}

// Event is an answer of the SEFAZ: the authorization of an NF-e or its cancellation, with
// status pendente, registrado, rejeitado or erro
type Event struct {
	ID          string `json:"id"`
	Status      string `json:"status"`
	StatusCode  int    `json:"codigo_status"`
	Reason      string `json:"motivo_status"`
	MessageCode int    `json:"codigo_mensagem"`
	Message     string `json:"mensagem"`
	// Of a registered event (a CC-e, an inutilização)
	Protocol string `json:"numero_protocolo"`
	Sequence int    `json:"numero_sequencial"`
}

// Messages are what the SEFAZ said: the status and its reason, and the message to the issuer
func (e *Event) Messages() []Message {
	if e == nil {
		return nil
	}
	var list []Message
	if e.Reason != "" {
		list = append(list, Message{Code: strconv.Itoa(e.StatusCode), Description: e.Reason})
	}
	if e.Message != "" {
		list = append(list, Message{Code: strconv.Itoa(e.MessageCode), Description: e.Message})
	}
	return list
}

// IssueNFe sends an NF-e (POST /nfe) or an NFC-e (POST /nfce); kind is "nfe" or "nfce"
func (a *ACBr) IssueNFe(ctx context.Context, kind string, body json.RawMessage) (*NFe, error) {
	var n NFe
	return &n, a.do(ctx, http.MethodPost, "/"+kind, body, &n)
}

// NFe is the NF-e (or NFC-e) as the ACBr API has it now
func (a *ACBr) NFe(ctx context.Context, kind, id string) (*NFe, error) {
	var n NFe
	return &n, a.do(ctx, http.MethodGet, "/"+kind+"/"+url.PathEscape(id), nil, &n)
}

// CancelNFe asks the SEFAZ the cancellation, with the justificativa (15 to 255 characters)
func (a *ACBr) CancelNFe(ctx context.Context, kind, id, reason string) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodPost, "/"+kind+"/"+url.PathEscape(id)+"/cancelamento", map[string]string{"justificativa": reason}, &e)
}

// NFeCancellation is the state of the cancellation asked
func (a *ACBr) NFeCancellation(ctx context.Context, kind, id string) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodGet, "/"+kind+"/"+url.PathEscape(id)+"/cancelamento", nil, &e)
}

// CorrectNFe asks a carta de correção of an authorized NF-e (POST /nfe/{id}/carta-correcao)
func (a *ACBr) CorrectNFe(ctx context.Context, id, text string) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodPost, "/nfe/"+url.PathEscape(id)+"/carta-correcao", map[string]string{"correcao": text}, &e)
}

// NFeEvent is an event of an NF-e (a CC-e) as the ACBr API has it now
func (a *ACBr) NFeEvent(ctx context.Context, id string) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodGet, "/nfe/eventos/"+url.PathEscape(id), nil, &e)
}

// Inutilize asks the inutilização of numbers of NF-e (POST /nfe/inutilizacoes) or NFC-e
// (POST /nfce/inutilizacoes)
func (a *ACBr) Inutilize(ctx context.Context, kind string, body map[string]any) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodPost, "/"+kind+"/inutilizacoes", body, &e)
}

// Inutilization is an inutilização as the ACBr API has it now
func (a *ACBr) Inutilization(ctx context.Context, kind, id string) (*Event, error) {
	var e Event
	return &e, a.do(ctx, http.MethodGet, "/"+kind+"/inutilizacoes/"+url.PathEscape(id), nil, &e)
}

// EventFile is the PDF or the XML of an event; base is "/nfe/eventos/" or "/nfe/inutilizacoes/"
func (a *ACBr) EventFile(ctx context.Context, base, id, what string) ([]byte, error) {
	var data []byte
	return data, a.do(ctx, http.MethodGet, base+url.PathEscape(id)+"/"+what, nil, &data)
}
