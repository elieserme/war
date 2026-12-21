package fiscal

// The NFC-e in contingência off-line (11 §14.6, tpEmis 9). The PDV of the desktop app keeps the
// certificate A1 of the company (the private key signs the QR code of version 3) and, without the
// internet, numbers the nota in a series of its own, makes the access key and the QR code, prints
// the DANFE NFC-e "emitida em contingência" and sends the nota when it is back online: the API
// takes the numbers of the PDV (POST /sales-orders/{id}/nfce with contingency) and the ACBr API
// signs and transmits the XML with that key (infNFe.Id, ide.cNF) and that QR code (infNFeSupl).
//
//	PUT /v1/fiscal/nfce-stations/{id}   the PDV (the install of the app): its series and what it needs off-line
//	GET /v1/fiscal/nfce-stations        the PDVs of the company
//	GET /v1/fiscal/nfce-stations/{id}   one
//	POST /v1/fiscal/nfce-stations/{id}/discards   a number the PDV printed and discarded: inutilized

import (
	"context"
	"fmt"
	"net/http"
	"regexp"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// contingency is what a PDV decided of an NFC-e off-line (fiscal_document.contingency): kept to
// send it again after a rejection with the same number and key, as printed
type contingency struct {
	Station   uuid.UUID `json:"station"`
	Series    int       `json:"series"`
	Number    int       `json:"number"`
	Code      string    `json:"code"`
	IssuedAt  time.Time `json:"issuedAt"`
	EnteredAt time.Time `json:"enteredAt"`
	Reason    string    `json:"reason"`
	AccessKey string    `json:"accessKey"`
	QRCode    string    `json:"qrCode"`
	// ConsultURL is the one of the state, from the authorized NFC-e (stationURLs)
	ConsultURL string `json:"consultUrl,omitempty"`
}

// contingencyRequest is the contingency of POST /sales-orders/{id}/nfce
type contingencyRequest struct {
	Station   *string `json:"station"`
	Number    *int64  `json:"number"`
	Code      *string `json:"code"`
	IssuedAt  *string `json:"issuedAt"`
	EnteredAt *string `json:"enteredAt"`
	Reason    *string `json:"reason"`
	AccessKey *string `json:"accessKey"`
	QRCode    *string `json:"qrCode"`
}

type issueRequest struct {
	Contingency *contingencyRequest `json:"contingency"`
}

// maxStationSeries is the last series of the NFC-e of a company (890 to 999 are the ones of the
// avulsa and of the SCAN)
const maxStationSeries = 889

func stationRoutes(h *handlers, g *core.Router) {
	g.PUT("/nfce-stations/:id", h.putStation)
	g.GET("/nfce-stations", h.listStations)
	g.GET("/nfce-stations/:id", h.getStation)
	g.POST("/nfce-stations/:id/discards", h.discardNumber)
}

// discardNumber is POST /v1/fiscal/nfce-stations/{id}/discards (fiscal.issue): a number of the
// series of the PDV that it used off-line for a sale it discarded (the sale never reached the API).
// The number is inutilized at the SEFAZ at once, as POST /fiscal/inutilizations (201 with the
// event); already inutilized, 200 with that one; of a nota the API has (the answer to the PDV was
// lost), 409 fiscal_number_used and nothing is done.
func (h *handlers) discardNumber(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r struct {
		Environment *string `json:"environment"`
		Number      *int64  `json:"number"`
	}
	if err := body.Parse("discard", &r); err != nil {
		return err
	}
	var errs core.Errors
	if r.Environment == nil || (*r.Environment != Homologation && *r.Environment != Production) {
		errs.Add("environment", "Use homologacao ou producao.")
	}
	if r.Number == nil || *r.Number < 1 || *r.Number > 999_999_999 {
		errs.Add("number", "O número vai de 1 a 999999999.")
	}
	if err := errs.Check(); err != nil {
		return err
	}
	environment, number := *r.Environment, int32(*r.Number)
	var st station
	var kept *event
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		err := st.scan(q.QueryRow(ctx, "select "+stationColumns+" from nfce_station where tenant_id = $1 and id = $2", tenant, id))
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		var used bool
		if err := q.QueryRow(ctx, `select exists (select 1 from fiscal_document where tenant_id = $1 and kind = 'nfce'
			and environment = $2 and series = $3::int::text and number = $4::int::text)`,
			tenant, environment, int(st.Series), number).Scan(&used); err != nil {
			return core.DBErr(err)
		}
		if used {
			return core.NewProblem(http.StatusConflict, "fiscal_number_used", "Número usado",
				fmt.Sprintf("O número %d da série %d já é de uma NFC-e: não é inutilizado.", number, st.Series))
		}
		row := q.QueryRow(ctx, "select "+eventColumns+` from fiscal_event where tenant_id = $1 and kind = 'inutilization'
			and model = 65 and environment = $2 and series = $3 and status in ('pending', 'registered')
			and number_start <= $4 and number_end >= $4 order by created_at limit 1`, tenant, environment, st.Series, number)
		if kept, err = scanEvent(row); core.IsNoRows(err) {
			kept, err = nil, nil
		}
		return core.DBErr(err)
	})
	if err != nil {
		return err
	}
	if kept != nil {
		return core.OK(c, kept.view())
	}
	ev, err := h.inutilizeNumbers(ctx, tenant, caller.UserID, inutilization{kind: "nfce", environment: environment,
		series: &st.Series, start: number, end: number, reason: "NFC-e descartada no PDV " + st.Name + " sem enviar a venda"})
	if err != nil {
		return err
	}
	return core.Created(c, ev.view(), "/v1/fiscal-events/"+ev.ID.String())
}

type station struct {
	ID        uuid.UUID
	Name      string
	Series    int16
	SeenAt    time.Time
	CreatedAt time.Time
}

const stationColumns = "id, name, series, seen_at, created_at"

func (s *station) scan(row interface{ Scan(...any) error }) error {
	return row.Scan(&s.ID, &s.Name, &s.Series, &s.SeenAt, &s.CreatedAt)
}

// accessKey is the chave de acesso of an NF-e/NFC-e (44): cUF, AAMM of the issue, the CNPJ (it
// may have letters: each character weighs its code minus 48, as the digit), the model, the series,
// the number, the tpEmis, the cNF and the check digit (module 11)
func accessKey(uf int, issued time.Time, cnpj string, model, series, number, emission int, code string) string {
	base := fmt.Sprintf("%02d%s%s%02d%03d%09d%d%s", uf, issued.In(brt).Format("0601"), cnpj, model, series, number, emission, code)
	return base + strconv.Itoa(keyDigit(base))
}

func keyDigit(base string) int {
	sum, weight := 0, 2
	for i := len(base) - 1; i >= 0; i-- {
		sum += int(base[i]-'0') * weight
		if weight++; weight > 9 {
			weight = 2
		}
	}
	if rest := sum % 11; rest > 1 {
		return 11 - rest
	}
	return 0
}

// stationURLs are the addresses of the QR code and of the consultation by the key of the state in
// the environment: the ones of the last NFC-e authorized (the ACBr API writes them in the XML);
// empty before the first one
func stationURLs(ctx context.Context, q core.Querier, tenant, environment string) (string, string, error) {
	var qr, consult *string
	err := q.QueryRow(ctx, `select qr_code, consult_url from fiscal_document where tenant_id = $1 and kind = 'nfce'
		and environment = $2 and qr_code is not null and consult_url is not null
		order by authorized_at desc nulls last limit 1`, tenant, environment).Scan(&qr, &consult)
	if core.IsNoRows(err) {
		return "", "", nil
	}
	if err != nil {
		return "", "", core.DBErr(err)
	}
	base, _, _ := strings.Cut(*qr, "?")
	return base, *consult, nil
}

// nextStationNumber is the number after the last one the API knows of the series in the
// environment: of a nota, or of an inutilização
func nextStationNumber(ctx context.Context, q core.Querier, tenant, environment string, series int16) (int64, error) {
	var last int64
	err := q.QueryRow(ctx, `select greatest(
		(select coalesce(max(number::bigint), 0) from fiscal_document where tenant_id = $1 and kind = 'nfce'
			and environment = $2 and series = $3::int::text),
		(select coalesce(max(number_end), 0) from fiscal_event where tenant_id = $1 and kind = 'inutilization'
			and model = 65 and environment = $2 and series = $3::int and status in ('pending', 'registered')))`,
		tenant, environment, int(series)).Scan(&last)
	return last + 1, core.DBErr(err)
}

// stationView is the PDV and what it needs to issue off-line: the environment, the next number
// of its series, the CNPJ and the state of the key, the addresses of the QR code; available
// false with the reason while it cannot
func (h *handlers) stationView(ctx context.Context, q core.Querier, tenant string, st *station, co *company,
	s *settings) (*core.Object, error) {
	next, err := nextStationNumber(ctx, q, tenant, s.NFCeEnvironment, st.Series)
	if err != nil {
		return nil, err
	}
	qr, consult, err := stationURLs(ctx, q, tenant, s.NFCeEnvironment)
	if err != nil {
		return nil, err
	}
	uf := 0
	if ibge := str(co.CityIbgeCode); len(ibge) >= 2 {
		uf, _ = strconv.Atoi(ibge[:2])
	}
	reason := ""
	switch {
	case !s.NFCeEnabled:
		reason = "A emissão de NFC-e não está ligada em Configurações › Fiscal."
	case uf == 0:
		reason = "Falta o endereço da empresa, com o código IBGE da cidade."
	case qr == "":
		reason = "Emita uma NFC-e online neste ambiente primeiro: dela vem o endereço do QR code do estado."
	}
	return core.Obj("id", st.ID, "name", st.Name, "series", st.Series, "environment", s.NFCeEnvironment,
		"nextNumber", next, "cnpj", co.ID, "ufCode", uf, "qrCodeUrl", nonEmpty(qr), "consultUrl", nonEmpty(consult),
		"available", reason == "", "reason", nonEmpty(reason), "seenAt", core.Instant(st.SeenAt),
		"createdAt", core.Instant(st.CreatedAt)), nil
}

// putStation registers the PDV (201, with the lowest series free: not the one of the API, nor of
// another PDV, nor one with NFC-e already) or refreshes its name (200). fiscal.issue: who sells.
func (h *handlers) putStation(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r struct {
		Name *string `json:"name"`
	}
	if err := body.Parse("station", &r); err != nil {
		return err
	}
	name := ""
	if r.Name != nil {
		name = strings.TrimSpace(*r.Name)
	}
	var errs core.Errors
	core.Check(&errs, "name", name, []core.Rule{core.NotBlank, core.Max(100)})
	if err := errs.Check(); err != nil {
		return err
	}
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	s, err := load(ctx, tx, tenant, false)
	if err != nil {
		return err
	}
	var st station
	err = st.scan(tx.Row("select "+stationColumns+" from nfce_station where tenant_id = $1 and id = $2 for update", tx.Tenant, id))
	created := core.IsNoRows(err)
	switch {
	case created:
		if err := tx.X("select pg_advisory_xact_lock(hashtext('nfce_station:' || $1::text))", tx.Tenant); err != nil {
			return err
		}
		var series int16
		err = tx.QueryRow(ctx, `select n::smallint from generate_series(1, $3::int) n where n <> $2
			and not exists (select 1 from nfce_station t where t.tenant_id = $1 and t.series = n)
			and not exists (select 1 from fiscal_document d where d.tenant_id = $1 and d.kind = 'nfce' and d.series = n::text)
			order by n limit 1`, tx.Tenant, s.NFCeSeries, maxStationSeries).Scan(&series)
		if core.IsNoRows(err) {
			return unprocessable("fiscal_station_series", "Sem série livre", "Todas as séries da NFC-e estão em uso.")
		}
		if err != nil {
			return core.DBErr(err)
		}
		err = st.scan(tx.Row(`insert into nfce_station (tenant_id, id, name, series, seen_at, created_at, created_by)
			values ($1, $2, $3, $4, $5, $5, $6) returning `+stationColumns, tx.Tenant, id, name, series, tx.Now, caller.UserID))
		if err != nil {
			return core.DBErr(err)
		}
	case err != nil:
		return core.DBErr(err)
	default:
		err = st.scan(tx.Row(`update nfce_station set name = $3, seen_at = $4 where tenant_id = $1 and id = $2
			returning `+stationColumns, tx.Tenant, id, name, tx.Now))
		if err != nil {
			return core.DBErr(err)
		}
	}
	view, err := h.stationView(ctx, tx, tenant, &st, co, s)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if created {
		return core.Created(c, view, "/v1/fiscal/nfce-stations/"+id.String())
	}
	return core.OK(c, view)
}

// listStations is GET /v1/fiscal/nfce-stations (fiscal.read): the PDVs, by series
func (h *handlers) listStations(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.read")
	if err != nil {
		return err
	}
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	items := []any{}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err := load(ctx, q, tenant, false)
		if err != nil {
			return err
		}
		rows, err := q.Query(ctx, "select "+stationColumns+" from nfce_station where tenant_id = $1 order by series", tenant)
		if err != nil {
			return core.DBErr(err)
		}
		var list []station
		for rows.Next() {
			var st station
			if err := st.scan(rows); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			list = append(list, st)
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
		for i := range list {
			view, err := h.stationView(ctx, q, tenant, &list[i], co, s)
			if err != nil {
				return err
			}
			items = append(items, view)
		}
		return nil
	})
	if err != nil {
		return err
	}
	return core.JSONStatus(c, http.StatusOK, items)
}

// getStation is GET /v1/fiscal/nfce-stations/{id} (fiscal.read)
func (h *handlers) getStation(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, id, err := h.app.StartWithID(c, "fiscal.read", "id")
	if err != nil {
		return err
	}
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	var view *core.Object
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err := load(ctx, q, tenant, false)
		if err != nil {
			return err
		}
		var st station
		err = st.scan(q.QueryRow(ctx, "select "+stationColumns+" from nfce_station where tenant_id = $1 and id = $2", tenant, id))
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		view, err = h.stationView(ctx, q, tenant, &st, co, s)
		return err
	})
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

var (
	cnfPattern = regexp.MustCompile(`^\d{8}$`)
	keyPattern = regexp.MustCompile(`^[0-9A-Z]{44}$`)
)

// readContingency checks the contingency of the PDV against its station and the company: the
// key must be the one the API makes of the same data, as it was printed
func readContingency(ctx context.Context, tx *core.Tx, co *company, r *contingencyRequest, now time.Time) (*contingency, error) {
	var e core.Errors
	text := func(p *string) string {
		if p == nil {
			return ""
		}
		return strings.TrimSpace(*p)
	}
	stationID, err := uuid.Parse(text(r.Station))
	if err != nil {
		e.Add("contingency.station", "Informe o PDV (o id do registro em /fiscal/nfce-stations).")
	}
	number := int64(0)
	if r.Number != nil {
		number = *r.Number
	}
	if number < 1 || number > 999_999_999 {
		e.Add("contingency.number", "Informe o número, de 1 a 999999999.")
	}
	code := text(r.Code)
	if !cnfPattern.MatchString(code) {
		e.Add("contingency.code", "Informe o código numérico da chave (cNF), com 8 dígitos.")
	} else if c, _ := strconv.ParseInt(code, 10, 64); c == number {
		e.Add("contingency.code", "O código numérico da chave não pode ser o número da nota.")
	}
	issued, err := time.Parse(time.RFC3339, text(r.IssuedAt))
	if err != nil {
		e.Add("contingency.issuedAt", "Informe a data e hora da emissão (RFC 3339).")
	} else if issued.After(now.Add(5 * time.Minute)) {
		e.Add("contingency.issuedAt", "A emissão está no futuro: confira o relógio do PDV.")
	}
	entered, err := time.Parse(time.RFC3339, text(r.EnteredAt))
	if err != nil {
		e.Add("contingency.enteredAt", "Informe a data e hora da entrada em contingência (RFC 3339).")
	} else if !issued.IsZero() && entered.After(issued) {
		e.Add("contingency.enteredAt", "A entrada em contingência é antes da emissão.")
	}
	reason := text(r.Reason)
	core.Check(&e, "contingency.reason", reason, []core.Rule{core.NotBlank, core.Size(15, 256)})
	key := strings.ToUpper(text(r.AccessKey))
	if !keyPattern.MatchString(key) {
		e.Add("contingency.accessKey", "Informe a chave de acesso, com 44 caracteres.")
	}
	qr := text(r.QRCode)
	if core.Length(qr) < 60 || core.Length(qr) > 1000 || !strings.Contains(qr, key) {
		e.Add("contingency.qrCode", "Informe o QR code impresso, com a chave de acesso (de 60 a 1000 caracteres).")
	}
	if err := e.Check(); err != nil {
		return nil, err
	}
	var series int16
	err = tx.QueryRow(ctx, "select series from nfce_station where tenant_id = $1 and id = $2", tx.Tenant, stationID).Scan(&series)
	if core.IsNoRows(err) {
		return nil, core.Invalid("contingency.station", "O PDV não está registrado para a contingência.")
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	uf, _ := strconv.Atoi(str(co.CityIbgeCode)[:2])
	cnpj := notCNPJ.ReplaceAllString(strings.ToUpper(co.ID), "")
	if want := accessKey(uf, issued, cnpj, modelNFCe, int(series), int(number), 9, code); want != key {
		return nil, unprocessable("fiscal_contingency_key", "Chave de acesso diferente",
			"A chave de acesso não é a dos dados da nota (estado, mês da emissão, CNPJ, série "+strconv.Itoa(int(series))+
				", número, emissão em contingência e código): esperado "+want+".")
	}
	return &contingency{Station: stationID, Series: int(series), Number: int(number), Code: code, IssuedAt: issued,
		EnteredAt: entered, Reason: reason, AccessKey: key, QRCode: qr}, nil
}

// lastContingency is the contingency of the last NFC-e of the sale when it was rejected or
// failed: issued again, the nota keeps the number and the key printed off-line
func lastContingency(ctx context.Context, tx *core.Tx, sale uuid.UUID) (*contingency, error) {
	var status string
	var cont *contingency
	err := tx.QueryRow(ctx, `select status, contingency from fiscal_document where tenant_id = $1 and source_type = 'sales_order'
		and source_id = $2 and kind = 'nfce' order by created_at desc limit 1`, tx.Tenant, sale).Scan(&status, &cont)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	if status != Rejected && status != Failed {
		return nil, nil
	}
	return cont, nil
}

// inContingency writes the contingency in the body of the NFC-e: the key (infNFe.Id, ide.cNF,
// ide.cDV), the emission off-line (tpEmis 9, dhCont, xJust) and the QR code printed
func inContingency(body map[string]any, c *contingency) {
	inf := body["infNFe"].(map[string]any)
	ide := inf["ide"].(map[string]any)
	inf["Id"] = "NFe" + c.AccessKey
	ide["cNF"] = c.Code
	ide["cDV"] = int(c.AccessKey[43] - '0')
	ide["tpEmis"] = 9
	ide["dhEmi"] = c.IssuedAt.In(brt).Format("2006-01-02T15:04:05-07:00")
	ide["dhCont"] = c.EnteredAt.In(brt).Format("2006-01-02T15:04:05-07:00")
	ide["xJust"] = c.Reason
	supl := map[string]any{"qrCode": c.QRCode}
	if c.ConsultURL != "" {
		supl["urlChave"] = c.ConsultURL
	}
	body["infNFeSupl"] = supl
}

// contingencyKeyMessage is told when the ACBr API authorized the nota with another key than the
// one printed off-line: the DANFE is printed again
var contingencyKeyMessage = Message{Code: "contingency_key",
	Description: "A chave autorizada é diferente da impressa no DANFE em contingência: imprima o DANFE de novo."}
