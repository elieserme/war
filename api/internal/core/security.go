package core

import (
	"context"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"fmt"
	"os"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
	"unicode"

	"github.com/golang-jwt/jwt/v5"
	"github.com/google/uuid"
	"golang.org/x/crypto/bcrypt"

	"decisao/internal/argon2"
)

// JWT signs and checks the access tokens (02 §5.1): RS256 with the user (sub, upn), the
// company (tid), the membership (mid), the session (sid) and the roles (groups)
type JWT struct {
	issuer, audience string
	public           *rsa.PublicKey
	private          *rsa.PrivateKey
	// The tokens already verified (verified), by their text, until they expire
	verified      sync.Map
	verifiedCount atomic.Int64
}

type verifiedToken struct {
	claims  Claims
	expires time.Time
}

// At most this many verified tokens are kept; past it the cache starts over
const verifiedMax = 20000

// Validate is the claims of a valid token, or the code of why it is not. The signature of
// a token is checked once (RSA is most of the cost of a request): the same text is valid
// until its expiry, so it is answered from the cache until then.
func (j *JWT) Validate(text string) (*Claims, string) {
	now := time.Now()
	if hit, ok := j.verified.Load(text); ok {
		entry := hit.(*verifiedToken)
		if now.Before(entry.expires) {
			claims := entry.claims
			return &claims, ""
		}
		j.verified.Delete(text)
	}
	claims, code, expires := j.verify(text)
	if claims != nil && now.Before(expires) {
		if j.verifiedCount.Add(1) > verifiedMax {
			j.verified.Clear()
			j.verifiedCount.Store(1)
		}
		j.verified.Store(text, &verifiedToken{claims: *claims, expires: expires})
	}
	return claims, code
}

// Claims of a valid token
type Claims struct {
	UserID       uuid.UUID
	Email        string
	CompanyID    string
	MembershipID *uuid.UUID
	SessionID    *uuid.UUID
	// When the token stops being valid (without the leeway)
	ExpiresAt time.Time
}

func NewJWT(s *Settings) (*JWT, error) {
	public, err := os.ReadFile(s.JWTPublicKeyLocation)
	if err != nil {
		return nil, fmt.Errorf("JWT public key %s: %w", s.JWTPublicKeyLocation, err)
	}
	key, err := jwt.ParseRSAPublicKeyFromPEM(public)
	if err != nil {
		return nil, fmt.Errorf("JWT public key: %w", err)
	}
	j := &JWT{issuer: s.JWTIssuer, audience: s.JWTAudience, public: key}
	// A replica may only validate; signing then fails
	if private, err := os.ReadFile(s.JWTPrivateKeyLocation); err == nil {
		if j.private, err = jwt.ParseRSAPrivateKeyFromPEM(private); err != nil {
			return nil, fmt.Errorf("JWT private key: %w", err)
		}
	}
	return j, nil
}

func (j *JWT) Issue(user uuid.UUID, email string, roles []string, company string, membership, session uuid.UUID,
	issued, expires time.Time) (string, error) {
	if j.private == nil {
		return "", errors.New("no JWT private key")
	}
	if roles == nil {
		roles = []string{}
	}
	token := jwt.NewWithClaims(jwt.SigningMethodRS256, jwt.MapClaims{
		"iss": j.issuer, "aud": j.audience, "sub": user.String(), "upn": email, "groups": roles,
		"tid": company, "mid": membership.String(), "sid": session.String(), "jti": NewID().String(),
		"iat": issued.Unix(), "nbf": issued.Unix(), "exp": expires.Unix(),
	})
	return token.SignedString(j.private)
}

// verify answers the claims of a valid token, or the code of the failure (token_expired,
// token_invalid)
func (j *JWT) verify(text string) (*Claims, string, time.Time) {
	parsed, err := jwt.Parse(text, func(*jwt.Token) (any, error) { return j.public, nil },
		jwt.WithValidMethods([]string{"RS256"}), jwt.WithIssuer(j.issuer), jwt.WithAudience(j.audience),
		jwt.WithLeeway(60*time.Second), jwt.WithExpirationRequired())
	if err != nil {
		if errors.Is(err, jwt.ErrTokenExpired) {
			return nil, "token_expired", time.Time{}
		}
		return nil, "token_invalid", time.Time{}
	}
	claims, _ := parsed.Claims.(jwt.MapClaims)
	// Valid until the expiry, with the leeway of the parse
	var expires, at time.Time
	if exp, err := claims.GetExpirationTime(); err == nil && exp != nil {
		at = exp.Time
		expires = exp.Add(60 * time.Second)
	}
	str := func(name string) string { s, _ := claims[name].(string); return s }
	id := func(name string) *uuid.UUID {
		parsed, err := uuid.Parse(str(name))
		if err != nil {
			return nil
		}
		return &parsed
	}
	user := id("sub")
	if user == nil {
		return nil, "token_invalid", time.Time{}
	}
	return &Claims{UserID: *user, Email: str("upn"), CompanyID: str("tid"), MembershipID: id("mid"),
		SessionID: id("sid"), ExpiresAt: at}, "", expires
}

// Argon2id password hashes (02 §5.2) as PHC strings, with the OWASP parameters:
// $argon2id$v=19$m=19456,t=2,p=1$salt$hash. Bcrypt hashes of the first model are still
// accepted, and NeedsRehash tells signin to replace them. Each hash takes 19 MiB, so at most
// PASSWORD_HASH_MAX_CONCURRENT run at once; the others wait their turn.
type Passwords struct {
	permits chan struct{}
	dummy   string
	once    sync.Once
}

const (
	memoryKiB   = 19456
	iterations  = 2
	parallelism = 1
	phcPrefix   = "$argon2id$v=19$m=19456,t=2,p=1$"
)

func NewPasswords(limit int) *Passwords {
	return &Passwords{permits: make(chan struct{}, max(limit, 1))}
}

func (p *Passwords) limited(ctx context.Context, work func()) {
	p.permits <- struct{}{}
	defer func() { <-p.permits }()
	work()
}

// Hash under the limit
func (p *Passwords) Hash(ctx context.Context, password string) string {
	var out string
	p.limited(ctx, func() { out = HashPassword(password) })
	return out
}

// Matches under the limit
func (p *Passwords) Matches(ctx context.Context, password, hash string) bool {
	var out bool
	p.limited(ctx, func() { out = PasswordMatches(password, hash) })
	return out
}

// MatchDummy takes the time of a match when the e-mail does not exist
func (p *Passwords) MatchDummy(ctx context.Context, password string) {
	p.once.Do(func() { p.dummy = HashPassword("dummy-password-0") })
	p.Matches(ctx, password, p.dummy)
}

var b64 = base64.RawStdEncoding

func HashPassword(password string) string {
	salt := make([]byte, 16)
	rand.Read(salt)
	hash := argon2.IDKey([]byte(password), salt, iterations, memoryKiB, parallelism, 32)
	return phcPrefix + b64.EncodeToString(salt) + "$" + b64.EncodeToString(hash)
}

func PasswordMatches(password, hash string) bool {
	if strings.HasPrefix(hash, "$2") {
		return bcrypt.CompareHashAndPassword([]byte(hash), []byte(password)) == nil
	}
	parts := strings.Split(hash, "$")
	if len(parts) != 6 || parts[1] != "argon2id" {
		return false
	}
	var memory, time, threads uint64
	for _, parameter := range strings.Split(parts[3], ",") {
		name, value, ok := strings.Cut(parameter, "=")
		n, err := strconv.ParseUint(value, 10, 32)
		if !ok || err != nil {
			return false
		}
		switch name {
		case "m":
			memory = n
		case "t":
			time = n
		case "p":
			threads = n
		default:
			return false
		}
	}
	salt, err1 := b64.DecodeString(strings.TrimRight(parts[4], "="))
	expected, err2 := b64.DecodeString(strings.TrimRight(parts[5], "="))
	if err1 != nil || err2 != nil || memory == 0 || time == 0 || threads == 0 || threads > 255 {
		return false
	}
	actual := argon2.IDKey([]byte(password), salt, uint32(time), uint32(memory), uint8(threads), uint32(len(expected)))
	return subtle.ConstantTimeCompare(actual, expected) == 1
}

func NeedsRehash(hash string) bool { return !strings.HasPrefix(hash, phcPrefix) }

// PolicyErrors is the password policy (02 §5.2); empty when the password is acceptable
func PolicyErrors(password *string, email string) []string {
	var errs []string
	length := 0
	if password != nil {
		length = Length(*password)
	}
	switch {
	case password == nil || length < 8:
		errs = append(errs, "A senha deve ter ao menos 8 caracteres.")
	case length > 128:
		errs = append(errs, "A senha deve ter no máximo 128 caracteres.")
	}
	if password != nil {
		letter, digit := false, false
		for _, c := range *password {
			letter = letter || unicode.IsLetter(c)
			digit = digit || unicode.IsNumber(c)
		}
		if !letter || !digit {
			errs = append(errs, "A senha deve ter ao menos uma letra e um número.")
		}
		if email != "" && strings.ToLower(strings.TrimSpace(*password)) == strings.ToLower(strings.TrimSpace(email)) {
			errs = append(errs, "A senha não pode ser igual ao e-mail.")
		}
	}
	return errs
}

// OpaqueToken is a refresh, invitation or password reset token: 32 random bytes in base64url
// for the client; only its SHA-256 is stored
func OpaqueToken() string {
	b := make([]byte, 32)
	rand.Read(b)
	return base64.RawURLEncoding.EncodeToString(b)
}

func OpaqueHash(token string) string {
	sum := sha256.Sum256([]byte(token))
	return hex.EncodeToString(sum[:])
}
