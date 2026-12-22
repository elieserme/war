package e2e_test

// The silent push to the phones (13 §3.4): by the push service of Expo, at most one per device in
// PushEvery, the tokens Expo no longer knows cleared, off without the access token

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"slices"
	"sync"
	"testing"
	"time"

	"decisao/internal/core"
	"decisao/internal/syncer"
)

type expo struct {
	mu       sync.Mutex
	auth     []string
	messages []map[string]any
	got      chan struct{}
}

func fakeExpo(t *testing.T) (*expo, *httptest.Server) {
	e := &expo{got: make(chan struct{}, 10)}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		var batch []map[string]any
		json.NewDecoder(r.Body).Decode(&batch)
		e.mu.Lock()
		e.auth = append(e.auth, r.Header.Get("Authorization"))
		e.messages = append(e.messages, batch...)
		e.mu.Unlock()
		tickets := make([]map[string]any, len(batch))
		for i, m := range batch {
			tickets[i] = map[string]any{"status": "ok", "id": "x"}
			if m["to"] == "ExponentPushToken[gone]" {
				tickets[i] = map[string]any{"status": "error", "message": "not registered", "details": map[string]any{"error": "DeviceNotRegistered"}}
			}
		}
		json.NewEncoder(w).Encode(map[string]any{"data": tickets})
		e.got <- struct{}{}
	}))
	t.Cleanup(server.Close)
	return e, server
}

func (e *expo) to() []string {
	e.mu.Lock()
	defer e.mu.Unlock()
	out := []string{}
	for _, m := range e.messages {
		out = append(out, m["to"].(string))
	}
	e.messages = nil
	return out
}

func withPush(device M, token string) M {
	device["pushToken"] = token
	return device
}

func TestThePhonesGetASilentPushWhenTheCompanyChanges(t *testing.T) {
	fake, server := fakeExpo(t)
	api := start(t, "EXPO_PUSH_ACCESS_TOKEN", "segredo", "EXPO_PUSH_URL", server.URL)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	phone := core.NewID().String()
	api.put("/v1/sync/devices/"+phone, withPush(device("android", 0), "ExponentPushToken[phone]"), seller).Expect(201)
	gone := core.NewID().String()
	api.put("/v1/sync/devices/"+gone, withPush(device("ios", 0), "ExponentPushToken[gone]"), o).Expect(201)
	revoked := core.NewID().String()
	api.put("/v1/sync/devices/"+revoked, withPush(device("ios", 0), "ExponentPushToken[revoked]"), o).Expect(201)
	api.delete("/v1/sync/devices/"+revoked, o).Expect(204)
	api.put("/v1/sync/devices/"+core.NewID().String(), device("android", 0), o).Expect(201)
	ctx := context.Background()
	pusher := syncer.NewPusher(api.app)
	n, err := pusher.Push(ctx, o.CompanyID)
	if err != nil {
		t.Fatal(err)
	}
	eq(t, n, 2)
	eqList(t, slices.Sorted(slices.Values(fake.to())), "ExponentPushToken[gone]", "ExponentPushToken[phone]")
	eq(t, fake.auth[0], "Bearer segredo")
	// The token Expo no longer knows is cleared
	eq(t, at(api.get("/v1/sync/devices/"+gone, o).Expect(200), "hasPushToken"), any(false))
	// Within the interval, nothing; after it, the device with a token
	n, _ = pusher.Push(ctx, o.CompanyID)
	eq(t, n, 0)
	every := syncer.PushEvery
	syncer.PushEvery = 0
	t.Cleanup(func() { syncer.PushEvery = every })
	n, _ = pusher.Push(ctx, o.CompanyID)
	eq(t, n, 1)
	eqList(t, fake.to(), "ExponentPushToken[phone]")
	// Heard from a change of the company, on its own
	listening(t, api)
	pusher.Start(t.Context())
	for len(fake.got) > 0 {
		<-fake.got
	}
	api.create(o, "/v1/brands", M{"name": "Marca nova"})
	select {
	case <-fake.got:
	case <-time.After(10 * time.Second):
		t.Fatal("no push after the change")
	}
	eqList(t, fake.to(), "ExponentPushToken[phone]")
	// Without the access token, off
	truth(t, syncer.NewPusher(start(t).app) == nil, "a pusher without the token")
}
