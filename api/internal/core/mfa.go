package core

import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"slices"
	"strings"
	"time"

	"github.com/golang-jwt/jwt/v5"
	"github.com/google/uuid"
)

// The second factor of the users of the companies (02 §5.6): the TOTP of an authenticator app,
// as the platform accounts', with recovery codes for a lost phone. Between the password and the
// code, a challenge token of MFAChallengeTTL ({JWT_AUDIENCE}/mfa) carries the user and the
// company asked; it opens no route but POST /v1/auth/mfa/verify.

const (
	MFAChallengeTTL = 5 * time.Minute
	// RecoveryCodes is how many recovery codes a user gets: each is taken once
	RecoveryCodes = 10
	recoveryChars = "abcdefghjkmnpqrstuvwxyz23456789"
	recoveryLen   = 10
)

// MFAClaims are the claims of a challenge: the user and the company asked at the signin ("" for
// the one chooseCompany picks)
type MFAClaims struct {
	UserID uuid.UUID
	Tenant string
}

func (j *JWT) mfaAudience() string { return j.audience + "/mfa" }

// IssueMFA signs the challenge of the second factor of a user
func (j *JWT) IssueMFA(user uuid.UUID, tenant string, issued time.Time) (string, time.Time, error) {
	if j.private == nil {
		return "", time.Time{}, errors.New("no JWT private key")
	}
	expires := issued.Add(MFAChallengeTTL)
	token := jwt.NewWithClaims(jwt.SigningMethodRS256, jwt.MapClaims{
		"iss": j.issuer, "aud": j.mfaAudience(), "sub": user.String(), "tid": tenant, "jti": NewID().String(),
		"iat": issued.Unix(), "nbf": issued.Unix(), "exp": expires.Unix(),
	})
	text, err := token.SignedString(j.private)
	return text, expires, err
}

// ValidateMFA is the claims of a valid challenge, or the code of why it is not
func (j *JWT) ValidateMFA(text string) (*MFAClaims, string) {
	parsed, err := jwt.Parse(text, func(*jwt.Token) (any, error) { return j.public, nil },
		jwt.WithValidMethods([]string{"RS256"}), jwt.WithIssuer(j.issuer), jwt.WithAudience(j.mfaAudience()),
		jwt.WithLeeway(60*time.Second), jwt.WithExpirationRequired())
	if err != nil {
		if errors.Is(err, jwt.ErrTokenExpired) {
			return nil, "token_expired"
		}
		return nil, "token_invalid"
	}
	claims, _ := parsed.Claims.(jwt.MapClaims)
	sub, _ := claims["sub"].(string)
	tenant, _ := claims["tid"].(string)
	user, err := uuid.Parse(sub)
	if err != nil {
		return nil, "token_invalid"
	}
	return &MFAClaims{UserID: user, Tenant: tenant}, ""
}

// NewRecoveryCodes are RecoveryCodes codes to show once (xxxxx-xxxxx, without the letters and
// digits that look alike) and their hashes to keep
func NewRecoveryCodes() (codes, hashes []string) {
	// Only the bytes below a multiple of the alphabet, so every character is as likely
	limit := byte(256 / len(recoveryChars) * len(recoveryChars))
	one := make([]byte, 1)
	for range RecoveryCodes {
		var b strings.Builder
		for i := 0; i < recoveryLen; {
			if _, err := rand.Read(one); err != nil {
				panic(err)
			}
			if one[0] >= limit {
				continue
			}
			if i == recoveryLen/2 {
				b.WriteByte('-')
			}
			b.WriteByte(recoveryChars[int(one[0])%len(recoveryChars)])
			i++
		}
		code := b.String()
		codes = append(codes, code)
		hashes = append(hashes, RecoveryHash(code))
	}
	return codes, hashes
}

// RecoveryHash is the hash kept of a recovery code: SHA-256 of the code without dashes nor
// spaces, in lower case (a code has 50 bits of chance: no slow hash needed)
func RecoveryHash(code string) string {
	normalized := strings.ToLower(strings.NewReplacer("-", "", " ", "").Replace(strings.TrimSpace(code)))
	sum := sha256.Sum256([]byte("decisao/recovery/" + normalized))
	return hex.EncodeToString(sum[:])
}

// IsRecoveryCode is whether the text has the shape of a recovery code (not of a TOTP code)
func IsRecoveryCode(code string) bool {
	return len(strings.NewReplacer("-", "", " ", "").Replace(strings.TrimSpace(code))) == recoveryLen
}

// TakeRecoveryCode is the hashes without the code's, and whether it was there
func TakeRecoveryCode(hashes []string, code string) ([]string, bool) {
	h := RecoveryHash(code)
	i := slices.Index(hashes, h)
	if i < 0 {
		return hashes, false
	}
	return slices.Delete(slices.Clone(hashes), i, i+1), true
}

// ResetMFA turns the second factor of the user off (an owner or the support, when the user lost
// the phone and the recovery codes) and ends every session of the user; whether it was on
func ResetMFA(tx *Tx, user uuid.UUID) (bool, error) {
	var on bool
	if err := tx.Row("select totp_enabled_at is not null from custom_user where id = $1 for update", user).Scan(&on); err != nil {
		if IsNoRows(err) {
			return false, NotFound()
		}
		return false, DBErr(err)
	}
	if !on {
		return false, nil
	}
	if err := tx.X(`update custom_user set totp_secret = null, totp_enabled_at = null, totp_last_step = 0,
		totp_recovery_codes = '{}', updated_at = $2 where id = $1`, user, tx.Now); err != nil {
		return false, err
	}
	return true, tx.X("update refresh_token set revoked_at = $2 where user_id = $1 and revoked_at is null", user, tx.Now)
}
