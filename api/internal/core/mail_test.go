package core

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// mailSamples are the payloads of every template, as the API enqueues them
var mailSamples = map[string]map[string]string{
	"welcome":                {"name": "Ana", "company": "Loja A", "link": "https://app.decisao.net/"},
	"invite":                 {"name": "", "company": "Loja A", "hours": "72", "link": "https://app.decisao.net/auth/invite?token=x"},
	"reset_password":         {"name": "Ana", "minutes": "30", "link": "https://app.decisao.net/auth/change-password?token=x"},
	"company_inactive":       {"name": "Ana", "company": "Loja A", "days": "14", "inactiveDays": "76", "deleteOn": "03/12/2026", "link": "https://app.decisao.net/"},
	"invoice_created":        {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "plan": "Essencial", "period": "dezembro de 2026", "dueOn": "10/12/2026", "link": "https://app.decisao.net/settings/subscription"},
	"invoice_due_soon":       {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "dueOn": "10/12/2026", "link": "https://app.decisao.net/settings/subscription"},
	"invoice_overdue":        {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "dueOn": "10/12/2026", "readOnlyOn": "17/12/2026", "link": "https://app.decisao.net/settings/subscription"},
	"subscription_read_only": {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "link": "https://app.decisao.net/settings/subscription"},
	"invoice_paid":           {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "link": "https://app.decisao.net/settings/subscription"},
	"support_opened":         {"company": "Loja A", "number": "42", "subject": "Erro ao emitir o orçamento", "category": "Problema", "author": "Ana", "excerpt": "Ao salvar o orçamento aparece um erro.\nJá tentei duas vezes.", "link": "https://admin.decisao.net/support/x"},
	"support_user_reply":     {"company": "Loja A", "number": "42", "subject": "Erro ao emitir o orçamento", "author": "Ana", "excerpt": "Segue o print.", "link": "https://admin.decisao.net/support/x"},
	"support_reply":          {"name": "Ana", "company": "Loja A", "number": "42", "subject": "Erro ao emitir o orçamento", "excerpt": "Corrigimos o problema; pode tentar de novo?", "link": "https://app.decisao.net/support/x"},
	"support_created":        {"name": "Ana", "company": "Loja A", "number": "43", "subject": "Atualização do cadastro", "excerpt": "Precisamos confirmar o endereço da empresa.", "link": "https://app.decisao.net/support/y"},
	"support_closed":         {"name": "Ana", "company": "Loja A", "number": "42", "subject": "Erro ao emitir o orçamento", "link": "https://app.decisao.net/support/x"},
	"certificate_expiring":   {"name": "Ana", "company": "Loja A", "days": "7", "validUntil": "29/11/2026", "link": "https://app.decisao.net/settings/fiscal"},
	"certificate_expired":    {"name": "Ana", "company": "Loja A", "days": "0", "validUntil": "22/11/2026", "link": "https://app.decisao.net/settings/fiscal"},
	"mfa_enabled":            {"name": "Ana", "link": "https://app.decisao.net/account/security"},
	"mfa_disabled":           {"name": "Ana", "by": "Bruno, proprietário de Loja A", "link": "https://app.decisao.net/account/security"},
	"mfa_recovery_used":      {"name": "Ana", "left": "9", "link": "https://app.decisao.net/account/security"},
	"social_login_linked":    {"name": "Ana", "provider": "Google", "link": "https://app.decisao.net/account/security"},
	"social_login_disabled":  {"name": "Ana", "by": "o suporte da plataforma", "link": "https://app.decisao.net/account/security"},
	"social_login_enabled":   {"name": "Ana", "by": "Bruno, proprietário de Loja A", "link": "https://app.decisao.net/account/security"},
}

func TestEveryEmailHasItsHTMLAndText(t *testing.T) {
	// MAIL_PREVIEW_DIR=<dir> writes the pages, to look at them in a browser
	preview := os.Getenv("MAIL_PREVIEW_DIR")
	for name, payload := range mailSamples {
		m, err := Render(name, "ana@e2e.test", payload)
		if err != nil {
			t.Fatal(name, err)
		}
		for _, want := range []string{"<!DOCTYPE html>", mailBrand, payload["link"], ">" + m.Subject + "<"} {
			if !strings.Contains(m.HTML, want) {
				t.Errorf("%s: the HTML has no %q", name, want)
			}
		}
		if !strings.Contains(m.Text, payload["link"]) || strings.Contains(m.Text, "<") {
			t.Errorf("%s: the text: %s", name, m.Text)
		}
		if strings.HasPrefix(name, "invoice") && !strings.Contains(m.HTML, "R$ 89,90") {
			t.Errorf("%s: no total in the details", name)
		}
		if preview != "" {
			os.WriteFile(filepath.Join(preview, name+".html"), []byte(m.HTML), 0o644)
			os.WriteFile(filepath.Join(preview, name+".txt"), []byte(m.Subject+"\n\n"+m.Text), 0o644)
		}
	}
}

func TestTheEmailEscapesThePayload(t *testing.T) {
	m, err := Render("welcome", "x@e2e.test", map[string]string{"name": "<b>Ana</b>", "company": `"Loja" & <i>`, "link": "javascript:alert(1)"})
	if err != nil {
		t.Fatal(err)
	}
	for _, bad := range []string{"<b>Ana", "<i>", `href="javascript:`} {
		if strings.Contains(m.HTML, bad) {
			t.Errorf("unescaped %q", bad)
		}
	}
	if !strings.Contains(m.HTML, "&lt;b&gt;Ana&lt;/b&gt;") {
		t.Error("the name is not escaped")
	}
}

func TestAnEmailWithoutAValueLeavesItsRowOut(t *testing.T) {
	m, _ := Render("invoice_created", "x@e2e.test", map[string]string{"company": "Loja A", "number": "1", "total": "R$ 1,00"})
	if strings.Contains(m.HTML, ">Plano<") || strings.Contains(m.HTML, ">Vencimento<") || !strings.Contains(m.HTML, ">Valor<") {
		t.Error(m.HTML)
	}
	if _, err := Render("nope", "x@e2e.test", nil); err == nil {
		t.Error("an unknown template renders")
	}
}
