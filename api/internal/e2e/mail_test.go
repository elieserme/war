package e2e_test

// The e-mail outbox and the hourly cleanup of expired tokens and invitations (02 §12)

import (
	"context"
	"strings"
	"testing"
	"time"

	"decisao/internal/core"
)

// expire moves the expiry of the invitation to the e-mail back by the time, accepted when said
func expire(t *testing.T, address string, ago time.Duration, accepted bool) {
	t.Helper()
	sql := "update public.invitation set expires_at = $1"
	if accepted {
		sql += ", status = 'accepted'"
	}
	exec(t, "", sql+" where email = $2", time.Now().Add(-ago), strings.ToLower(address))
}

// cleaned runs the cleanup, waiting while another test holds its lock
func cleaned(t *testing.T, api *API) {
	t.Helper()
	for {
		done, err := core.Cleanup(context.Background(), api.app.DB)
		if err != nil {
			t.Fatal(err)
		}
		if done {
			return
		}
		time.Sleep(50 * time.Millisecond)
	}
}

func invitationStatus(t *testing.T, address string) string {
	t.Helper()
	rows := query(t, "", "select status from public.invitation where email = $1", strings.ToLower(address))
	if len(rows) == 0 {
		return ""
	}
	return rows[0]["status"].(string)
}

func TestTheOutboxIsSentAndFailuresAreRetried(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	mailer := &core.MockMailer{}
	ctx := context.Background()
	sendAll := func() {
		for {
			n, err := core.SendPending(ctx, api.app.DB, mailer)
			if err != nil {
				t.Fatal(err)
			}
			if n == 0 {
				return
			}
		}
	}
	// Other tests share the outbox: send until this one is out
	sendAll()
	eq(t, scalar[string](t, "", "select status from public.email_outbox where to_email = $1 and template = 'welcome'", owner.Email), "sent")
	var html string
	for _, m := range mailer.Sent {
		if m.To == owner.Email {
			html = m.HTML
		}
	}
	truth(t, strings.Contains(html, "Loja A"), "the welcome e-mail: ", html)
	// An unknown template fails, and waits a minute for the next attempt
	exec(t, "", `insert into public.email_outbox (id, to_email, template, payload, send_after, created_at)
		values ($1, $2, 'nope', '{}', now(), now())`, uuidV7(), owner.Email)
	sendAll()
	row := query(t, "", "select attempts, send_after > now() as later from public.email_outbox where to_email = $1 and template = 'nope'", owner.Email)[0]
	eq(t, jsonOf(row["attempts"]), "1")
	eq(t, row["later"], any(true))
}

func TestCleanupExpiresAndThenDeletesInvitations(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	fresh, expiring, old, accepted := email("recente"), email("vencendo"), email("antigo"), email("aceito")
	for _, address := range []string{fresh, expiring, old, accepted} {
		api.invite(owner, address, "seller")
	}
	expire(t, expiring, time.Hour, false)
	expire(t, old, 8*24*time.Hour, false)
	expire(t, accepted, 30*24*time.Hour, true)
	cleaned(t, api)
	eq(t, invitationStatus(t, fresh), "pending")
	eq(t, invitationStatus(t, expiring), "expired")
	// Expired more than 7 days ago: the first run marks it, so it is deleted too
	eq(t, invitationStatus(t, old), "")
	eq(t, invitationStatus(t, accepted), "accepted")
}

func TestCleanupDeletesTokensExpiredForAWeek(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.signin(owner.Email, password)
	// All but the newest token expired 8 days ago
	exec(t, "", `update public.refresh_token set expires_at = now() - interval '8 days'
		where user_id = $1 and id <> (select id from public.refresh_token where user_id = $1 order by created_at desc limit 1)`,
		owner.UserID)
	cleaned(t, api)
	eq(t, scalar[int64](t, "", "select count(*) from public.refresh_token where user_id = $1", owner.UserID), int64(1))
}

// With several replicas, a run is skipped while another one holds the job's lock
func TestCleanupSkipsWhileAnotherReplicaRunsIt(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	expiring := email("vencendo")
	api.invite(owner, expiring, "seller")
	// Locked before it expires, so the cleanups of the other tests cannot expire it either
	ctx := context.Background()
	other, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := other.Exec(ctx, "select pg_advisory_xact_lock($1)", core.CleanupLock); err != nil {
		t.Fatal(err)
	}
	expire(t, expiring, time.Hour, false)
	if _, err := core.Cleanup(ctx, api.app.DB); err != nil {
		t.Fatal(err)
	}
	eq(t, invitationStatus(t, expiring), "pending")
	other.Rollback(ctx)
	if _, err := core.Cleanup(ctx, api.app.DB); err != nil {
		t.Fatal(err)
	}
	eq(t, invitationStatus(t, expiring), "expired")
}
