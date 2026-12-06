package core

import (
	"errors"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/golang-jwt/jwt/v5"
	"github.com/google/uuid"
)

// The platform (10 §3.1): the accounts of who runs the SaaS (operators) and of the partners,
// apart from the users of the companies. Their access tokens are signed with the same keys
// but for another audience ({JWT_AUDIENCE}/platform), so a token of a company never opens a
// route of the platform, nor the other way round. Between the password and the TOTP code,
// a challenge token of 5 minutes ({JWT_AUDIENCE}/platform-mfa) carries the account.

const (
	PlatformOperator = "operator"
	PlatformPartner  = "partner"
)

// PlatformClaims are the claims of a platform token
type PlatformClaims struct {
	AccountID uuid.UUID
	Email     string
	Role      string
	SessionID uuid.UUID
}

func (j *JWT) platformAudience(mfa bool) string {
	if mfa {
		return j.audience + "/platform-mfa"
	}
	return j.audience + "/platform"
}

// IssuePlatform signs the access token of a platform session, or (mfa) the challenge of the
// second factor, whose session is the setup or check it is for
func (j *JWT) IssuePlatform(account uuid.UUID, email, role string, session uuid.UUID, mfa bool, issued,
	expires time.Time) (string, error) {
	if j.private == nil {
		return "", errors.New("no JWT private key")
	}
	token := jwt.NewWithClaims(jwt.SigningMethodRS256, jwt.MapClaims{
		"iss": j.issuer, "aud": j.platformAudience(mfa), "sub": account.String(), "upn": email, "role": role,
		"sid": session.String(), "jti": NewID().String(), "iat": issued.Unix(), "nbf": issued.Unix(),
		"exp": expires.Unix(),
	})
	return token.SignedString(j.private)
}

// ValidatePlatform is the claims of a valid platform token (or challenge), or the code of
// why it is not
func (j *JWT) ValidatePlatform(text string, mfa bool) (*PlatformClaims, string) {
	parsed, err := jwt.Parse(text, func(*jwt.Token) (any, error) { return j.public, nil },
		jwt.WithValidMethods([]string{"RS256"}), jwt.WithIssuer(j.issuer), jwt.WithAudience(j.platformAudience(mfa)),
		jwt.WithLeeway(60*time.Second), jwt.WithExpirationRequired())
	if err != nil {
		if errors.Is(err, jwt.ErrTokenExpired) {
			return nil, "token_expired"
		}
		return nil, "token_invalid"
	}
	claims, _ := parsed.Claims.(jwt.MapClaims)
	str := func(name string) string { s, _ := claims[name].(string); return s }
	account, err1 := uuid.Parse(str("sub"))
	session, err2 := uuid.Parse(str("sid"))
	role := str("role")
	if err1 != nil || err2 != nil || (role != PlatformOperator && role != PlatformPartner) {
		return nil, "token_invalid"
	}
	return &PlatformClaims{AccountID: account, Email: str("upn"), Role: role, SessionID: session}, ""
}

// PlatformCaller is the platform account of a request
type PlatformCaller struct {
	AccountID uuid.UUID
	Email     string
	Role      string
	PartnerID *uuid.UUID
	SessionID uuid.UUID
	IP        *string
}

// Operator is nil for an operator, 403 otherwise
func (p *PlatformCaller) Operator() error {
	if p.Role != PlatformOperator {
		return Forbidden("forbidden", "Só para operadores da plataforma.")
	}
	return nil
}

// PlatformAuthenticate is the platform account of the request. Every request reads the
// account and its session again (the platform is used by few people): a blocked account,
// or a session signed out, stops at once, not when its access token expires.
func (a *App) PlatformAuthenticate(c fiber.Ctx) (*PlatformCaller, error) {
	token := bearer(c)
	if token == "" {
		return nil, Unauthorized("unauthorized", "Autenticação necessária.")
	}
	claims, code := a.JWT.ValidatePlatform(token, false)
	if claims == nil {
		return nil, Unauthorized(code, "Token de acesso inválido ou expirado.")
	}
	var status, role string
	var partner *uuid.UUID
	var live bool
	err := a.DB.Global(c.Context(), func(q Querier) error {
		return q.QueryRow(c.Context(), `select a.status, a.role, a.partner_id,
			exists (select 1 from platform_session s where s.family_id = $2 and s.account_id = a.id
				and s.revoked_at is null and s.expires_at > now())
			from platform_account a where a.id = $1`, claims.AccountID, claims.SessionID).Scan(&status, &role, &partner, &live)
	})
	if IsNoRows(err) || err == nil && !live {
		return nil, Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.")
	}
	if err != nil {
		return nil, DBErr(err)
	}
	if status != "active" {
		return nil, Forbidden("account_blocked", "Esta conta está bloqueada.")
	}
	ip := ClientIP(c)
	return &PlatformCaller{AccountID: claims.AccountID, Email: claims.Email, Role: role, PartnerID: partner,
		SessionID: claims.SessionID, IP: &ip}, nil
}

// PlatformAudit records an action of a platform account, in the transaction of the change
func PlatformAudit(tx *Tx, caller *PlatformCaller, action, targetType, targetID string, data any) error {
	if data == nil {
		data = map[string]any{}
	}
	var account *uuid.UUID
	var ip *string
	if caller != nil {
		account, ip = &caller.AccountID, caller.IP
	}
	return tx.X(`insert into public.platform_audit (id, account_id, action, target_type, target_id, data, ip, created_at)
		values ($1, $2, $3, nullif($4, ''), nullif($5, ''), $6, $7, $8)`, NewID(), account, action, targetType, targetID,
		data, ip, tx.Now)
}
