package fiscal

import (
	"context"
	"errors"
	"net/http"
	"net/url"
	"strings"
	"time"

	"github.com/google/uuid"

	"decisao/internal/core"
)

// The distribution of the DF-e (11 §13): the XML of an NF-e issued to the company, by its
// key, for the receipt of a purchase. The SEFAZ gives the whole note (procNFe) only after the
// recipient's manifestation; before it, a summary (resNFe). Seeing only the summary, the API
// registers the ciência da operação (210210), which frees the download, and asks the user to
// try again in a few minutes. The notes of suppliers are real ones: always production.

// DistDocument is a document distributed to the company
type DistDocument struct {
	ID      string  `json:"id"`
	Schema  string  `json:"schema"`
	Kind    *string `json:"tipo_documento"`
	Key     *string `json:"chave_acesso"`
	Summary *bool   `json:"resumo"`
}

// Distribution is a request of distribution
type Distribution struct {
	ID        string         `json:"id"`
	Status    string         `json:"status"`
	Code      *int           `json:"codigo_status"`
	Reason    *string        `json:"motivo_status"`
	Documents []DistDocument `json:"documentos"`
}

// DistributedDocuments are the documents already distributed with the key
func (a *ACBr) DistributedDocuments(ctx context.Context, cnpj, environment, key string) ([]DistDocument, error) {
	q := url.Values{"cpf_cnpj": {cnpj}, "ambiente": {environment}, "chave_acesso": {key}, "$top": {"50"}}
	var list struct {
		Data []DistDocument `json:"data"`
	}
	return list.Data, a.do(ctx, http.MethodGet, "/distribuicao/nfe/documentos?"+q.Encode(), nil, &list)
}

// Distribute asks the SEFAZ for the documents of the key (cons-chave)
func (a *ACBr) Distribute(ctx context.Context, cnpj, environment, key string) (*Distribution, error) {
	var d Distribution
	body := map[string]any{"cpf_cnpj": cnpj, "ambiente": environment, "tipo_consulta": "cons-chave", "cons_chave": key}
	return &d, a.do(ctx, http.MethodPost, "/distribuicao/nfe", body, &d)
}

// DistributionStatus is the state of a request of distribution
func (a *ACBr) DistributionStatus(ctx context.Context, id string) (*Distribution, error) {
	var d Distribution
	return &d, a.do(ctx, http.MethodGet, "/distribuicao/nfe/"+url.PathEscape(id), nil, &d)
}

// DistributedXML is the XML of a distributed document
func (a *ACBr) DistributedXML(ctx context.Context, id string) ([]byte, error) {
	var data []byte
	return data, a.do(ctx, http.MethodGet, "/distribuicao/nfe/documentos/"+url.PathEscape(id)+"/xml", nil, &data)
}

// Manifest registers the manifestation of the recipient (210210 ciência da operação)
func (a *ACBr) Manifest(ctx context.Context, cnpj, environment, key, event string) error {
	body := map[string]any{"cpf_cnpj": cnpj, "ambiente": environment, "chave_acesso": key, "tipo_evento": event}
	return a.do(ctx, http.MethodPost, "/distribuicao/nfe/manifestacoes", body, nil)
}

// DistributionPoll is the wait between the checks of a distribution still processing, and
// how many times it is checked before giving up (a variable for the tests)
var DistributionPoll, DistributionChecks = time.Second, 8

// whole is the complete note of the key among the documents (not a summary nor an event)
func whole(docs []DistDocument, key string) *DistDocument {
	for i := range docs {
		d := &docs[i]
		if d.Key == nil || *d.Key != key || (d.Summary != nil && *d.Summary) || (d.Kind != nil && *d.Kind != "nota") {
			continue
		}
		if strings.HasPrefix(strings.ToLower(d.Schema), "procnfe") {
			return d
		}
	}
	return nil
}

func summarized(docs []DistDocument, key string) bool {
	for _, d := range docs {
		if d.Key != nil && *d.Key == key && d.Summary != nil && *d.Summary {
			return true
		}
	}
	return false
}

func distributionProblem(status int, code, title, detail string) error {
	return core.NewProblem(status, code, title, detail)
}

// PurchaseXML is the XML of the NF-e of the key, issued to the company (tenant): from the
// documents already distributed, or asked to the SEFAZ now. 422 fiscal_not_ready without a
// valid certificate; 409 nfe_awaiting_manifest when the SEFAZ gave only the summary (the
// ciência is registered: the XML comes a few minutes later); 422 nfe_not_found when the
// SEFAZ has nothing for the company with the key.
func PurchaseXML(ctx context.Context, app *core.App, tenant string, actor uuid.UUID, key string) ([]byte, error) {
	h := &handlers{app: app, acbr: clientOf(app)}
	if h.acbr == nil {
		return nil, core.NewProblem(http.StatusServiceUnavailable, "fiscal_unavailable", "Busca na SEFAZ indisponível",
			"A busca de notas pela chave não está disponível no momento. Importe o arquivo XML da nota.")
	}
	var s *settings
	if err := app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		s, err = load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return nil, err
	}
	switch {
	case s.CertificateValidUntil == nil:
		return nil, notReady("Para buscar a nota pela chave na SEFAZ, envie o certificado digital A1 em Configurações › Fiscal.")
	case !time.Now().Before(*s.CertificateValidUntil):
		return nil, notReady("O certificado digital venceu. Envie o novo em Configurações › Fiscal para buscar a nota pela chave.")
	}
	if err := h.synced(ctx, tenant, actor); err != nil {
		return nil, err
	}
	a := h.acbr
	download := func(d *DistDocument) ([]byte, error) {
		data, err := a.DistributedXML(ctx, d.ID)
		if err != nil {
			return nil, Problem(err)
		}
		return data, nil
	}
	docs, err := a.DistributedDocuments(ctx, tenant, Production, key)
	if err != nil {
		return nil, Problem(err)
	}
	if d := whole(docs, key); d != nil {
		return download(d)
	}
	dist, err := a.Distribute(ctx, tenant, Production, key)
	if err != nil {
		return nil, Problem(err)
	}
	for check := 0; dist.Status == "processando" && check < DistributionChecks; check++ {
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case <-time.After(DistributionPoll):
		}
		if dist, err = a.DistributionStatus(ctx, dist.ID); err != nil {
			return nil, Problem(err)
		}
	}
	reason := ""
	if dist.Reason != nil {
		reason = strings.TrimSpace(*dist.Reason)
	}
	switch dist.Status {
	case "processando":
		return nil, distributionProblem(http.StatusConflict, "nfe_distribution_pending", "A SEFAZ ainda não respondeu",
			"A consulta da nota na SEFAZ ainda está em andamento. Tente de novo em instantes.")
	case "erro":
		detail := "A SEFAZ não atendeu a consulta da nota."
		if reason != "" {
			detail += " " + reason
		}
		return nil, distributionProblem(http.StatusUnprocessableEntity, "nfe_not_found", "Nota não encontrada", detail)
	}
	if d := whole(dist.Documents, key); d != nil {
		return download(d)
	}
	if summarized(dist.Documents, key) || summarized(docs, key) {
		if err := a.Manifest(ctx, tenant, Production, key, "210210"); err != nil {
			// Already manifested: the SEFAZ has yet to release the XML
			var e *acbrError
			if !errors.As(err, &e) || e.status >= 500 || e.status == http.StatusUnauthorized {
				return nil, Problem(err)
			}
		}
		return nil, distributionProblem(http.StatusConflict, "nfe_awaiting_manifest", "Aguardando a SEFAZ",
			"A SEFAZ enviou só o resumo da nota. Registramos a ciência da operação, que libera o XML completo em alguns minutos: tente de novo depois.")
	}
	detail := "A SEFAZ não tem uma NF-e com essa chave destinada a esta empresa."
	if reason != "" {
		detail += " (" + reason + ")"
	}
	return nil, distributionProblem(http.StatusUnprocessableEntity, "nfe_not_found", "Nota não encontrada", detail)
}
