package syncer

// The silent push to the phones (docs/13 §3.4): when something of a company changes, its devices
// with a push token get a push with no text, which wakes the background sync of the app (13 §7)
// even with the app closed. The changes come from core.Changes (the same as the event streams),
// gathered for a second; a device gets at most one push every 5 minutes (the systems drop the
// excess anyway). Every replica hears every change: the update that stamps pushed_at is the
// one place that decides, so only one replica pushes a device. By the push service of Expo
// (EXPO_PUSH_ACCESS_TOKEN; without it, off); a token Expo says is no longer registered is
// cleared.

import (
	"bytes"
	"context"
	"encoding/json"
	"log/slog"
	"net/http"
	"runtime/debug"
	"sync"
	"time"

	"github.com/google/uuid"

	"decisao/internal/core"
)

var (
	// The least time between two pushes to a device; the tests shorten it
	PushEvery = 5 * time.Minute
	// The messages per call to Expo (its limit is 100)
	pushBatch = 100
)

// Pusher sends the pushes of the changes heard by this replica
type Pusher struct {
	app     *core.App
	url     string
	token   string
	http    *http.Client
	mu      sync.Mutex
	pending map[string]bool
	wake    chan struct{}
}

// NewPusher: nil when the push is off (no access token)
func NewPusher(app *core.App) *Pusher {
	if app.Settings.ExpoPushAccessToken == "" {
		return nil
	}
	return &Pusher{app: app, url: app.Settings.ExpoPushURL, token: app.Settings.ExpoPushAccessToken,
		http: &http.Client{Timeout: 15 * time.Second}, pending: map[string]bool{}, wake: make(chan struct{}, 1)}
}

// Start hears the changes and pushes until ctx ends
func (p *Pusher) Start(ctx context.Context) {
	p.app.Changes.Watch(func(tenant string, _ []string) {
		p.mu.Lock()
		p.pending[tenant] = true
		p.mu.Unlock()
		select {
		case p.wake <- struct{}{}:
		default:
		}
	})
	go func() {
		for {
			select {
			case <-ctx.Done():
				return
			case <-p.wake:
			}
			// A sale moves the sale, the stock and the cash at once
			select {
			case <-ctx.Done():
				return
			case <-time.After(Gather):
			}
			p.mu.Lock()
			tenants := make([]string, 0, len(p.pending))
			for tenant := range p.pending {
				tenants = append(tenants, tenant)
			}
			clear(p.pending)
			p.mu.Unlock()
			for _, tenant := range tenants {
				func(t string) {
					defer func() {
						if r := recover(); r != nil {
							slog.Error("push panic", "tenant", t, "panic", r, "stack", string(debug.Stack()))
						}
					}()
					if _, err := p.Push(ctx, t); err != nil {
						slog.Warn("Push", "tenant", t, "error", err)
					}
				}(tenant)
			}
		}
	}()
}

type pushTarget struct {
	id    uuid.UUID
	token string
}

// Push sends a push to the devices of the company not pushed in the last PushEvery: how many
func (p *Pusher) Push(ctx context.Context, tenant string) (int, error) {
	var targets []pushTarget
	err := p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		rows, err := q.Query(ctx, `update sync_device set pushed_at = now() where tenant_id = $1 and push_token is not null
			and revoked_at is null and (pushed_at is null or pushed_at <= now() - make_interval(secs => $2)) returning id, push_token`,
			tenant, PushEvery.Seconds())
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var t pushTarget
			if err := rows.Scan(&t.id, &t.token); err != nil {
				return core.DBErr(err)
			}
			targets = append(targets, t)
		}
		return core.DBErr(rows.Err())
	})
	if err != nil || len(targets) == 0 {
		return 0, err
	}
	for start := 0; start < len(targets); start += pushBatch {
		batch := targets[start:min(start+pushBatch, len(targets))]
		gone, err := p.send(ctx, batch)
		if err != nil {
			return 0, err
		}
		if len(gone) > 0 {
			if err := p.forget(ctx, tenant, gone); err != nil {
				return 0, err
			}
		}
	}
	return len(targets), nil
}

type pushMessage struct {
	To               string         `json:"to"`
	Data             map[string]any `json:"data"`
	ContentAvailable bool           `json:"_contentAvailable"`
	Priority         string         `json:"priority"`
}

type pushTicket struct {
	Status  string `json:"status"`
	Details struct {
		Error string `json:"error"`
	} `json:"details"`
}

// send posts the messages; the devices whose token Expo no longer knows
func (p *Pusher) send(ctx context.Context, batch []pushTarget) ([]pushTarget, error) {
	messages := make([]pushMessage, len(batch))
	for i, t := range batch {
		// No title nor body: a data message, which wakes the app without showing anything
		messages[i] = pushMessage{To: t.token, Data: map[string]any{"sync": true}, ContentAvailable: true, Priority: "normal"}
	}
	body, _ := json.Marshal(messages)
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, p.url, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	request.Header.Set("Content-Type", "application/json")
	request.Header.Set("Accept", "application/json")
	request.Header.Set("Authorization", "Bearer "+p.token)
	response, err := p.http.Do(request)
	if err != nil {
		return nil, err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return nil, core.Internalf("expo push: %s", response.Status)
	}
	var answer struct {
		Data []pushTicket `json:"data"`
	}
	if err := json.NewDecoder(response.Body).Decode(&answer); err != nil {
		return nil, err
	}
	var gone []pushTarget
	for i, ticket := range answer.Data {
		if i < len(batch) && ticket.Status == "error" && ticket.Details.Error == "DeviceNotRegistered" {
			gone = append(gone, batch[i])
		}
	}
	return gone, nil
}

// forget clears the tokens Expo no longer knows (the app was removed, the token changed)
func (p *Pusher) forget(ctx context.Context, tenant string, gone []pushTarget) error {
	return p.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		for _, t := range gone {
			if _, err := q.Exec(ctx, "update sync_device set push_token = null where tenant_id = $1 and id = $2 and push_token = $3",
				tenant, t.id, t.token); err != nil {
				return core.DBErr(err)
			}
		}
		return nil
	})
}
