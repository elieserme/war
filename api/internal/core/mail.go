package core

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"fmt"
	"html"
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

func compose(to, subject, greeting, text, action, link string) MailMessage {
	e := html.EscapeString
	return MailMessage{To: to, Subject: subject,
		Text: fmt.Sprintf("%s\n\n%s\n\n%s: %s\n", greeting, text, action, link),
		HTML: fmt.Sprintf("<p>%s</p><p>%s</p><p><a href=\"%s\">%s</a></p>", e(greeting), e(text), e(link), e(action))}
}

// Render is the e-mail of email_outbox.template, in Portuguese, as text and HTML
func Render(template, to string, payload map[string]string) (MailMessage, error) {
	get := func(key string) string { return payload[key] }
	greeting := "Olá,"
	if name := strings.TrimSpace(get("name")); name != "" {
		greeting = fmt.Sprintf("Olá, %s,", get("name"))
	}
	link := get("link")
	switch template {
	case "welcome":
		return compose(to, "Bem-vindo à "+get("company"), greeting,
			fmt.Sprintf("A empresa %s foi criada e você já pode usar o sistema.", get("company")), "Acessar", link), nil
	case "invite":
		return compose(to, "Convite para "+get("company"), greeting,
			fmt.Sprintf("Você foi convidado para fazer parte de %s. O convite vale por %s horas.", get("company"), get("hours")),
			"Aceitar o convite", link), nil
	case "reset_password":
		return compose(to, "Redefinição de senha", greeting,
			fmt.Sprintf("Recebemos um pedido para redefinir a sua senha. O link vale por %s minutos. Se não foi você, ignore este e-mail.", get("minutes")),
			"Redefinir a senha", link), nil
	case "company_inactive":
		return compose(to, fmt.Sprintf("%s será excluída em %s dias", get("company"), get("days")), greeting,
			fmt.Sprintf("Ninguém entra em %s há %s dias. Se ninguém entrar até %s, a empresa e todos os seus dados serão excluídos e não poderão ser recuperados. Para mantê-la, basta entrar no sistema.",
				get("company"), get("inactiveDays"), get("deleteOn")), "Entrar", link), nil
	// The cobrança (10 §3.4): number, total (formatted), plan, period, dueOn, readOnlyOn
	case "invoice_created":
		return compose(to, fmt.Sprintf("Fatura %s de %s: %s", get("number"), get("company"), get("total")), greeting,
			fmt.Sprintf("A fatura %s de %s, do plano %s (%s), no valor de %s, vence em %s. Pague por Pix, cartão ou boleto.",
				get("number"), get("company"), get("plan"), get("period"), get("total"), get("dueOn")), "Pagar a fatura", link), nil
	case "invoice_due_soon":
		return compose(to, fmt.Sprintf("A fatura %s de %s vence amanhã", get("number"), get("company")), greeting,
			fmt.Sprintf("A fatura %s de %s, no valor de %s, vence amanhã, %s.", get("number"), get("company"), get("total"), get("dueOn")),
			"Pagar a fatura", link), nil
	case "invoice_overdue":
		return compose(to, fmt.Sprintf("A fatura %s de %s venceu", get("number"), get("company")), greeting,
			fmt.Sprintf("A fatura %s de %s, no valor de %s, venceu em %s. Pague até %s para continuar usando o sistema normalmente; depois disso, a empresa fica somente leitura.",
				get("number"), get("company"), get("total"), get("dueOn"), get("readOnlyOn")), "Pagar a fatura", link), nil
	case "subscription_read_only":
		return compose(to, get("company")+" está somente leitura", greeting,
			fmt.Sprintf("A fatura %s de %s, no valor de %s, segue em aberto. Até o pagamento, dá para ver e exportar os dados, mas não para gravar.",
				get("number"), get("company"), get("total")), "Pagar a fatura", link), nil
	case "invoice_paid":
		return compose(to, fmt.Sprintf("Pagamento recebido: fatura %s de %s", get("number"), get("company")), greeting,
			fmt.Sprintf("Recebemos o pagamento da fatura %s de %s, no valor de %s. Obrigado!", get("number"), get("company"), get("total")),
			"Ver a assinatura", link), nil
	}
	return MailMessage{}, fmt.Errorf("unknown e-mail template %s", template)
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
	maxAttempts   = 5
	sendBatch     = 20
)

// SendPending sends the pending e-mails (02 §12). Rows are claimed with FOR UPDATE SKIP
// LOCKED; a failure is retried with a growing delay (1 min, 2 min, ...), up to 5 attempts.
func SendPending(ctx context.Context, db *DB, mailer Mailer) (int, error) {
	conn, err := db.Acquire(ctx)
	if err != nil {
		return 0, err
	}
	defer conn.Release()
	tx, err := conn.Begin(ctx)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback(ctx)
	var locked bool
	if err := tx.QueryRow(ctx, "select pg_try_advisory_xact_lock($1)", SendLock).Scan(&locked); err != nil || !locked {
		return 0, err
	}
	rows, err := tx.Query(ctx, `select id, to_email, template, payload, attempts from email_outbox
		where status = 'pending' and send_after <= now() order by send_after limit $1 for update skip locked`, sendBatch)
	if err != nil {
		return 0, err
	}
	type pending struct {
		id           uuid.UUID
		to, template string
		payload      []byte
		attempts     int16
	}
	var list []pending
	for rows.Next() {
		var p pending
		if err := rows.Scan(&p.id, &p.to, &p.template, &p.payload, &p.attempts); err != nil {
			rows.Close()
			return 0, err
		}
		list = append(list, p)
	}
	rows.Close()
	for _, p := range list {
		payload := map[string]string{}
		json.Unmarshal(p.payload, &payload)
		message, err := Render(p.template, p.to, payload)
		if err == nil {
			err = mailer.Send(ctx, message)
		}
		attempt := p.attempts + 1
		if err == nil {
			_, err = tx.Exec(ctx, "update email_outbox set status = 'sent', sent_at = now(), attempts = $1 where id = $2", attempt, p.id)
			if err != nil {
				return 0, err
			}
			continue
		}
		slog.Warn("E-mail failed", "id", p.id, "template", p.template, "attempt", attempt, "error", err)
		status := "pending"
		if attempt >= maxAttempts {
			status = "failed"
		}
		if _, err := tx.Exec(ctx, `update email_outbox set status = $1, attempts = $2, last_error = $3,
			send_after = now() + make_interval(mins => $5) where id = $4`, status, attempt, err.Error(), p.id, int32(attempt)); err != nil {
			return 0, err
		}
	}
	return len(list), tx.Commit(ctx)
}

// Cleanup deletes tokens and invitations expired for more than 7 days; false when another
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
		} {
			if _, err := tx.Exec(ctx, sql); err != nil {
				return false, err
			}
		}
	}
	return locked, tx.Commit(ctx)
}
