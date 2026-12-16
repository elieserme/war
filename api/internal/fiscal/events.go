package fiscal

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

// The events of the NF-e (11 §11.4): the carta de correção (CC-e) of an authorized NF-e and the
// inutilização of numbers never used. Each is kept as pending, sent to the ACBr API by the
// request and followed by the job of the documents until the SEFAZ registers or rejects it.

// Statuses of an event
const (
	Registered = "registered"
)

type event struct {
	Tenant      string
	ID          uuid.UUID
	Kind        string
	Environment string
	DocumentID  *uuid.UUID
	Sequence    *int16
	// Model is 55 (NF-e) or 65 (NFC-e): the numbering of an inutilização
	Model       int16
	Series      *int16
	NumberStart *int32
	NumberEnd   *int32
	Year        *int16
	Text        string
	Status      string
	ACBrID      *string
	Protocol    *string
	Messages    []Message
	XMLPath     *string
	PDFPath     *string
	CreatedAt   time.Time
	CreatedBy   *uuid.UUID
}

const eventColumns = `tenant_id, id, kind, environment, document_id, sequence, series, number_start, number_end, year,
	text, status, acbr_id, protocol, messages, xml_path, pdf_path, created_at, created_by, model`

func scanEvent(row pgx.Row) (*event, error) {
	var e event
	var messages []byte
	err := row.Scan(&e.Tenant, &e.ID, &e.Kind, &e.Environment, &e.DocumentID, &e.Sequence, &e.Series, &e.NumberStart,
		&e.NumberEnd, &e.Year, &e.Text, &e.Status, &e.ACBrID, &e.Protocol, &messages, &e.XMLPath, &e.PDFPath,
		&e.CreatedAt, &e.CreatedBy, &e.Model)
	if err != nil {
		return nil, err
	}
	return &e, json.Unmarshal(messages, &e.Messages)
}

func loadEvent(ctx context.Context, q core.Querier, tenant string, id uuid.UUID) (*event, error) {
	e, err := scanEvent(q.QueryRow(ctx, "select "+eventColumns+" from fiscal_event where tenant_id = $1 and id = $2", tenant, id))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	return e, core.DBErr(err)
}

func (e *event) view() *core.Object {
	list := []any{}
	for _, m := range e.Messages {
		list = append(list, core.Obj("code", m.Code, "description", m.Description, "correction", nonEmpty(m.Correction)))
	}
	o := core.Obj("id", e.ID, "kind", e.Kind, "environment", e.Environment, "status", e.Status, "text", e.Text,
		"protocol", e.Protocol, "messages", list, "createdAt", e.CreatedAt)
	if e.Kind == "correction" {
		o.Set("documentId", e.DocumentID).Set("sequence", e.Sequence)
	} else {
		o.Set("model", e.kindOf()).Set("series", e.Series).Set("start", e.NumberStart).Set("end", e.NumberEnd).Set("year", e.Year)
	}
	return o
}

// kindOf is the kind of nota of the numbers of an inutilização: nfe or nfce (its path at the
// ACBr API)
func (e *event) kindOf() string {
	if e.Model == modelNFCe {
		return "nfce"
	}
	return "nfe"
}

// eventStatus is the status of an event of the ACBr API
func eventStatus(status string) string {
	switch status {
	case "registrado":
		return Registered
	case "rejeitado":
		return Rejected
	case "erro":
		return Failed
	}
	return Pending
}

func (e *event) apply(a *Event) {
	if a.ID != "" {
		e.ACBrID = &a.ID
	}
	e.Status = eventStatus(a.Status)
	if said := a.Messages(); said != nil {
		e.Messages = said
	}
	if a.Protocol != "" {
		e.Protocol = &a.Protocol
	}
	if a.Sequence > 0 && e.Kind == "correction" {
		n := int16(a.Sequence)
		e.Sequence = &n
	}
}

// followingEvent is when to ask the ACBr API again: every 30 s in the first hour, then every 10 min
func followingEvent(e *event, now time.Time) *time.Time {
	if e.Status != Pending {
		return nil
	}
	next := now.Add(30 * time.Second)
	if now.Sub(e.CreatedAt) > time.Hour {
		next = now.Add(10 * time.Minute)
	}
	return &next
}

// checkEvent sends a pending event never sent (with the access key of the NF-e or the numbers)
// or asks the ACBr API about it, and keeps the answer; after 24 h without one it is an error
func (h *handlers) checkEvent(ctx context.Context, tenant string, id uuid.UUID, actor uuid.UUID, now time.Time) (*event, error) {
	var e *event
	var nfe *string
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if e, err = loadEvent(ctx, q, tenant, id); err != nil || e.DocumentID == nil {
			return err
		}
		return core.DBErr(q.QueryRow(ctx, "select acbr_id from fiscal_document where tenant_id = $1 and id = $2",
			tenant, *e.DocumentID).Scan(&nfe))
	}); err != nil {
		return nil, err
	}
	if e.Status != Pending {
		return e, nil
	}
	var answer *Event
	var err error
	switch {
	case e.ACBrID == nil && e.Kind == "correction":
		answer, err = h.acbr.CorrectNFe(ctx, str(nfe), e.Text)
	case e.ACBrID == nil:
		answer, err = h.acbr.Inutilize(ctx, e.kindOf(), map[string]any{"ambiente": e.Environment, "cnpj": tenant, "ano": *e.Year % 100,
			"serie": *e.Series, "numero_inicial": *e.NumberStart, "numero_final": *e.NumberEnd, "justificativa": e.Text})
	case e.Kind == "correction":
		answer, err = h.acbr.NFeEvent(ctx, *e.ACBrID)
	default:
		answer, err = h.acbr.Inutilization(ctx, e.kindOf(), *e.ACBrID)
	}
	if err == nil {
		e.apply(answer)
	}
	if r, ok := refused(err); ok {
		e.Messages, e.Status, err = []Message{{Code: r.code, Description: r.message}}, Failed, nil
	}
	if err != nil {
		slog.Warn("A fiscal event was not checked", "event", e.ID, "error", err)
	}
	if e.Status == Pending && now.Sub(e.CreatedAt) > 24*time.Hour {
		e.Messages, e.Status = []Message{{Code: "timeout", Description: "Sem resposta da SEFAZ em 24 horas."}}, Failed
	}
	messages, err := json.Marshal(e.Messages)
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, actor)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	tx.Now = now
	if err := tx.X(`update fiscal_event set status = $3, acbr_id = $4, protocol = $5, messages = $6, sequence = $7,
		next_check_at = $8, updated_at = $9, updated_by = $10 where tenant_id = $1 and id = $2`, tenant, e.ID, e.Status,
		e.ACBrID, e.Protocol, messages, e.Sequence, followingEvent(e, now), now, tx.Actor); err != nil {
		return nil, err
	}
	return e, tx.Commit()
}

// rejectedEvent is 422 fiscal_rejected with what the SEFAZ said
func rejectedEvent(e *event, title, detail string) error {
	said := []string{}
	for _, m := range e.Messages {
		said = append(said, strings.TrimSpace(m.Code+" "+m.Description))
	}
	if len(said) > 0 {
		detail += " " + strings.Join(said, "; ")
	}
	return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_rejected", title, detail)
}

// corrections are the CC-e of an NF-e, the first one first
func corrections(ctx context.Context, q core.Querier, tenant string, document uuid.UUID) ([]any, error) {
	rows, err := q.Query(ctx, "select "+eventColumns+` from fiscal_event where tenant_id = $1 and document_id = $2
		order by created_at, id`, tenant, document)
	if err != nil {
		return nil, core.DBErr(err)
	}
	list := []any{}
	for rows.Next() {
		e, err := scanEvent(rows)
		if err != nil {
			rows.Close()
			return nil, core.DBErr(err)
		}
		list = append(list, e.view())
	}
	return list, core.DBErr(rows.Err())
}

// fullView is the document with its corrections (an NF-e), for the reading of one
func (h *handlers) fullView(ctx context.Context, d *document) (*core.Object, error) {
	o := d.view()
	if d.Kind != "nfe" || d.Platform {
		return o, nil
	}
	var list []any
	err := h.app.DB.Read(ctx, d.Tenant, func(q core.Querier) error {
		var err error
		list, err = corrections(ctx, q, d.Tenant, d.ID)
		return err
	})
	return o.Set("corrections", list), err
}

type correctionRequest struct {
	Text string `json:"text"`
}

// correctDocument is POST /v1/fiscal-documents/{id}/correction: a CC-e of an authorized NF-e
func (h *handlers) correctDocument(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r correctionRequest
	// The NF-e of another company is not found, whatever the body
	if err := body.ParseOptional(&r); err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.issue")
	if err != nil {
		return err
	}
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		d, err = loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	r.Text = strings.TrimSpace(r.Text)
	if n := core.Length(r.Text); n < 15 || n > 1000 {
		return core.Invalid("text", "A correção tem de 15 a 1000 caracteres.")
	}
	if strings.ContainsAny(r.Text, "\r\n\t") {
		return core.Invalid("text", "A correção é uma linha só, sem quebras.")
	}
	if d.Kind == "nfce" {
		return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_correction_nfce", "NFC-e sem carta de correção",
			"A NFC-e não tem carta de correção: cancele e emita outra.")
	}
	if d.Kind != "nfe" {
		return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_correction_nfse", "NFS-e sem carta de correção",
			"A NFS-e não tem carta de correção: cancele e emita outra, se a prefeitura permitir.")
	}
	if d.Status != Authorized || d.ACBrID == nil {
		return core.InvalidStatus(d.Status, "corrigir")
	}
	if h.acbr == nil {
		return Unavailable()
	}
	eventID := core.NewID()
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	// The NF-e locked: two corrections at the same time have different sequences
	if _, err := loadDocument(ctx, tx, tenant, id, true); err != nil {
		return err
	}
	var sent int16
	if err := tx.QueryRow(ctx, `select count(*) from fiscal_event where tenant_id = $1 and document_id = $2
		and status in ('pending', 'registered')`, tenant, id).Scan(&sent); err != nil {
		return core.DBErr(err)
	}
	if sent >= 20 {
		return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_correction_limit", "Limite de cartas de correção",
			"A NF-e já tem 20 cartas de correção, o máximo da SEFAZ.")
	}
	if err := checkPlan(ctx, tx, tenant); err != nil {
		return err
	}
	sequence := sent + 1
	if err := tx.X(`insert into fiscal_event (tenant_id, id, kind, environment, document_id, sequence, text, status,
		next_check_at, created_at, created_by, updated_at, updated_by)
		values ($1, $2, 'correction', $3, $4, $5, $6, 'pending', $7, $7, $8, $7, $8)`,
		tenant, eventID, d.Environment, id, sequence, r.Text, tx.Now, caller.UserID); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	e, err := h.checkEvent(ctx, tenant, eventID, caller.UserID, time.Now())
	if err != nil {
		return err
	}
	if e.Status == Rejected || e.Status == Failed {
		return rejectedEvent(e, "Carta de correção recusada", "A SEFAZ recusou a carta de correção.")
	}
	view, err := h.fullView(ctx, d)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

type inutilizationRequest struct {
	Series *int16 `json:"series"`
	Start  *int32 `json:"start"`
	End    *int32 `json:"end"`
	Reason string `json:"reason"`
	// Model is nfe (the default) or nfce
	Model *string `json:"model"`
}

// inutilize is POST /v1/fiscal/inutilizations: numbers of NF-e (or of NFC-e, model nfce) never
// used, inutilized at the SEFAZ in the environment of the nota
func (h *handlers) inutilize(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r inutilizationRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.manage")
	if err != nil {
		return err
	}
	var e core.Errors
	if r.Series != nil && (*r.Series < 0 || *r.Series > 999) {
		e.Add("series", "A série vai de 0 a 999.")
	}
	if r.Start == nil || *r.Start < 1 {
		e.Add("start", "Informe o primeiro número (a partir de 1).")
	}
	if r.End == nil || *r.End < 1 {
		e.Add("end", "Informe o último número.")
	} else if r.Start != nil && *r.End < *r.Start {
		e.Add("end", "O último número não pode ser menor que o primeiro.")
	} else if r.Start != nil && *r.End-*r.Start >= 1000 {
		e.Add("end", "No máximo 1000 números de uma vez.")
	}
	r.Reason = strings.TrimSpace(r.Reason)
	if n := core.Length(r.Reason); n < 15 || n > 255 {
		e.Add("reason", "O motivo tem de 15 a 255 caracteres.")
	}
	kind := "nfe"
	if r.Model != nil {
		kind = *r.Model
		if kind != "nfe" && kind != "nfce" {
			e.Add("model", "Use nfe ou nfce.")
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	ev, err := h.inutilizeNumbers(ctx, tenant, caller.UserID, inutilization{kind: kind, series: r.Series, start: *r.Start,
		end: *r.End, reason: r.Reason})
	if err != nil {
		return err
	}
	return core.Created(c, ev.view(), "/v1/fiscal-events/"+ev.ID.String())
}

// inutilization is a range of numbers to inutilize: of NF-e or NFC-e (kind), in the environment
// of the settings (or the one given: the PDV's nota off-line was numbered in it), in the series of
// the settings (or the one given)
type inutilization struct {
	kind        string
	environment string
	series      *int16
	start, end  int32
	reason      string
}

// inutilizeNumbers checks the numbers (never used by a nota nor inutilized, past the numbering of
// the API in its series), keeps the inutilização and sends it to the ACBr API: the event, or
// 422 fiscal_rejected when the SEFAZ refused it
func (h *handlers) inutilizeNumbers(ctx context.Context, tenant string, actor uuid.UUID, r inutilization) (*event, error) {
	kind := r.kind
	if h.acbr == nil {
		return nil, Unavailable()
	}
	co, err := h.company(ctx, tenant)
	if err != nil {
		return nil, err
	}
	var s *settings
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err = load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return nil, err
	}
	noun := "NF-e"
	if kind == "nfce" {
		noun = "NFC-e"
	}
	if (kind == "nfe" && !s.NFeEnabled) || (kind == "nfce" && !s.NFCeEnabled) {
		return nil, notReady("A emissão de " + noun + " não está ligada em Configurações › Fiscal.")
	}
	var lacks []string
	for _, m := range missing(co, s, time.Now()) {
		if text, ok := nfeMissing[m]; ok {
			lacks = append(lacks, text)
		}
	}
	if len(lacks) > 0 {
		return nil, notReady("Para inutilizar números, falta " + strings.Join(lacks, ", ") + ". Complete em Configurações › Fiscal.")
	}
	if err := h.synced(ctx, tenant, actor); err != nil {
		return nil, err
	}
	eventID := core.NewID()
	tx, err := core.Begin(ctx, h.app, tenant, actor)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	// The settings locked: no NF-e takes one of these numbers meanwhile
	if s, err = load(ctx, tx, tenant, true); err != nil {
		return nil, err
	}
	model, environment, series := int16(modelNFe), s.NFeEnvironment, s.NFeSeries
	configured := s.NFeSeries
	nextOf := map[string]int32{Homologation: s.NFeNextNumberHomologacao, Production: s.NFeNextNumberProducao}
	if kind == "nfce" {
		model, environment, series = modelNFCe, s.NFCeEnvironment, s.NFCeSeries
		configured = s.NFCeSeries
		nextOf = map[string]int32{Homologation: s.NFCeNextNumberHomologacao, Production: s.NFCeNextNumberProducao}
	}
	if r.environment != "" {
		environment = r.environment
	}
	if r.series != nil {
		series = *r.series
	}
	if next := nextOf[environment]; series == configured && r.end >= next {
		last := "nenhum número foi usado ainda"
		if next > 1 {
			last = fmt.Sprintf("o último é o %d", next-1)
		}
		return nil, core.Invalid("end", "Só números que a numeração já passou: "+last+".")
	}
	var used *string
	if err := tx.QueryRow(ctx, `select min(number::int)::text from fiscal_document where tenant_id = $1 and kind = $6
		and environment = $2 and series = $3 and number ~ '^[0-9]+$' and number::int between $4 and $5
		and status in ('pending', 'authorized', 'cancelling', 'cancelled', 'denied')`, tenant, environment,
		strconv.Itoa(int(series)), r.start, r.end, kind).Scan(&used); err != nil {
		return nil, core.DBErr(err)
	}
	if used != nil {
		return nil, core.Invalid("start", "O número "+*used+" já é de uma "+noun+".")
	}
	var taken bool
	if err := tx.QueryRow(ctx, `select exists (select 1 from fiscal_event where tenant_id = $1 and kind = 'inutilization'
		and model = $6 and environment = $2 and series = $3 and status in ('pending', 'registered')
		and number_start <= $5 and number_end >= $4)`, tenant, environment, series, r.start, r.end, model).Scan(&taken); err != nil {
		return nil, core.DBErr(err)
	}
	if taken {
		return nil, core.Invalid("start", "Parte desses números já foi inutilizada.")
	}
	if err := checkPlan(ctx, tx, tenant); err != nil {
		return nil, err
	}
	year := int16(tx.Now.In(brt).Year())
	if err := tx.X(`insert into fiscal_event (tenant_id, id, kind, environment, series, number_start, number_end, year, text,
		status, next_check_at, created_at, created_by, updated_at, updated_by, model)
		values ($1, $2, 'inutilization', $3, $4, $5, $6, $7, $8, 'pending', $9, $9, $10, $9, $10, $11)`,
		tenant, eventID, environment, series, r.start, r.end, year, r.reason, tx.Now, actor, model); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	ev, err := h.checkEvent(ctx, tenant, eventID, actor, time.Now())
	if err != nil {
		return nil, err
	}
	if ev.Status == Rejected || ev.Status == Failed {
		return nil, rejectedEvent(ev, "Inutilização recusada", "A SEFAZ recusou a inutilização.")
	}
	return ev, nil
}

// listInutilizations is GET /v1/fiscal/inutilizations: newest first
func (h *handlers) listInutilizations(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "fiscal.read")
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	items := []any{}
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, "select count(*) from fiscal_event where tenant_id = $1 and kind = 'inutilization'",
			tenant).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+eventColumns+` from fiscal_event where tenant_id = $1 and kind = 'inutilization'
			order by created_at desc, id desc limit $2 offset $3`, tenant, size, page*size)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			e, err := scanEvent(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, e.view())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// refreshEvent is POST /v1/fiscal-events/{id}/refresh: the ACBr API asked now
func (h *handlers) refreshEvent(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		_, err := loadEvent(ctx, q, tenant, id)
		return err
	}); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	e, err := h.checkEvent(ctx, tenant, id, caller.UserID, time.Now())
	if err != nil {
		return err
	}
	return core.OK(c, e.view())
}

// eventFile is GET /v1/fiscal-events/{id}/pdf and /xml: a link to the file of a registered
// event in the storage, downloaded from the ACBr API the first time
func (h *handlers) eventFile(c fiber.Ctx, kind string) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.read", "id")
	if err != nil {
		return err
	}
	var e *event
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		e, err = loadEvent(ctx, q, tenant, id)
		return err
	}); err != nil {
		return err
	}
	if e.Status != Registered || e.ACBrID == nil {
		return core.InvalidStatus(e.Status, "baixar")
	}
	path := e.PDFPath
	if kind == "xml" {
		path = e.XMLPath
	}
	if path == nil {
		if h.acbr == nil {
			return Unavailable()
		}
		base := "/nfe/eventos/"
		if e.Kind == "inutilization" {
			base = "/" + e.kindOf() + "/inutilizacoes/"
		}
		data, err := h.acbr.EventFile(ctx, base, *e.ACBrID, kind)
		if err != nil {
			slog.Warn("The file of a fiscal event was not downloaded", "event", e.ID, "kind", kind, "error", err)
			return core.NewProblem(http.StatusBadGateway, "fiscal_provider_error", "Falha na ACBr API",
				"O arquivo não pôde ser baixado agora. Tente de novo em instantes.")
		}
		key := fmt.Sprintf("%s/fiscal/event/%s.%s", tenant, e.ID, kind)
		mime := "application/pdf"
		if kind == "xml" {
			mime = "application/xml"
		}
		if err := h.app.Images.Storage.Put(ctx, key, data, mime, "private, max-age=86400"); err != nil {
			return err
		}
		path = &key
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		if err := tx.X("update fiscal_event set "+kind+"_path = $3 where tenant_id = $1 and id = $2", tenant, e.ID, key); err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
	}
	name := "cce-" + e.ID.String()[:8]
	if e.Kind == "correction" && e.Sequence != nil {
		name = fmt.Sprintf("cce-%d", *e.Sequence)
	} else if e.Kind == "inutilization" {
		name = fmt.Sprintf("inutilizacao-%d-%d", *e.NumberStart, *e.NumberEnd)
	}
	return core.OK(c, core.Obj("url", h.app.Images.Presigned(ctx, *path), "fileName", name+"."+kind))
}

func eventRoutes(h *handlers, e *core.Router) {
	e.Group("/v1/fiscal-documents").POST("/:id/correction", h.correctDocument)
	e.POST("/v1/fiscal/inutilizations", h.inutilize)
	e.GET("/v1/fiscal/inutilizations", h.listInutilizations)
	g := e.Group("/v1/fiscal-events")
	g.POST("/:id/refresh", h.refreshEvent)
	g.GET("/:id/pdf", func(c fiber.Ctx) error { return h.eventFile(c, "pdf") })
	g.GET("/:id/xml", func(c fiber.Ctx) error { return h.eventFile(c, "xml") })
}
