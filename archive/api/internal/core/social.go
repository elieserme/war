package core

import (
	"context"
	"crypto/rsa"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"log/slog"
	"math/big"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/golang-jwt/jwt/v5"
	"github.com/google/uuid"
)

// The sign in with Google and with Apple (02 §5.7). The client (the web, the app) signs the
// person in at the provider and sends the ID token it got; the API checks it here: the RS256
// signature by a key of the provider (its JWKS, fetched and kept an hour), the issuer, one of our
// client ids as the audience (GOOGLE_CLIENT_IDS, APPLE_CLIENT_IDS), the expiry and, when the
// client sent one, the nonce. A provider without client ids is off.

// SocialProviders are the providers known, in the order the clients show them
var SocialProviders = []string{"google", "apple"}

// SocialIdentity is the account at the provider that an ID token proves
type SocialIdentity struct {
	Provider string
	Subject  string
	// The e-mail of the token and whether the provider checked it (Apple's may be a relay of
	// privaterelay.appleid.com)
	Email         string
	EmailVerified bool
}

type socialProvider struct {
	issuers  []string
	clients  []string
	jwksURL  string
	mu       sync.Mutex
	keys     map[string]*rsa.PublicKey
	fetched  time.Time
	attempts time.Time
}

// SocialVerifier checks the ID tokens of the providers configured
type SocialVerifier struct {
	providers map[string]*socialProvider
	client    *http.Client
}

// NewSocialVerifier is the verifier of the providers with client ids in the settings
func NewSocialVerifier(s *Settings) *SocialVerifier {
	v := &SocialVerifier{providers: map[string]*socialProvider{}, client: &http.Client{Timeout: 10 * time.Second}}
	if len(s.GoogleClientIDs) > 0 {
		v.providers["google"] = &socialProvider{issuers: []string{"https://accounts.google.com", "accounts.google.com"},
			clients: s.GoogleClientIDs, jwksURL: s.GoogleJWKSURL}
	}
	if len(s.AppleClientIDs) > 0 {
		v.providers["apple"] = &socialProvider{issuers: []string{"https://appleid.apple.com"},
			clients: s.AppleClientIDs, jwksURL: s.AppleJWKSURL}
	}
	return v
}

// Enabled are the providers configured, in the order of SocialProviders
func (v *SocialVerifier) Enabled() []string {
	out := []string{}
	for _, p := range SocialProviders {
		if v.providers[p] != nil {
			out = append(out, p)
		}
	}
	return out
}

// Configured is whether the provider has client ids
func (v *SocialVerifier) Configured(provider string) bool { return v.providers[provider] != nil }

// ErrSocialToken is an ID token that does not check
var ErrSocialToken = errors.New("social token invalid")

// Verify checks the ID token of the provider; the nonce, when given, must be the one in the token
// (as sent, or its SHA-256 in hex, as Apple's native sign in does)
func (v *SocialVerifier) Verify(ctx context.Context, provider, token, nonce string) (*SocialIdentity, error) {
	p := v.providers[provider]
	if p == nil {
		return nil, ErrSocialToken
	}
	claims := jwt.MapClaims{}
	_, err := jwt.ParseWithClaims(token, claims, func(t *jwt.Token) (any, error) {
		kid, _ := t.Header["kid"].(string)
		return v.key(ctx, p, kid)
	}, jwt.WithValidMethods([]string{"RS256"}), jwt.WithLeeway(60*time.Second), jwt.WithExpirationRequired(),
		jwt.WithIssuedAt())
	if err != nil {
		return nil, fmt.Errorf("%w: %v", ErrSocialToken, err)
	}
	issuer, _ := claims["iss"].(string)
	if !slices.Contains(p.issuers, issuer) {
		return nil, fmt.Errorf("%w: issuer %q", ErrSocialToken, issuer)
	}
	audiences, _ := claims.GetAudience()
	if !slices.ContainsFunc(audiences, func(a string) bool { return slices.Contains(p.clients, a) }) {
		return nil, fmt.Errorf("%w: audience %v", ErrSocialToken, audiences)
	}
	if nonce != "" {
		got, _ := claims["nonce"].(string)
		hash := sha256.Sum256([]byte(nonce))
		if got == "" || got != nonce && got != hex.EncodeToString(hash[:]) {
			return nil, fmt.Errorf("%w: nonce", ErrSocialToken)
		}
	}
	subject, _ := claims["sub"].(string)
	if subject == "" || len(subject) > 255 {
		return nil, fmt.Errorf("%w: subject", ErrSocialToken)
	}
	email, _ := claims["email"].(string)
	id := &SocialIdentity{Provider: provider, Subject: subject, Email: NormalizeEmail(email)}
	// Google answers a boolean; Apple a boolean or the text "true"
	switch verified := claims["email_verified"].(type) {
	case bool:
		id.EmailVerified = verified
	case string:
		id.EmailVerified = verified == "true"
	}
	if id.Email == "" || len(id.Email) > 255 {
		id.Email, id.EmailVerified = "", false
	}
	return id, nil
}

// key is the public key kid of the provider: from the keys kept, else from its JWKS again (at
// most once a minute, so tokens with unknown kids do not hammer the provider)
func (v *SocialVerifier) key(ctx context.Context, p *socialProvider, kid string) (*rsa.PublicKey, error) {
	p.mu.Lock()
	defer p.mu.Unlock()
	now := time.Now()
	if k := p.keys[kid]; k != nil && now.Sub(p.fetched) < time.Hour {
		return k, nil
	}
	if now.Sub(p.attempts) >= time.Minute || now.Sub(p.fetched) >= time.Hour {
		p.attempts = now
		if keys, err := v.fetch(ctx, p.jwksURL); err == nil {
			p.keys, p.fetched = keys, now
		} else {
			slog.Warn("Social sign in: the keys of the provider", "url", p.jwksURL, "error", err)
		}
	}
	if k := p.keys[kid]; k != nil {
		return k, nil
	}
	return nil, fmt.Errorf("unknown key %q", kid)
}

func (v *SocialVerifier) fetch(ctx context.Context, url string) (map[string]*rsa.PublicKey, error) {
	ctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return nil, err
	}
	res, err := v.client.Do(req)
	if err != nil {
		return nil, err
	}
	defer res.Body.Close()
	if res.StatusCode != http.StatusOK {
		return nil, fmt.Errorf("status %d", res.StatusCode)
	}
	var set struct {
		Keys []struct {
			Kty, Kid, N, E string
		} `json:"keys"`
	}
	if err := json.NewDecoder(res.Body).Decode(&set); err != nil {
		return nil, err
	}
	keys := map[string]*rsa.PublicKey{}
	for _, k := range set.Keys {
		if k.Kty != "RSA" {
			continue
		}
		n, err1 := base64.RawURLEncoding.DecodeString(strings.TrimRight(k.N, "="))
		e, err2 := base64.RawURLEncoding.DecodeString(strings.TrimRight(k.E, "="))
		if err1 != nil || err2 != nil || len(e) > 4 {
			continue
		}
		keys[k.Kid] = &rsa.PublicKey{N: new(big.Int).SetBytes(n), E: int(new(big.Int).SetBytes(e).Int64())}
	}
	return keys, nil
}

// DisableSocialLogin turns the sign in with the providers off for the user, by an owner of a
// company of the user ("owner") or the support ("platform"): the accounts linked are unlinked
// and the sessions end, but the one kept. False when it was off already.
func DisableSocialLogin(tx *Tx, user uuid.UUID, by string, kept *uuid.UUID) (bool, error) {
	var off bool
	if err := tx.Row("select social_login_disabled_at is not null from custom_user where id = $1 for update", user).Scan(&off); err != nil {
		if IsNoRows(err) {
			return false, NotFound()
		}
		return false, DBErr(err)
	}
	if off {
		return false, nil
	}
	if err := tx.X(`update custom_user set social_login_disabled_at = $2, social_login_disabled_by = $3, updated_at = $2
		where id = $1`, user, tx.Now, by); err != nil {
		return false, err
	}
	if err := tx.X("delete from user_identity where user_id = $1", user); err != nil {
		return false, err
	}
	return true, tx.X(`update refresh_token set revoked_at = $2 where user_id = $1 and revoked_at is null
		and ($3::uuid is null or family_id <> $3)`, user, tx.Now, kept)
}

// EnableSocialLogin turns it on again: 409 social_login_enabled when it is on; an owner
// (byPlatform false) cannot turn on what the support turned off (403
// social_login_disabled_by_platform)
func EnableSocialLogin(tx *Tx, user uuid.UUID, byPlatform bool) error {
	var by *string
	var off bool
	if err := tx.Row("select social_login_disabled_at is not null, social_login_disabled_by from custom_user where id = $1 for update",
		user).Scan(&off, &by); err != nil {
		if IsNoRows(err) {
			return NotFound()
		}
		return DBErr(err)
	}
	if !off {
		return Conflict("social_login_enabled", "O login com Google e Apple já está ativo para este usuário.")
	}
	if !byPlatform && by != nil && *by == "platform" {
		return Forbidden("social_login_disabled_by_platform",
			"O login com Google e Apple deste usuário foi desativado pelo suporte; só o suporte pode reativá-lo.")
	}
	return tx.X(`update custom_user set social_login_disabled_at = null, social_login_disabled_by = null, updated_at = $2
		where id = $1`, user, tx.Now)
}
