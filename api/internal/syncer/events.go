package syncer

// GET /v1/sync/events (docs/12 §3.3): a text/event-stream that tells an offline client which
// entities changed in its company, so it calls /v1/sync/changes at once instead of waiting.
// The changes are gathered for a second (a sale moves the sale, the stock and the cash at
// once), filtered by what the caller reads and sent as
//
//	event: change
//	data: {"entities":["sales_order","stock_balance"]}
//
// with a comment (": ping") every 25 s so the proxies keep the connection. The stream ends when
// the access token expires (the client renews it and connects again) and when the replica
// shuts down (core.Changes.Close).

import (
	"bufio"
	"encoding/json"
	"slices"
	"time"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

var (
	// How long the changes are gathered before they are sent; the tests shorten it
	Gather = time.Second
	// Between the pings
	Ping = 25 * time.Second
)

func events(app *core.App, c fiber.Ctx) error {
	caller, err := app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	if err := caller.Require("products.read"); err != nil {
		return err
	}
	if err := checkDevice(app, c, caller, tenant); err != nil {
		return err
	}
	var readable []string
	for _, e := range entities {
		if caller.Can(e.permission) {
			readable = append(readable, e.name)
		}
	}
	sub := app.Changes.Subscribe(tenant)
	c.Set(fiber.HeaderContentType, "text/event-stream")
	c.Set(fiber.HeaderCacheControl, "no-cache")
	// nginx and the like would hold the events in a buffer
	c.Set("X-Accel-Buffering", "no")
	done := app.Changes.Done()
	expires := caller.ExpiresAt
	return c.SendStreamWriter(func(w *bufio.Writer) {
		defer sub.Cancel()
		// The client waits 5 s to connect again after a drop; the comment opens the stream
		w.WriteString("retry: 5000\n: ok\n\n")
		if w.Flush() != nil {
			return
		}
		var end <-chan time.Time
		if !expires.IsZero() {
			timer := time.NewTimer(time.Until(expires))
			defer timer.Stop()
			end = timer.C
		}
		ping := time.NewTicker(Ping)
		defer ping.Stop()
		pending := map[string]bool{}
		var gather <-chan time.Time
		for {
			select {
			case <-done:
				return
			case <-end:
				return
			case <-sub.Ready():
				for _, e := range sub.Take() {
					for _, name := range readable {
						if e == core.AllEntities || e == name {
							pending[name] = true
						}
					}
				}
				if len(pending) > 0 && gather == nil {
					gather = time.After(Gather)
				}
			case <-gather:
				gather = nil
				names := make([]string, 0, len(pending))
				for name := range pending {
					names = append(names, name)
				}
				slices.Sort(names)
				clear(pending)
				data, _ := json.Marshal(map[string]any{"entities": names})
				w.WriteString("event: change\ndata: ")
				w.Write(data)
				w.WriteString("\n\n")
				if w.Flush() != nil {
					return
				}
			case <-ping.C:
				w.WriteString(": ping\n\n")
				if w.Flush() != nil {
					return
				}
			}
		}
	})
}

func eventsDocument() core.Doc {
	problem := func(description string) core.JSONObject {
		return core.JSONObject{"description": description, "content": core.JSONObject{
			"application/problem+json": core.JSONObject{"schema": core.JSONObject{"$ref": "#/components/schemas/Problem"}}}}
	}
	return core.Doc{Op: core.JSONObject{
		"tags":        []any{"Sync"},
		"summary":     "As mudanças da empresa, em tempo real (os apps desktop e mobile)",
		"description": "text/event-stream. A cada mudança (agrupadas em 1 s), event: change com data {\"entities\":[...]}, só as entidades que o usuário lê; ao receber, chame /v1/sync/changes. Um comentário : ping a cada 25 s. A conexão fecha quando o token de acesso vence: renove e conecte de novo.",
		"security":    []any{core.JSONObject{"Bearer": []any{}}},
		"parameters":  []any{deviceIDParameter()},
		"responses": core.JSONObject{
			"200": core.JSONObject{"description": "O fluxo de eventos", "content": core.JSONObject{
				"text/event-stream": core.JSONObject{"schema": core.JSONObject{"type": "string"}}}},
			"401": problem("Autenticação necessária, ou o aparelho foi desconectado"),
			"403": problem("Sem a permissão"),
			"409": problem("O aparelho é de outro usuário"),
			"422": problem("Aparelho inválido"),
		},
	}}
}
