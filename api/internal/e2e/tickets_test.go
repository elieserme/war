package e2e_test

import (
	"bytes"
	"fmt"
	"mime/multipart"
	"strings"
	"testing"
)

// The support tickets (04 §15): a user opens one and the support answers it in the admin; the
// operator opens one for a user, answers and closes it; a reply of the company reopens a ticket
// closed for up to 7 days.

const supportEmail = "suporte@e2e.test"

type attached struct {
	name, contentType string
	data              []byte
}

// ticketForm is a multipart form with the text fields (name, value, ...) and the files in "files"
func ticketForm(fields []string, files ...attached) form {
	var buf bytes.Buffer
	w := multipart.NewWriter(&buf)
	for i := 0; i+1 < len(fields); i += 2 {
		w.WriteField(fields[i], fields[i+1])
	}
	for _, f := range files {
		header := map[string][]string{
			"Content-Disposition": {fmt.Sprintf(`form-data; name="files"; filename="%s"`, f.name)},
			"Content-Type":        {f.contentType},
		}
		part, _ := w.CreatePart(header)
		part.Write(f.data)
	}
	w.Close()
	return form{contentType: w.FormDataContentType(), data: buf.Bytes()}
}

var pdfFile = []byte("%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n")

// mailed is how many e-mails of the template went to the address about the ticket
func mailed(t *testing.T, address, template, number string) int {
	return scalar[int](t, "", `select count(*)::int from public.email_outbox where to_email = $1 and template = $2
		and payload->>'number' = $3`, strings.ToLower(address), template, number)
}

func TestAUserOpensATicketAndTheSupportAnswersIt(t *testing.T) {
	api := start(t, "SUPPORT_EMAIL", supportEmail)
	owner := api.signup("Loja Suporte")
	seller := api.member(owner, "seller")
	other := api.member(owner, "seller")
	admin := api.member(owner, "admin")

	opened := api.post("/v1/support/tickets", ticketForm(
		[]string{"subject", "Erro ao salvar o orçamento", "category", "problem", "body", "Aparece um erro.\nJá tentei duas vezes."},
		attached{"tela 1.png", "image/png", pngImage()}, attached{`C:\docs\nota.pdf`, "application/pdf", pdfFile}), seller).Expect(201)
	id := s(t, opened, "id")
	number := fmt.Sprint(at(opened, "number"))
	eq(t, s(t, opened, "status"), "waiting_support")
	eq(t, s(t, opened, "openedBy"), "user")
	eq(t, s(t, opened, "user.email"), seller.Email)
	eq(t, s(t, opened, "messages[0].body"), "Aparece um erro.\nJá tentei duas vezes.")
	eq(t, s(t, opened, "messages[0].authorName"), "Membro seller")
	files := arr(t, at(opened, "messages[0].attachments"))
	eq(t, len(files), 2)
	eq(t, s(t, files[0], "fileName"), "tela 1.png")
	eq(t, s(t, files[0], "contentType"), "image/png")
	eq(t, s(t, files[1], "fileName"), "nota.pdf")
	eq(t, s(t, files[1], "contentType"), "application/pdf")
	truth(t, strings.Contains(s(t, files[1], "url"), owner.CompanyID+"/support/"+id+"/"), "the key is under the company: ", s(t, files[1], "url"))
	eq(t, mailed(t, supportEmail, "support_opened", number), 1)

	// Who sees it: the user, and support.manage (the owner and the admin); not another seller
	eq(t, size(t, api.get("/v1/support/tickets", seller).Expect(200)), 1)
	eq(t, size(t, api.get("/v1/support/tickets", other).Expect(200)), 0)
	api.get("/v1/support/tickets/"+id, other).Problem(404, "not_found")
	api.post("/v1/support/tickets/"+id+"/messages", M{"body": "Eu também"}, other).Problem(404, "not_found")
	eq(t, size(t, api.get("/v1/support/tickets?status=open", admin).Expect(200)), 1)
	eq(t, size(t, api.get("/v1/support/tickets?mine=true", admin).Expect(200)), 0)
	eq(t, s(t, api.get("/v1/support/tickets/"+id, owner).Expect(200), "subject"), "Erro ao salvar o orçamento")
	// Not from another company
	stranger := api.signup("Outra Loja")
	api.get("/v1/support/tickets/"+id, stranger).Problem(404, "not_found")

	// The support answers: the ticket waits for the user, who hears of it
	op, _ := api.operator()
	api.get("/v1/platform/support/tickets", owner).Problem(401, "token_invalid")
	found := api.get("/v1/platform/support/tickets?status=waiting_support&q="+number, op).Expect(200)
	eq(t, size(t, found), 1)
	eq(t, s(t, arr(t, found)[0], "companyName"), "Loja Suporte")
	answered := api.post("/v1/platform/support/tickets/"+id+"/messages", M{"body": "Corrigimos; pode tentar de novo?"}, op).Expect(201)
	eq(t, s(t, answered, "status"), "waiting_user")
	eq(t, s(t, answered, "lastAuthor"), "operator")
	eq(t, s(t, answered, "messages[1].author"), "operator")
	eq(t, mailed(t, seller.Email, "support_reply", number), 1)

	// The user answers back
	again := api.post("/v1/support/tickets/"+id+"/messages", ticketForm([]string{"body", "Funcionou, obrigado!"},
		attached{"ok.png", "image/png", pngImage()}), seller).Expect(201)
	eq(t, s(t, again, "status"), "waiting_support")
	eq(t, size(t, at(again, "messages[2].attachments")), 1)
	eq(t, mailed(t, supportEmail, "support_user_reply", number), 1)

	// Closed: the user hears of it, and may reopen it by replying within 7 days
	closed := api.action("/v1/platform/support/tickets/"+id+"/close", op).Expect(200)
	eq(t, s(t, closed, "status"), "closed")
	truth(t, at(closed, "reopenUntil") != nil, "reopenUntil")
	eq(t, mailed(t, seller.Email, "support_closed", number), 1)
	api.action("/v1/platform/support/tickets/"+id+"/close", op).Problem(409, "ticket_closed")
	reopened := api.post("/v1/support/tickets/"+id+"/messages", M{"body": "Voltou a acontecer."}, seller).Expect(201)
	eq(t, s(t, reopened, "status"), "waiting_support")
	eqJSON(t, at(reopened, "closedAt"), "null")
	// After 7 days, a reply is a new ticket
	api.action("/v1/platform/support/tickets/"+id+"/close", op).Expect(200)
	exec(t, "", "update public.support_ticket set closed_at = now() - interval '8 days' where id = $1", id)
	api.post("/v1/support/tickets/"+id+"/messages", M{"body": "E agora?"}, seller).Problem(409, "ticket_closed")
	// The support may always reopen it
	eq(t, s(t, api.post("/v1/platform/support/tickets/"+id+"/messages", M{"body": "Reabrimos."}, op).Expect(201), "status"), "waiting_user")

	actions := query(t, "", "select action from public.platform_audit where target_type = 'support_ticket' and target_id = $1 order by created_at", id)
	eq(t, len(actions), 4) // the close refused (409) audits nothing
	eq(t, actions[0]["action"], any("support.ticket_replied"))
	eq(t, actions[1]["action"], any("support.ticket_closed"))
}

func TestAnOperatorOpensATicketForAUser(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja Contato")
	stranger := api.signup("Loja Alheia")
	op, _ := api.operator()
	body := M{"companyId": strings.ToLower(owner.CompanyID), "userId": owner.UserID, "subject": "Confirme o endereço",
		"category": "question", "body": "Precisamos confirmar o endereço da empresa."}
	opened := api.post("/v1/platform/support/tickets", body, op).Expect(201)
	id := s(t, opened, "id")
	eq(t, s(t, opened, "status"), "waiting_user")
	eq(t, s(t, opened, "openedBy"), "operator")
	eq(t, s(t, opened, "companyId"), owner.CompanyID)
	eq(t, mailed(t, owner.Email, "support_created", fmt.Sprint(at(opened, "number"))), 1)
	eq(t, s(t, api.get("/v1/support/tickets/"+id, owner).Expect(200), "messages[0].author"), "operator")
	eq(t, size(t, api.get("/v1/platform/support/tickets?companyId="+owner.CompanyID, op).Expect(200)), 1)
	eq(t, size(t, api.get("/v1/platform/support/tickets?category=billing", op).Expect(200)), 0)
	// Without SUPPORT_EMAIL, the reply of the user e-mails nobody
	api.post("/v1/support/tickets/"+id+"/messages", M{"body": "Está certo."}, owner).Expect(201)
	eq(t, scalar[int](t, "", "select count(*)::int from public.email_outbox where template like 'support_user%' and payload->>'number' = $1",
		fmt.Sprint(at(opened, "number"))), 0)

	// The user must be of the company
	api.post("/v1/platform/support/tickets", with(body, "userId", stranger.UserID), op).Invalid("userId")
	api.post("/v1/platform/support/tickets", with(body, "companyId", cnpj()), op).Invalid("companyId")
	api.post("/v1/platform/support/tickets", with(body, "userId", nil), op).Invalid("userId")
	// Only operators
	api.post("/v1/platform/support/tickets", body, owner).Problem(401, "token_invalid")
	api.get("/v1/platform/support/tickets/"+uuidV7(), op).Problem(404, "not_found")
}

func TestATicketIsChecked(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja Regras")
	ok := M{"subject": "Dúvida", "category": "question", "body": "Como emito um orçamento?"}
	api.post("/v1/support/tickets", with(ok, "subject", " "), owner).Invalid("subject")
	api.post("/v1/support/tickets", with(ok, "subject", strings.Repeat("a", 201)), owner).Invalid("subject")
	api.post("/v1/support/tickets", with(ok, "category", "urgent"), owner).Invalid("category")
	api.post("/v1/support/tickets", with(ok, "body", ""), owner).Invalid("body")
	six := make([]attached, 6)
	for i := range six {
		six[i] = attached{fmt.Sprintf("%d.png", i), "image/png", pngImage()}
	}
	api.post("/v1/support/tickets", ticketForm([]string{"subject", "S", "category", "problem", "body", "B"}, six...), owner).Invalid("files")
	api.post("/v1/support/tickets", ticketForm([]string{"subject", "S", "category", "problem", "body", "B"},
		attached{"script.sh", "image/png", []byte("#!/bin/sh\necho oi\n")}), owner).Problem(415, "unsupported_media_type")
	api.post("/v1/support/tickets", ticketForm([]string{"subject", "S", "category", "problem", "body", "B"},
		attached{"vazio.pdf", "application/pdf", nil}), owner).Invalid("files[0]")
	// 10 MB in all, under the limit of the body
	half := append([]byte("%PDF-1.4\n"), make([]byte, 5_300_000)...)
	api.post("/v1/support/tickets", ticketForm([]string{"subject", "S", "category", "problem", "body", "B"},
		attached{"a.pdf", "application/pdf", half}, attached{"b.pdf", "application/pdf", half}), owner).Invalid("files")
	eq(t, scalar[int](t, "", "select count(*)::int from public.support_ticket where company_id = $1", owner.CompanyID), 0)

	// A read-only company (unpaid) may still ask for help
	exec(t, "", "update public.subscription set status = 'read_only' where company_id = $1", owner.CompanyID)
	api.app.Accesses.Invalidate()
	api.post("/v1/colors", M{"name": "Verde"}, owner).Problem(402, "subscription_read_only")
	id := s(t, api.post("/v1/support/tickets", with(ok, "category", "billing"), owner).Expect(201), "id")
	api.post("/v1/support/tickets/"+id+"/messages", M{"body": "Já paguei."}, owner).Expect(201)

	// A suspended member opens none
	exec(t, "", "update public.subscription set status = 'active' where company_id = $1", owner.CompanyID)
	api.app.Accesses.Invalidate()
	seller := api.member(owner, "seller")
	api.put("/v1/users/"+api.memberID(owner, seller.Email), M{"roleIds": A{api.roleID(owner, "seller")}, "status": "suspended"}, owner).Expect(200)
	api.post("/v1/support/tickets", ok, seller).Problem(403, "membership_inactive")
}

// with is a copy of the body with the field set
func with(body M, field string, value any) M {
	out := M{}
	for k, v := range body {
		out[k] = v
	}
	out[field] = value
	return out
}
