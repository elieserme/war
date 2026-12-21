package e2e_test

// The events of the sync (docs/12 §3.3): GET /v1/sync/events tells the client which entities
// of its company changed, on every replica (Postgres NOTIFY)

import (
	"bufio"
	"context"
	"encoding/json"
	"net/http"
	"slices"
	"strings"
	"testing"
	"time"

	"decisao/internal/syncer"
)

func init() {
	syncer.Gather = 50 * time.Millisecond
	syncer.Ping = 300 * time.Millisecond
}

// stream: the events of a GET /v1/sync/events, the entities of each change, and the pings
type stream struct {
	changes chan []string
	pings   chan struct{}
	ended   chan struct{}
	cancel  func()
}

// listening: the replica hears the changes of every replica until the test ends
func listening(t *testing.T, api *API) {
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	api.app.Changes.Listen(ctx, api.app.DB)
	select {
	case <-api.app.Changes.Ready():
	case <-time.After(10 * time.Second):
		t.Fatal("no LISTEN")
	}
}

func openStream(t *testing.T, api *API, session *Session) *stream {
	t.Helper()
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	request, _ := http.NewRequestWithContext(ctx, "GET", api.base+"/v1/sync/events", nil)
	request.Header.Set("Authorization", "Bearer "+session.Access)
	request.Header.Set("Accept-Encoding", "gzip")
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	eq(t, response.StatusCode, 200)
	eq(t, response.Header.Get("Content-Type"), "text/event-stream")
	eq(t, response.Header.Get("Content-Encoding"), "")
	s := &stream{changes: make(chan []string, 100), pings: make(chan struct{}, 100), ended: make(chan struct{}), cancel: cancel}
	opened := make(chan struct{})
	go func() {
		defer close(s.ended)
		defer response.Body.Close()
		lines := bufio.NewScanner(response.Body)
		event := ""
		for lines.Scan() {
			line := lines.Text()
			switch {
			case line == ": ok":
				close(opened)
			case line == ": ping":
				s.pings <- struct{}{}
			case strings.HasPrefix(line, "event: "):
				event = strings.TrimPrefix(line, "event: ")
			case strings.HasPrefix(line, "data: ") && event == "change":
				var data struct{ Entities []string }
				json.Unmarshal([]byte(strings.TrimPrefix(line, "data: ")), &data)
				s.changes <- data.Entities
			}
		}
	}()
	select {
	case <-opened:
	case <-time.After(5 * time.Second):
		t.Fatal("the stream did not open")
	}
	// The subscription is made before the stream is written: from here on nothing is lost
	return s
}

// next: the entities of the next change, within 5 s
func (s *stream) next(t *testing.T) []string {
	t.Helper()
	select {
	case entities := <-s.changes:
		return entities
	case <-time.After(5 * time.Second):
		t.Fatal("no change")
		return nil
	}
}

// until: the next change with the entity (the ones before it are skipped)
func (s *stream) until(t *testing.T, entity string) []string {
	t.Helper()
	for {
		if entities := s.next(t); slices.Contains(entities, entity) {
			return entities
		}
	}
}

// quiet: no change within the time
func (s *stream) quiet(t *testing.T, wait time.Duration) {
	t.Helper()
	select {
	case entities := <-s.changes:
		t.Fatalf("a change: %v", entities)
	case <-time.After(wait):
	}
}

func TestTheEventsTellWhatChangedOnEveryReplica(t *testing.T) {
	one, two := start(t), start(t)
	listening(t, one)
	listening(t, two)
	o := one.signup("Loja A")
	other := one.signup("Loja B")
	// The stream on the second replica, the writes on the first
	events := openStream(t, two, o)
	one.create(o, "/v1/brands", M{"name": "Marca X"})
	eqList(t, events.next(t), "brand")
	// Another company's changes are not told
	one.create(other, "/v1/brands", M{"name": "Marca Y"})
	events.quiet(t, 300*time.Millisecond)
	a := stocked(one, o, "A", "10")
	events.until(t, "stock_balance")
	openCash(one, o, "0")
	events.until(t, "cash_session")
	body := saleBody(one, o, A{M{"productId": a, "quantity": "1"}})
	body["complete"] = true
	body["payments"] = A{M{"paymentMethodId": methodID(one, o, "cash"), "amount": "10.00"}}
	one.post("/v1/sales-orders", body, o).Expect(201)
	// A sale and its stock in one transaction: one change
	sale := events.until(t, "sales_order")
	truth(t, slices.Contains(sale, "stock_balance"), "the sale and its stock", sale)
	// A write that changes nothing synced tells nothing
	one.create(o, "/v1/colors", M{"name": "Azul"})
	events.quiet(t, 300*time.Millisecond)
	// The pings keep the connection
	select {
	case <-events.pings:
	case <-time.After(5 * time.Second):
		t.Fatal("no ping")
	}
	// The replica shuts down: the stream ends, and the client connects again elsewhere
	two.app.Changes.Close()
	select {
	case <-events.ended:
	case <-time.After(5 * time.Second):
		t.Fatal("the stream did not end")
	}
	eq(t, two.app.Changes.Open(), 0)
}

func TestTheEventsNeedASignedInUser(t *testing.T) {
	api := start(t)
	api.get("/v1/sync/events", nil).Problem(401, "unauthorized")
	api.get("/v1/sync/events", &Session{Access: "nada"}).Problem(401, "token_invalid")
}
