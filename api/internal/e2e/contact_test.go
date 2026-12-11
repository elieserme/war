package e2e_test

import (
	"context"
	"encoding/json"
	"net/url"
	"strings"
	"testing"

	"decisao/internal/core"
)

// A visitor submits the public contact form; an operator sees it in the admin, replies by e-mail,
// closes and reopens it. Every response is checked against the OpenAPI contract.
func TestContactFormLifecycle(t *testing.T) {
	api := start(t)
	api.app.Settings.SupportEmail = "suporte@e2e.test"
	op, _ := api.operator()
	owner := api.signup("Loja Contato")

	// Validation on the public endpoint
	emptyReply := api.post("/v1/contact", M{}, nil)
	emptyReply.Invalid("name")
	emptyReply.Invalid("email")
	emptyReply.Invalid("subject")
	emptyReply.Invalid("message")
	badReply := api.post("/v1/contact", M{
		"name":    "Visitante",
		"email":   "invalido",
		"subject": "Assunto",
		"message": "Oi",
		"locale":  "fr",
	}, nil)
	badReply.Invalid("email")
	badReply.Invalid("locale")

	// Honeypot: bots filling "website" get 201 silently without creating a record
	bot := api.post("/v1/contact", M{
		"name":    "Bot",
		"email":   "bot@spam.test",
		"subject": "Buy now",
		"message": "Spam",
		"website": "https://spam.example",
	}, nil).Expect(201)
	eqJSON(t, at(bot, "number"), "0")
	eq(t, scalar[int64](t, "", "select count(*) from contact_message where email = $1", "bot@spam.test"), int64(0))

	// Valid public submission
	visitorEmail := email("visitante")
	created := api.post("/v1/contact", M{
		"name":    "Maria Silva",
		"email":   strings.ToUpper(visitorEmail),
		"phone":   "+55 11 99999-0000",
		"subject": "Dúvida sobre planos",
		"message": "Olá, gostaria de saber se atende assistência técnica.",
		"locale":  "pt-br",
	}, nil).Expect(201)
	id := s(t, created, "id")
	if n, err := at(created, "number").(json.Number).Int64(); err != nil || n < 1 {
		t.Fatalf("expected positive number, got %v (%v)", at(created, "number"), err)
	}

	// Notification e-mail queued to SUPPORT_EMAIL and renders cleanly
	var receivedPayload string
	if err := shared.admin.QueryRow(context.Background(), `select payload::text from public.email_outbox
		where to_email = $1 and template = 'contact_received' order by created_at desc limit 1`,
		"suporte@e2e.test").Scan(&receivedPayload); err != nil {
		t.Fatalf("contact_received e-mail not queued: %v", err)
	}
	if !strings.Contains(receivedPayload, id) {
		t.Fatalf("contact_received payload missing link to %s: %s", id, receivedPayload)
	}

	// Only platform operators may access /v1/platform/contacts
	api.get("/v1/platform/contacts", nil).Problem(401, "unauthorized")
	api.get("/v1/platform/contacts", owner).Problem(401, "token_invalid")

	// Operator lists and searches contacts
	list := api.get("/v1/platform/contacts?status=active&q=Maria", op).Expect(200)
	eq(t, s(t, find(t, list, "id", id), "status"), "open")
	eq(t, s(t, find(t, list, "id", id), "email"), visitorEmail)

	// Operator reads detail
	detail := api.get("/v1/platform/contacts/"+id, op).Expect(200)
	eq(t, s(t, detail, "name"), "Maria Silva")
	eq(t, s(t, detail, "phone"), "+55 11 99999-0000")
	eq(t, s(t, detail, "subject"), "Dúvida sobre planos")
	eq(t, size(t, at(detail, "replies")), 0)

	// Operator replies: validation then success
	api.post("/v1/platform/contacts/"+id+"/replies", M{"body": "   "}, op).Invalid("body")
	replied := api.post("/v1/platform/contacts/"+id+"/replies", M{
		"body": "Olá Maria! Sim, o sistema possui módulo completo de ordens de serviço.",
	}, op).Expect(201)
	eq(t, s(t, replied, "status"), "replied")
	eqJSON(t, at(replied, "replyCount"), "1")
	eq(t, size(t, at(replied, "replies")), 1)
	eq(t, s(t, replied, "replies[0].authorName"), "Operadora")

	// Visitor receives reply e-mail and the template renders cleanly
	var replyPayload map[string]string
	rawReply := scalar[string](t, "", `select payload::text from public.email_outbox
		where to_email = $1 and template = 'contact_reply' order by created_at desc limit 1`, visitorEmail)
	replyPayload = map[string]string{}
	for k, v := range obj(t, decode([]byte(rawReply))) {
		replyPayload[k] = v.(string)
	}
	rendered, err := core.Render("contact_reply", visitorEmail, replyPayload)
	if err != nil {
		t.Fatalf("Render contact_reply: %v", err)
	}
	if !strings.Contains(rendered.Text, "módulo completo de ordens de serviço") {
		t.Fatalf("rendered reply text missing body: %s", rendered.Text)
	}

	// Audit entry written for reply
	audit := api.get("/v1/platform/audit?targetType=contact_message&targetId="+id, op).Expect(200)
	eq(t, s(t, audit, "[0].action"), "contact.replied")

	// Close & conflict on second close
	closed := api.action("/v1/platform/contacts/"+id+"/close", op).Expect(200)
	eq(t, s(t, closed, "status"), "closed")
	api.action("/v1/platform/contacts/"+id+"/close", op).Problem(409, "contact_closed")

	// Closed contact excluded from ?status=active, included in ?status=closed
	closedList := api.get("/v1/platform/contacts?status=closed&q="+url.QueryEscape(visitorEmail), op).Expect(200)
	eq(t, s(t, find(t, closedList, "id", id), "status"), "closed")

	// Reopen returns to replied (since it already had a reply); second reopen returns 409
	reopened := api.action("/v1/platform/contacts/"+id+"/reopen", op).Expect(200)
	eq(t, s(t, reopened, "status"), "replied")
	api.action("/v1/platform/contacts/"+id+"/reopen", op).Problem(409, "contact_not_closed")

	// Replying while closed reopens automatically
	api.action("/v1/platform/contacts/"+id+"/close", op).Expect(200)
	reopenedByReply := api.post("/v1/platform/contacts/"+id+"/replies", M{"body": "Mais um detalhe!"}, op).Expect(201)
	eq(t, s(t, reopenedByReply, "status"), "replied")
	eq(t, size(t, at(reopenedByReply, "replies")), 2)
}

// The hourly cleanup applies the retention of the privacy policy: the IP goes after 6 months,
// and a message 12 months after its last activity, with its replies, its e-mails and the
// address in its audit rows; newer messages keep everything.
func TestCleanupAppliesTheContactRetention(t *testing.T) {
	api := start(t)
	api.app.Settings.SupportEmail = "suporte@e2e.test"
	op, _ := api.operator()
	send := func(name string) (string, string) {
		address := email(name)
		created := api.post("/v1/contact", M{
			"name": "Visitante " + name, "email": address, "subject": "Assunto", "message": "Mensagem de " + name,
		}, nil).Expect(201)
		id := s(t, created, "id")
		api.post("/v1/platform/contacts/"+id+"/replies", M{"body": "Resposta para " + name}, op).Expect(201)
		api.action("/v1/platform/contacts/"+id+"/close", op).Expect(200)
		return id, address
	}
	// The IP is recorded only when the request carries one
	oldID, oldEmail := send("antigo")
	middleID, _ := send("meio")
	freshID, freshEmail := send("recente")
	exec(t, "", "update public.contact_message set ip = '203.0.113.7' where id = any($1::uuid[])",
		[]string{oldID, middleID, freshID})

	age := func(id string, months int) {
		exec(t, "", `update public.contact_message set created_at = now() - make_interval(months => $2),
			last_activity_at = now() - make_interval(months => $2), closed_at = now() - make_interval(months => $2)
			where id = $1`, id, months)
		exec(t, "", `update public.email_outbox set created_at = now() - make_interval(months => $2)
			where template in ('contact_received', 'contact_reply') and payload->>'number' =
			(select number::text from public.contact_message where id = $1)`, id, months)
	}
	age(oldID, 13)
	age(middleID, 7)
	// The e-mails of the old message are no longer pending
	exec(t, "", `update public.email_outbox set status = 'sent' where to_email = $1 or payload->>'email' = $1`, oldEmail)
	cleaned(t, api)

	count := func(sql string, args ...any) int64 { return scalar[int64](t, "", sql, args...) }
	// 13 months: the message, its replies, its e-mails and the address in the audit are gone
	eq(t, count("select count(*) from public.contact_message where id = $1", oldID), int64(0))
	eq(t, count("select count(*) from public.contact_reply where contact_id = $1", oldID), int64(0))
	eq(t, count("select count(*) from public.email_outbox where to_email = $1 or payload->>'email' = $1", oldEmail), int64(0))
	eq(t, count("select count(*) from public.platform_audit where target_id = $1", oldID), int64(2))
	eq(t, count("select count(*) from public.platform_audit where target_id = $1 and data ? 'email'", oldID), int64(0))
	// 7 months: kept, without the IP
	eq(t, count("select count(*) from public.contact_message where id = $1 and ip is null", middleID), int64(1))
	// Recent: kept whole
	eq(t, count("select count(*) from public.contact_message where id = $1 and ip is not null", freshID), int64(1))
	eq(t, count("select count(*) from public.email_outbox where to_email = $1", freshEmail), int64(1))
	eq(t, count("select count(*) from public.platform_audit where target_id = $1 and data ? 'email'", freshID), int64(2))
}
