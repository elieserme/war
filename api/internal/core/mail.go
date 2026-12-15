package core

import (
	"context"
	"crypto/tls"
	_ "embed"
	"encoding/json"
	"fmt"
	"html/template"
	"log/slog"
	"mime"
	"net"
	"net/mail"
	"net/smtp"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/google/uuid"
)

// E-mails (03 §11): written to email_outbox in the business transaction, so one is sent only
// if that commits, and the worker sends them with retries even if SMTP is down.

// Held, while set (by seed-demo), makes the e-mails wait a century, so the worker of another
// process never sends them before the seed deletes them
var Held atomic.Bool

// Enqueue adds an e-mail to send after the commit of tx
func Enqueue(tx *Tx, company string, to, template string, payload map[string]string) error {
	var companyID any
	if company != "" {
		companyID = company
	}
	sendAfter := tx.Now
	if Held.Load() {
		sendAfter = sendAfter.AddDate(100, 0, 0)
	}
	return tx.X(`insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
		values ($1, $2, $3, $4, $5, 'pending', 0, $7, $6)`,
		NewID(), companyID, to, template, string(Marshal(payload)), tx.Now, sendAfter)
}

type MailMessage struct{ To, Subject, Text, HTML string }

// The e-mail of the decisao.net brand (the layout is mail.html)
const (
	mailBrand    = "decisao.net"
	mailBrandURL = "https://decisao.net"
)

//go:embed mail.html
var mailHTML string

var mailPage = template.Must(template.New("mail").Parse(mailHTML))

// The colors of a tone: the eyebrow, the callout and its border
type mailTone struct{ FG, BG, Border template.CSS }

var mailTones = map[string]mailTone{
	"info":    {BrandNavy, "#eef1fb", BrandNavy},
	"warning": {"#8a5300", "#fff6e5", "#f0b44c"},
	"danger":  {"#a1261d", "#fdeeec", "#e8837a"},
	"success": {"#1d6b3f", "#e9f7ef", "#5fbf86"},
}

// The content of an e-mail: a heading over the greeting, paragraphs, an optional callout in the
// color of the tone, rows of details (those without a value are left out), the button and a note
type mailContent struct {
	subject, eyebrow, tone, heading string
	paragraphs                      []string
	callout                         string
	details                         [][2]string
	action, note                    string
}

type mailView struct {
	Subject, Brand, BrandURL, Preheader, Eyebrow, Heading, Greeting string
	Color                                                           template.CSS
	Tone                                                            mailTone
	Paragraphs                                                      []string
	Callout                                                         string
	Details                                                         [][2]string
	Action, Link, Note                                              string
}

// rows pairs labels and values, leaving out the empty values
func rows(pairs ...string) [][2]string {
	var out [][2]string
	for i := 0; i+1 < len(pairs); i += 2 {
		if strings.TrimSpace(pairs[i+1]) != "" {
			out = append(out, [2]string{pairs[i], pairs[i+1]})
		}
	}
	return out
}

func compose(to, greeting, link string, c mailContent) (MailMessage, error) {
	view := mailView{Subject: c.subject, Brand: mailBrand, BrandURL: mailBrandURL, Eyebrow: c.eyebrow,
		Heading: c.heading, Greeting: greeting, Color: BrandNavy, Tone: mailTones[c.tone],
		Paragraphs: c.paragraphs, Callout: c.callout, Details: c.details, Action: c.action, Link: link, Note: c.note}
	if len(c.paragraphs) > 0 {
		view.Preheader = c.paragraphs[0]
	}
	var page strings.Builder
	if err := mailPage.Execute(&page, view); err != nil {
		return MailMessage{}, err
	}
	text := []string{greeting}
	text = append(text, c.paragraphs...)
	if c.callout != "" {
		text = append(text, c.callout)
	}
	if len(c.details) > 0 {
		lines := make([]string, len(c.details))
		for i, d := range c.details {
			lines[i] = d[0] + ": " + d[1]
		}
		text = append(text, strings.Join(lines, "\n"))
	}
	if link != "" {
		text = append(text, c.action+": "+link)
	}
	if c.note != "" {
		text = append(text, c.note)
	}
	text = append(text, "--\n"+mailBrand+" · "+mailBrandURL+"\nEste é um e-mail automático; não é preciso respondê-lo.")
	return MailMessage{To: to, Subject: c.subject, Text: strings.Join(text, "\n\n") + "\n", HTML: page.String()}, nil
}

// Render is the e-mail of email_outbox.template, in Portuguese, as text and HTML
func Render(name, to string, payload map[string]string) (MailMessage, error) {
	get := func(key string) string { return payload[key] }
	greeting := "Olá,"
	if n := strings.TrimSpace(get("name")); n != "" {
		greeting = fmt.Sprintf("Olá, %s,", get("name"))
	}
	company, number, total, dueOn := get("company"), get("number"), get("total"), get("dueOn")
	var c mailContent
	switch name {
	case "welcome":
		c = mailContent{subject: "Bem-vindo à " + company, eyebrow: "Boas-vindas", tone: "info",
			heading: "Tudo pronto para começar",
			paragraphs: []string{
				fmt.Sprintf("A empresa %s foi criada e você já pode usar o sistema.", company),
				"Cadastre os produtos e os clientes, registre as vendas, abra as ordens de serviço e acompanhe o financeiro, tudo no mesmo lugar.",
			},
			action: "Acessar"}
	case "invite":
		c = mailContent{subject: "Convite para " + company, eyebrow: "Convite", tone: "info",
			heading:    "Você foi convidado para " + company,
			paragraphs: []string{fmt.Sprintf("Você foi convidado para fazer parte de %s. O convite vale por %s horas.", company, get("hours"))},
			action:     "Aceitar o convite", note: "Se você não esperava este convite, ignore este e-mail."}
	case "reset_password":
		c = mailContent{subject: "Redefinição de senha", eyebrow: "Segurança", tone: "info",
			heading:    "Redefina a sua senha",
			paragraphs: []string{fmt.Sprintf("Recebemos um pedido para redefinir a sua senha. O link vale por %s minutos.", get("minutes"))},
			action:     "Redefinir a senha", note: "Se não foi você, ignore este e-mail: a sua senha continua a mesma."}
	case "company_inactive":
		c = mailContent{subject: fmt.Sprintf("%s será excluída em %s dias", company, get("days")), eyebrow: "Importante", tone: "danger",
			heading:    fmt.Sprintf("%s será excluída em %s dias", company, get("days")),
			paragraphs: []string{fmt.Sprintf("Ninguém entra em %s há %s dias.", company, get("inactiveDays"))},
			callout:    fmt.Sprintf("Se ninguém entrar até %s, a empresa e todos os seus dados serão excluídos e não poderão ser recuperados.", get("deleteOn")),
			action:     "Entrar", note: "Para mantê-la, basta entrar no sistema."}
	// The cobrança (10 §3.4): number, total (formatted), plan, period, dueOn, readOnlyOn
	case "invoice_created":
		plan := get("plan")
		if p := get("period"); plan != "" && p != "" {
			plan += " (" + p + ")"
		}
		c = mailContent{subject: fmt.Sprintf("Fatura %s de %s: %s", number, company, total), eyebrow: "Assinatura", tone: "info",
			heading:    "Nova fatura disponível",
			paragraphs: []string{fmt.Sprintf("A fatura %s de %s está disponível. Pague por Pix, cartão ou boleto.", number, company)},
			details:    rows("Fatura", number, "Plano", plan, "Valor", total, "Vencimento", dueOn),
			action:     "Pagar a fatura"}
	case "invoice_due_soon":
		c = mailContent{subject: fmt.Sprintf("A fatura %s de %s vence amanhã", number, company), eyebrow: "Lembrete", tone: "warning",
			heading:    "A fatura vence amanhã",
			paragraphs: []string{fmt.Sprintf("A fatura %s de %s vence amanhã, %s.", number, company, dueOn)},
			details:    rows("Fatura", number, "Valor", total, "Vencimento", dueOn),
			action:     "Pagar a fatura"}
	case "invoice_overdue":
		c = mailContent{subject: fmt.Sprintf("A fatura %s de %s venceu", number, company), eyebrow: "Fatura vencida", tone: "danger",
			heading:    "A fatura venceu",
			paragraphs: []string{fmt.Sprintf("A fatura %s de %s venceu em %s.", number, company, dueOn)},
			callout:    fmt.Sprintf("Pague até %s para continuar usando o sistema normalmente; depois disso, a empresa fica somente leitura.", get("readOnlyOn")),
			details:    rows("Fatura", number, "Valor", total, "Vencimento", dueOn),
			action:     "Pagar a fatura"}
	case "subscription_read_only":
		c = mailContent{subject: company + " está somente leitura", eyebrow: "Somente leitura", tone: "danger",
			heading:    company + " está somente leitura",
			paragraphs: []string{fmt.Sprintf("A fatura %s de %s segue em aberto.", number, company)},
			callout:    "Até o pagamento, dá para ver e exportar os dados, mas não para gravar.",
			details:    rows("Fatura", number, "Valor", total),
			action:     "Pagar a fatura"}
	case "invoice_paid":
		c = mailContent{subject: fmt.Sprintf("Pagamento recebido: fatura %s de %s", number, company), eyebrow: "Pagamento confirmado", tone: "success",
			heading:    "Pagamento recebido",
			paragraphs: []string{fmt.Sprintf("Recebemos o pagamento da fatura %s de %s. Obrigado!", number, company)},
			details:    rows("Fatura", number, "Valor", total),
			action:     "Ver a assinatura"}
	// The support tickets (04 §15): number, subject, category (its label), author, excerpt (of
	// the message); to the support team (support_opened, support_user_reply) and to the user
	case "support_opened":
		c = mailContent{subject: fmt.Sprintf("Chamado #%s de %s: %s", get("number"), company, get("subject")), eyebrow: "Novo chamado", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("%s abriu o chamado #%s em %s.", get("author"), get("number"), company)},
			callout:    get("excerpt"),
			details:    rows("Chamado", "#"+get("number"), "Empresa", company, "Categoria", get("category")),
			action:     "Abrir no painel"}
	case "support_user_reply":
		c = mailContent{subject: fmt.Sprintf("Nova resposta no chamado #%s de %s", get("number"), company), eyebrow: "Resposta do cliente", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("%s respondeu ao chamado #%s de %s.", get("author"), get("number"), company)},
			callout:    get("excerpt"),
			action:     "Abrir no painel"}
	case "support_reply":
		c = mailContent{subject: fmt.Sprintf("Resposta ao chamado #%s: %s", get("number"), get("subject")), eyebrow: "Suporte", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("A equipe de suporte respondeu ao seu chamado #%s.", get("number"))},
			callout:    get("excerpt"),
			action:     "Ver o chamado", note: "Para responder, use o botão acima: as respostas a este e-mail não são lidas."}
	case "support_created":
		c = mailContent{subject: fmt.Sprintf("O suporte abriu o chamado #%s: %s", get("number"), get("subject")), eyebrow: "Suporte", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("A equipe de suporte abriu o chamado #%s para você, em %s.", get("number"), company)},
			callout:    get("excerpt"),
			action:     "Ver o chamado", note: "Para responder, use o botão acima: as respostas a este e-mail não são lidas."}
	case "support_closed":
		c = mailContent{subject: fmt.Sprintf("Chamado #%s encerrado: %s", get("number"), get("subject")), eyebrow: "Chamado encerrado", tone: "success",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("A equipe de suporte encerrou o chamado #%s. Esperamos ter ajudado!", get("number"))},
			action:     "Ver o chamado", note: "Se ainda precisar de ajuda, responda ao chamado em até 7 dias para reabri-lo; depois disso, abra um novo."}
	// Public website contact form: contact_received notifies SUPPORT_EMAIL; contact_reply sends the
	// operator's full answer to the visitor.
	case "contact_received":
		c = mailContent{subject: fmt.Sprintf("Novo contato #%s: %s", get("number"), get("subject")), eyebrow: "Formulário de contato", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("%s (%s) enviou uma mensagem pelo formulário de contato do site.", get("sender"), get("email"))},
			callout:    get("excerpt"),
			details:    rows("Contato", "#"+get("number"), "Nome", get("sender"), "E-mail", get("email"), "Telefone", get("phone")),
			action:     "Abrir no painel"}
	case "contact_reply":
		replyEmail := get("replyEmail")
		if replyEmail == "" {
			replyEmail = "info@decisao.net"
		}
		c = mailContent{subject: fmt.Sprintf("Re: %s (Contato #%s)", get("subject"), get("number")), eyebrow: "Resposta ao seu contato", tone: "info",
			heading:    get("subject"),
			paragraphs: []string{fmt.Sprintf("%s, da equipe decisao.net, respondeu à sua mensagem (#%s):", get("author"), get("number"))},
			callout:    get("reply"),
			note:       fmt.Sprintf("Se quiser continuar a conversa, escreva para %s ou envie uma nova mensagem em decisao.net.", replyEmail)}
	// The second factor of the user (02 §5.6): mfa_disabled says by whom (by), mfa_recovery_used
	// how many recovery codes are left (left)
	// The certificate A1 of the fiscal emission (11 §3): days, validUntil
	case "certificate_expiring":
		when := "em " + get("days") + " dias"
		if get("days") == "1" {
			when = "amanhã"
		}
		c = mailContent{subject: fmt.Sprintf("O certificado digital de %s vence %s", company, when), eyebrow: "Emissão fiscal", tone: "warning",
			heading:    "O certificado digital vence " + when,
			paragraphs: []string{fmt.Sprintf("O certificado A1 de %s vence em %s. Depois disso, as notas fiscais não podem ser emitidas.", company, get("validUntil"))},
			callout:    "Renove o certificado com a sua certificadora e envie o novo arquivo em Configurações › Fiscal.",
			details:    rows("Empresa", company, "Validade", get("validUntil")),
			action:     "Enviar o novo certificado"}
	case "certificate_expired":
		c = mailContent{subject: fmt.Sprintf("O certificado digital de %s venceu", company), eyebrow: "Emissão fiscal", tone: "danger",
			heading:    "O certificado digital venceu",
			paragraphs: []string{fmt.Sprintf("O certificado A1 de %s venceu em %s, e as notas fiscais não podem ser emitidas até o envio de um novo.", company, get("validUntil"))},
			details:    rows("Empresa", company, "Validade", get("validUntil")),
			action:     "Enviar o novo certificado"}
	case "mfa_enabled":
		c = mailContent{subject: "Verificação em duas etapas ativada", eyebrow: "Segurança", tone: "success",
			heading: "Verificação em duas etapas ativada",
			paragraphs: []string{"A verificação em duas etapas foi ativada na sua conta: além da senha, o código do aplicativo autenticador será pedido ao entrar.",
				"Guarde os códigos de recuperação em lugar seguro: são o único jeito de entrar se você perder o celular."},
			action: "Ver a segurança da conta", note: "Se não foi você, troque a sua senha agora e fale com o proprietário da empresa."}
	case "mfa_disabled":
		c = mailContent{subject: "Verificação em duas etapas desativada", eyebrow: "Segurança", tone: "warning",
			heading:    "Verificação em duas etapas desativada",
			paragraphs: []string{fmt.Sprintf("A verificação em duas etapas da sua conta foi desativada por %s. Agora basta a senha para entrar.", get("by"))},
			callout:    "Recomendamos ativá-la de novo: é o que protege a conta se alguém descobrir a sua senha.",
			action:     "Ativar de novo", note: "Se você não pediu isso, troque a sua senha agora e fale com o suporte."}
	case "mfa_recovery_used":
		c = mailContent{subject: "Um código de recuperação foi usado", eyebrow: "Segurança", tone: "warning",
			heading:    "Um código de recuperação foi usado",
			paragraphs: []string{fmt.Sprintf("Alguém entrou na sua conta com um código de recuperação. Restam %s códigos.", get("left"))},
			callout:    "Se você perdeu o celular, gere novos códigos ou reconfigure a verificação em duas etapas.",
			action:     "Ver a segurança da conta", note: "Se não foi você, troque a sua senha agora e fale com o suporte."}
	// The sign in with Google and Apple (02 §5.7): social_login_linked says which provider
	// (provider), social_login_disabled and _enabled by whom (by)
	case "social_login_linked":
		c = mailContent{subject: "Conta " + get("provider") + " conectada", eyebrow: "Segurança", tone: "success",
			heading:    "Conta " + get("provider") + " conectada",
			paragraphs: []string{fmt.Sprintf("A sua conta %s foi conectada à sua conta decisao.net: agora você também pode entrar com ela. O e-mail e a senha continuam valendo.", get("provider"))},
			action:     "Ver a segurança da conta", note: "Se não foi você, desconecte a conta em Minha conta › Segurança, troque a sua senha e fale com o suporte."}
	case "social_login_disabled":
		c = mailContent{subject: "Login com Google e Apple desativado", eyebrow: "Segurança", tone: "warning",
			heading:    "Login com Google e Apple desativado",
			paragraphs: []string{fmt.Sprintf("O login com Google e Apple da sua conta foi desativado por %s. As contas conectadas foram desconectadas e as sessões abertas foram encerradas.", get("by")), "Para entrar, use o seu e-mail e a sua senha."},
			action:     "Ver a segurança da conta", note: "Se você não pediu isso, fale com o proprietário da empresa ou com o suporte."}
	case "social_login_enabled":
		c = mailContent{subject: "Login com Google e Apple reativado", eyebrow: "Segurança", tone: "success",
			heading:    "Login com Google e Apple reativado",
			paragraphs: []string{fmt.Sprintf("O login com Google e Apple da sua conta foi reativado por %s. Você pode conectar as suas contas de novo em Minha conta › Segurança.", get("by"))},
			action:     "Ver a segurança da conta", note: "Se você não pediu isso, fale com o proprietário da empresa ou com o suporte."}
	default:
		return MailMessage{}, fmt.Errorf("unknown e-mail template %s", name)
	}
	return compose(to, greeting, get("link"), c)
}

type Mailer interface {
	Send(ctx context.Context, m MailMessage) error
}

// MockMailer keeps the e-mails in memory (MAIL_MOCK=true: tests and development)
type MockMailer struct {
	mu   sync.Mutex
	Sent []MailMessage
}

func (m *MockMailer) Send(_ context.Context, message MailMessage) error {
	slog.Info("E-mail (mock)", "to", message.To, "subject", message.Subject)
	m.mu.Lock()
	m.Sent = append(m.Sent, message)
	m.mu.Unlock()
	return nil
}

// SMTPMailer sends by SMTP, with STARTTLS when SMTP_TLS=true
type SMTPMailer struct {
	addr, host, username, password string
	tls                            bool
	from                           *mail.Address
}

func NewSMTPMailer(s *Settings) (*SMTPMailer, error) {
	from, err := mail.ParseAddress(s.MailFrom)
	if err != nil {
		return nil, fmt.Errorf("MAIL_FROM: %w", err)
	}
	return &SMTPMailer{addr: net.JoinHostPort(s.SMTPHost, strconv.Itoa(s.SMTPPort)), host: s.SMTPHost,
		username: s.SMTPUsername, password: s.SMTPPassword, tls: s.SMTPTLS, from: from}, nil
}

func (m *SMTPMailer) Send(ctx context.Context, message MailMessage) error {
	to, err := mail.ParseAddress(message.To)
	if err != nil {
		return fmt.Errorf("to: %w", err)
	}
	dialer := net.Dialer{Timeout: 30 * time.Second}
	conn, err := dialer.DialContext(ctx, "tcp", m.addr)
	if err != nil {
		return err
	}
	client, err := smtp.NewClient(conn, m.host)
	if err != nil {
		conn.Close()
		return err
	}
	defer client.Close()
	if m.tls {
		if err := client.StartTLS(&tls.Config{ServerName: m.host}); err != nil {
			return err
		}
	}
	if m.username != "" {
		if err := client.Auth(smtp.PlainAuth("", m.username, m.password, m.host)); err != nil {
			return err
		}
	}
	if err := client.Mail(m.from.Address); err != nil {
		return err
	}
	if err := client.Rcpt(to.Address); err != nil {
		return err
	}
	w, err := client.Data()
	if err != nil {
		return err
	}
	boundary := "decisao-" + uuid.NewString()
	fmt.Fprintf(w, "From: %s\r\nTo: %s\r\nSubject: %s\r\nMIME-Version: 1.0\r\nContent-Type: multipart/alternative; boundary=%s\r\n\r\n",
		m.from.String(), to.String(), mime.QEncoding.Encode("utf-8", message.Subject), boundary)
	for _, part := range [][2]string{{"text/plain", message.Text}, {"text/html", message.HTML}} {
		fmt.Fprintf(w, "--%s\r\nContent-Type: %s; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\n%s\r\n", boundary, part[0], part[1])
	}
	fmt.Fprintf(w, "--%s--\r\n", boundary)
	if err := w.Close(); err != nil {
		return err
	}
	return client.Quit()
}

// Advisory lock keys of the jobs (pg_try_advisory_xact_lock)
const (
	SendLock      = 1_001
	CleanupLock   = 1_002
	RetentionLock = 1_003
	BillingLock   = 1_004
	FiscalLock    = 1_005
	maxAttempts   = 5
	sendBatch     = 20
)

// SendPending sends the pending e-mails (02 §12). Rows are claimed in a short transaction by
// bumping send_after, then delivered via SMTP outside any DB transaction so a failure or
// shutdown never rolls back already-sent rows.
func SendPending(ctx context.Context, db *DB, mailer Mailer) (int, error) {
	type pending struct {
		id           uuid.UUID
		to, template string
		payload      []byte
		attempts     int16
	}
	var list []pending
	claim := func() error {
		conn, err := db.Acquire(ctx)
		if err != nil {
			return err
		}
		defer conn.Release()
		tx, err := conn.Begin(ctx)
		if err != nil {
			return err
		}
		defer tx.Rollback(context.WithoutCancel(ctx))
		var locked bool
		if err := tx.QueryRow(ctx, "select pg_try_advisory_xact_lock($1)", SendLock).Scan(&locked); err != nil || !locked {
			return err
		}
		rows, err := tx.Query(ctx, `select id, to_email, template, payload, attempts from email_outbox
			where status = 'pending' and send_after <= now() order by send_after limit $1 for update skip locked`, sendBatch)
		if err != nil {
			return err
		}
		var ids []uuid.UUID
		for rows.Next() {
			var p pending
			if err := rows.Scan(&p.id, &p.to, &p.template, &p.payload, &p.attempts); err != nil {
				rows.Close()
				return err
			}
			list = append(list, p)
			ids = append(ids, p.id)
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return err
		}
		if len(ids) == 0 {
			return nil
		}
		// Lease claimed rows for 5 minutes so other replicas will not pick them up during SMTP I/O.
		if _, err := tx.Exec(ctx, "update email_outbox set send_after = now() + interval '5 minutes' where id = any($1)", ids); err != nil {
			return err
		}
		return tx.Commit(ctx)
	}
	if err := claim(); err != nil || len(list) == 0 {
		return 0, err
	}
	for _, p := range list {
		payload := map[string]string{}
		err := json.Unmarshal(p.payload, &payload)
		var message MailMessage
		if err == nil {
			message, err = Render(p.template, p.to, payload)
		}
		if err == nil {
			err = mailer.Send(ctx, message)
		}
		attempt := p.attempts + 1
		updateCtx := context.WithoutCancel(ctx)
		conn, acqErr := db.Acquire(updateCtx)
		if acqErr != nil {
			return 0, acqErr
		}
		if err == nil {
			_, execErr := conn.Exec(updateCtx, "update email_outbox set status = 'sent', sent_at = now(), attempts = $1 where id = $2", attempt, p.id)
			conn.Release()
			if execErr != nil {
				return 0, execErr
			}
			continue
		}
		slog.Warn("E-mail failed", "id", p.id, "template", p.template, "attempt", attempt, "error", err)
		status := "pending"
		if attempt >= maxAttempts {
			status = "failed"
		}
		_, execErr := conn.Exec(updateCtx, `update email_outbox set status = $1, attempts = $2, last_error = $3,
			send_after = now() + make_interval(mins => $5) where id = $4`, status, attempt, err.Error(), p.id, int32(attempt))
		conn.Release()
		if execErr != nil {
			return 0, execErr
		}
	}
	return len(list), nil
}

// Cleanup deletes tokens and invitations expired for more than 7 days, and applies the
// retention of the contact form promised by the privacy policy (LGPD/GDPR): the sender's IP
// goes after 6 months, and a message 12 months after its last activity (reply or close), with
// its replies, the e-mails about it and the e-mail address in its audit rows; false when another
// replica holds the lock
func Cleanup(ctx context.Context, db *DB) (bool, error) {
	conn, err := db.Acquire(ctx)
	if err != nil {
		return false, err
	}
	defer conn.Release()
	tx, err := conn.Begin(ctx)
	if err != nil {
		return false, err
	}
	defer tx.Rollback(ctx)
	var locked bool
	if err := tx.QueryRow(ctx, "select pg_try_advisory_xact_lock($1)", CleanupLock).Scan(&locked); err != nil {
		return false, err
	}
	if locked {
		for _, sql := range []string{
			"delete from refresh_token where expires_at < now() - interval '7 days'",
			"delete from password_reset_token where expires_at < now() - interval '7 days'",
			"update invitation set status = 'expired' where status = 'pending' and expires_at < now()",
			// Accepted and revoked invitations stay, as the record of who joined or was turned away
			"delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'",
			// Contact form retention: the IP after 6 months, the message (its replies cascade)
			// 12 months after it was last answered or closed
			"update contact_message set ip = null where ip is not null and created_at < now() - interval '6 months'",
			`delete from contact_message
				where greatest(last_activity_at, coalesce(closed_at, last_activity_at)) < now() - interval '12 months'`,
			`delete from email_outbox where template in ('contact_received', 'contact_reply')
				and status <> 'pending' and created_at < now() - interval '12 months'`,
			// The audit rows stay, as the record of what the operators did, without the address
			`update platform_audit a set data = a.data - 'email'
				where a.target_type = 'contact_message' and a.data ? 'email'
				and not exists (select 1 from contact_message c where c.id::text = a.target_id)`,
		} {
			if _, err := tx.Exec(ctx, sql); err != nil {
				return false, err
			}
		}
	}
	return locked, tx.Commit(ctx)
}
