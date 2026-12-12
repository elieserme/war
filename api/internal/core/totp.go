package core

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"encoding/base32"
	"encoding/base64"
	"encoding/binary"
	"errors"
	"fmt"
	"log/slog"
	"net/url"
	"os"
	"strings"
	"time"
)

// TOTP (RFC 6238) of the platform accounts (10 §3.1): HMAC-SHA1, 6 digits, steps of 30 s, as
// every authenticator app reads an otpauth:// URL. A code is accepted one step before and
// after now (the clock of a phone drifts), and never twice: the step of the last code used
// is kept, and a code of that step or before is refused.

const (
	totpPeriod = 30
	totpDigits = 6
)

var totpEncoding = base32.StdEncoding.WithPadding(base32.NoPadding)

// NewTOTPSecret is a random secret of 160 bits, in base32 as the apps take it
func NewTOTPSecret() string {
	raw := make([]byte, 20)
	if _, err := rand.Read(raw); err != nil {
		panic(err)
	}
	return totpEncoding.EncodeToString(raw)
}

// TOTPURL is the otpauth:// URL of the secret, for the QR code of the setup
func TOTPURL(issuer, account, secret string) string {
	label := url.PathEscape(issuer + ":" + account)
	query := url.Values{"secret": {secret}, "issuer": {issuer}, "algorithm": {"SHA1"},
		"digits": {fmt.Sprint(totpDigits)}, "period": {fmt.Sprint(totpPeriod)}}
	return "otpauth://totp/" + label + "?" + query.Encode()
}

// TOTPCode is the code of the secret at the step (time / 30 s)
func TOTPCode(secret string, step int64) (string, error) {
	key, err := totpEncoding.DecodeString(strings.ToUpper(strings.TrimSpace(secret)))
	if err != nil {
		return "", err
	}
	var counter [8]byte
	binary.BigEndian.PutUint64(counter[:], uint64(step))
	mac := hmac.New(sha1.New, key)
	mac.Write(counter[:])
	sum := mac.Sum(nil)
	offset := sum[len(sum)-1] & 0x0f
	value := binary.BigEndian.Uint32(sum[offset:offset+4]) & 0x7fffffff
	return fmt.Sprintf("%0*d", totpDigits, value%1_000_000), nil
}

// TOTPStep is the step of an instant
func TOTPStep(at time.Time) int64 { return at.Unix() / totpPeriod }

// CheckTOTP is the step of the code when it is valid at now (one step around it) and after
// last, the step of the last code used; 0 and false otherwise
func CheckTOTP(secret, code string, now time.Time, last int64) (int64, bool) {
	code = strings.TrimSpace(code)
	if len(code) != totpDigits {
		return 0, false
	}
	current := TOTPStep(now)
	for _, step := range []int64{current, current - 1, current + 1} {
		if step <= last {
			continue
		}
		expected, err := TOTPCode(secret, step)
		if err != nil {
			return 0, false
		}
		if hmac.Equal([]byte(expected), []byte(code)) {
			return step, true
		}
	}
	return 0, false
}

// Sealer keeps the TOTP secrets encrypted in the database (AES-256-GCM): a copy of the
// database alone does not give the second factor
type Sealer struct {
	aead cipher.AEAD
	// The key derived from the JWT private key, of before PLATFORM_TOTP_KEY was set: Open
	// still reads what it sealed, so setting the key locks nobody out (API-25)
	legacy cipher.AEAD
}

// NewSealer takes PLATFORM_TOTP_KEY (32 bytes in base64), or derives the key from the JWT
// private key when it is empty, with a warning: a leak of the JWT key would then also open
// the second factors (API-25). With the key set, what the derived key sealed still opens.
func NewSealer(s *Settings) (*Sealer, error) {
	var derived cipher.AEAD
	if private, err := os.ReadFile(s.JWTPrivateKeyLocation); err == nil {
		sum := sha256.Sum256(append([]byte("decisao/platform-totp/"), private...))
		if derived, err = newAEAD(sum[:]); err != nil {
			return nil, err
		}
	}
	if s.PlatformTOTPKey == "" {
		if derived != nil {
			slog.Warn("PLATFORM_TOTP_KEY is not set: the secrets of the second factor are sealed with a key derived from the JWT private key; set an independent one (openssl rand -base64 32)")
		}
		// Without the JWT key, a replica that only validates tokens does not sign in either
		return &Sealer{aead: derived}, nil
	}
	decoded, err := base64.StdEncoding.DecodeString(s.PlatformTOTPKey)
	if err != nil || len(decoded) != 32 {
		return nil, errors.New("PLATFORM_TOTP_KEY must be 32 bytes in base64 (openssl rand -base64 32)")
	}
	aead, err := newAEAD(decoded)
	if err != nil {
		return nil, err
	}
	return &Sealer{aead: aead, legacy: derived}, nil
}

func newAEAD(key []byte) (cipher.AEAD, error) {
	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCM(block)
}

var errNoSealer = errors.New("no key for the TOTP secrets")

// Seal is the secret encrypted, in base64 (nonce and ciphertext)
func (s *Sealer) Seal(secret string) (string, error) {
	if s.aead == nil {
		return "", errNoSealer
	}
	nonce := make([]byte, s.aead.NonceSize())
	if _, err := rand.Read(nonce); err != nil {
		return "", err
	}
	return base64.StdEncoding.EncodeToString(s.aead.Seal(nonce, nonce, []byte(secret), nil)), nil
}

// Open is the secret of Seal
func (s *Sealer) Open(sealed string) (string, error) {
	if s.aead == nil {
		return "", errNoSealer
	}
	raw, err := base64.StdEncoding.DecodeString(sealed)
	if err != nil || len(raw) < s.aead.NonceSize() {
		return "", errors.New("sealed secret: bad text")
	}
	plain, err := s.aead.Open(nil, raw[:s.aead.NonceSize()], raw[s.aead.NonceSize():], nil)
	if err != nil && s.legacy != nil {
		plain, err = s.legacy.Open(nil, raw[:s.legacy.NonceSize()], raw[s.legacy.NonceSize():], nil)
	}
	if err != nil {
		return "", err
	}
	return string(plain), nil
}
