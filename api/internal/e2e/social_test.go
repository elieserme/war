package e2e_test

import (
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"fmt"
	"math/big"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/golang-jwt/jwt/v5"
)

// The sign in with Google and Apple (02 §5.7): a fake provider signs the ID tokens with its own
// key and serves it as the JWKS of both providers (GOOGLE_JWKS_URL, APPLE_JWKS_URL)

const (
	googleClient = "web.apps.googleusercontent.com"
	appleClient  = "net.decisao.app"
)

type fakeIdP struct {
	key    *rsa.PrivateKey
	server *httptest.Server
}

func newFakeIdP(t *testing.T) *fakeIdP {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	f := &fakeIdP{key: key}
	jwks := fmt.Sprintf(`{"keys":[{"kty":"RSA","alg":"RS256","use":"sig","kid":"k1","n":%q,"e":%q}]}`,
		base64.RawURLEncoding.EncodeToString(key.N.Bytes()),
		base64.RawURLEncoding.EncodeToString(big.NewInt(int64(key.E)).Bytes()))
	f.server = httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, jwks)
	}))
	t.Cleanup(f.server.Close)
	return f
}

// token is an ID token of the provider for the subject and the e-mail, with the claims changed
func (f *fakeIdP) token(t *testing.T, provider, subject, address string, changes ...any) string {
	t.Helper()
	now := time.Now()
	claims := jwt.MapClaims{"iss": "https://accounts.google.com", "aud": googleClient, "sub": subject,
		"email": address, "email_verified": true, "iat": now.Unix(), "exp": now.Add(time.Hour).Unix()}
	if provider == "apple" {
		claims["iss"], claims["aud"], claims["email_verified"] = "https://appleid.apple.com", appleClient, "true"
	}
	for i := 0; i+1 < len(changes); i += 2 {
		name := changes[i].(string)
		if changes[i+1] == nil {
			delete(claims, name)
		} else {
			claims[name] = changes[i+1]
		}
	}
	token := jwt.NewWithClaims(jwt.SigningMethodRS256, claims)
	token.Header["kid"] = "k1"
	signed, err := token.SignedString(f.key)
	if err != nil {
		t.Fatal(err)
	}
	return signed
}

func startSocial(t *testing.T) (*API, *fakeIdP) {
	t.Helper()
	idp := newFakeIdP(t)
	return start(t, "GOOGLE_CLIENT_IDS", "other.apps.googleusercontent.com, "+googleClient, "APPLE_CLIENT_IDS", appleClient,
		"GOOGLE_JWKS_URL", idp.server.URL, "APPLE_JWKS_URL", idp.server.URL), idp
}

func social(provider, token string) M { return M{"provider": provider, "idToken": token} }

// The first sign in with Google links the account by the e-mail Google checked, and tells the
// user; the account linked signs in after that. Tokens that do not check, and e-mails without
// an account, are refused
func TestSignInWithGoogle(t *testing.T) {
	api, idp := startSocial(t)
	owner := api.signup("Loja Google")
	auth := api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-1", owner.Email)), nil).Expect(200)
	eq(t, s(t, auth, "company.id"), owner.CompanyID)
	eq(t, s(t, auth, "user.email"), owner.Email)
	eq(t, mails(t, owner.Email, "social_login_linked"), int64(1))
	session := sessionOf(t, auth, owner.Email)
	status := api.get("/v1/auth/social", session).Expect(200)
	eqJSON(t, at(status, "enabled"), "true")
	eqJSON(t, at(status, "providers"), `["google","apple"]`)
	eq(t, s(t, status, "identities[0].provider"), "google")
	eq(t, s(t, status, "identities[0].email"), owner.Email)
	// Again: the account linked, the e-mail not needed
	api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-1", "", "email", nil)), nil).Expect(200)
	eq(t, mails(t, owner.Email, "social_login_linked"), int64(1))
	// Another Google account with the same e-mail does not take the user over
	api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-2", owner.Email)), nil).
		Problem(401, "social_account_not_found")
	// An e-mail Google did not check, an e-mail without an account
	api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-3", email("nova"))), nil).
		Problem(401, "social_account_not_found")
	other := api.signup("Loja Sem Verificar")
	api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-4", other.Email, "email_verified", false)), nil).
		Problem(401, "social_account_not_found")
	// Tokens that do not check: another audience, another issuer, expired, another key, a nonce
	// that is not the one sent
	for _, token := range []string{
		idp.token(t, "google", "g-1", owner.Email, "aud", "someone-else"),
		idp.token(t, "google", "g-1", owner.Email, "iss", "https://appleid.apple.com"),
		idp.token(t, "google", "g-1", owner.Email, "exp", time.Now().Add(-time.Hour).Unix()),
		idp.token(t, "google", "g-1", owner.Email, "nonce", "abc"),
		newFakeIdP(t).token(t, "google", "g-1", owner.Email),
		"not-a-token",
	} {
		body := social("google", token)
		body["nonce"] = "xyz"
		api.post("/v1/auth/social", body, nil).Problem(401, "invalid_social_token")
	}
	// The nonce sent, as is or as its SHA-256 (Apple's native sign in)
	hash := sha256.Sum256([]byte("xyz"))
	for _, nonce := range []string{"xyz", hex.EncodeToString(hash[:])} {
		body := social("google", idp.token(t, "google", "g-1", owner.Email, "nonce", nonce))
		body["nonce"] = "xyz"
		api.post("/v1/auth/social", body, nil).Expect(200)
	}
	api.post("/v1/auth/social", M{"provider": "facebook", "idToken": "x"}, nil).Invalid("provider")
	api.post("/v1/auth/social", M{"provider": "google"}, nil).Invalid("idToken")
	// With the second factor, the provider answers the challenge, as the password does
	api.withMFA(session)
	challenge := api.post("/v1/auth/social", social("google", idp.token(t, "google", "g-1", owner.Email)), nil).Expect(200)
	eqJSON(t, at(challenge, "mfaRequired"), "true")
	eqJSON(t, at(challenge, "accessToken"), "null")
}

// A provider without client ids is off
func TestSocialSignInNeedsTheProviderConfigured(t *testing.T) {
	api := start(t)
	api.post("/v1/auth/social", social("google", "x"), nil).Problem(503, "social_login_unavailable")
	owner := api.signup("Loja Sem Social")
	eqJSON(t, at(api.get("/v1/auth/social", owner).Expect(200), "providers"), "[]")
}

// An Apple account with the e-mail hidden is linked in Minha conta, then signs in; it is no one
// else's, and unlinked it signs in no more
func TestLinkAnAppleAccount(t *testing.T) {
	api, idp := startSocial(t)
	owner := api.signup("Loja Apple")
	relay := "abc123@privaterelay.appleid.com"
	token := idp.token(t, "apple", "a-1", relay)
	api.post("/v1/auth/social", social("apple", token), nil).Problem(401, "social_account_not_found")
	api.post("/v1/auth/social/link", social("apple", token), nil).Expect(401)
	status := api.post("/v1/auth/social/link", social("apple", token), owner).Expect(200)
	eq(t, s(t, status, "identities[0].provider"), "apple")
	eq(t, s(t, status, "identities[0].email"), relay)
	eq(t, mails(t, owner.Email, "social_login_linked"), int64(1))
	// Linking it again is fine; another Apple account is not, until this one is unlinked
	api.post("/v1/auth/social/link", social("apple", token), owner).Expect(200)
	api.post("/v1/auth/social/link", social("apple", idp.token(t, "apple", "a-2", relay)), owner).
		Problem(409, "social_identity_exists")
	auth := api.post("/v1/auth/social", social("apple", token), nil).Expect(200)
	eq(t, s(t, auth, "user.email"), owner.Email)
	// Not for another user
	other := api.signup("Loja Outra")
	api.post("/v1/auth/social/link", social("apple", token), other).Problem(409, "social_identity_taken")
	// Unlinked
	api.delete("/v1/auth/social/google", owner).Expect(404)
	status = api.delete("/v1/auth/social/apple", owner).Expect(200)
	eqJSON(t, at(status, "identities"), "[]")
	api.post("/v1/auth/social", social("apple", token), nil).Problem(401, "social_account_not_found")
	api.post("/v1/auth/social/link", social("apple", idp.token(t, "apple", "a-2", relay)), owner).Expect(200)
}

// An owner turns the sign in with Google and Apple of a member off (the accounts unlinked, the
// sessions ended, an e-mail, the history of the membership) and on again; the password still
// works
func TestAnOwnerTurnsOffTheSocialLoginOfAMember(t *testing.T) {
	api, idp := startSocial(t)
	owner := api.signup("Loja Social")
	seller := api.member(owner, "seller")
	api.post("/v1/auth/social", social("google", idp.token(t, "google", "s-1", seller.Email)), nil).Expect(200)
	member := api.memberID(owner, seller.Email)
	view := api.get("/v1/users/"+member, owner).Expect(200)
	eqJSON(t, at(view, "user.socialLoginEnabled"), "true")
	eqJSON(t, at(view, "user.socialProviders"), `["google"]`)
	// Not by a seller nor by an admin
	api.post("/v1/users/"+member+"/disable-social-login", nil, seller).Expect(403)
	admin := api.member(owner, "admin")
	api.post("/v1/users/"+member+"/disable-social-login", nil, admin).Expect(403)

	view = api.post("/v1/users/"+member+"/disable-social-login", nil, owner).Expect(200)
	eqJSON(t, at(view, "user.socialLoginEnabled"), "false")
	eqJSON(t, at(view, "user.socialProviders"), "[]")
	eq(t, mails(t, seller.Email, "social_login_disabled"), int64(1))
	api.post("/v1/auth/refresh", M{"refreshToken": seller.Refresh}, nil).Problem(401, "token_invalid")
	if history := api.get("/v1/users/"+member+"/revisions", owner); history.Status != 200 ||
		!strings.Contains(string(history.Body), "socialLoginDisabledAt") {
		t.Fatalf("no socialLoginDisabledAt in %s", history.Body)
	}
	api.post("/v1/users/"+member+"/disable-social-login", nil, owner).Problem(409, "social_login_disabled")
	token := idp.token(t, "google", "s-1", seller.Email)
	api.post("/v1/auth/social", social("google", token), nil).Problem(403, "social_login_disabled")
	again := api.signin(seller.Email, password)
	api.post("/v1/auth/social/link", social("google", token), again).Problem(403, "social_login_disabled")
	eqJSON(t, at(api.get("/v1/auth/social", again).Expect(200), "disabledBy"), `"owner"`)

	view = api.post("/v1/users/"+member+"/enable-social-login", nil, owner).Expect(200)
	eqJSON(t, at(view, "user.socialLoginEnabled"), "true")
	eq(t, mails(t, seller.Email, "social_login_enabled"), int64(1))
	api.post("/v1/users/"+member+"/enable-social-login", nil, owner).Problem(409, "social_login_enabled")
	api.post("/v1/auth/social", social("google", token), nil).Expect(200)

	// On oneself, the owner's own session is kept
	self := api.memberID(owner, owner.Email)
	api.post("/v1/users/"+self+"/disable-social-login", nil, owner).Expect(200)
	api.get("/v1/auth/me", owner).Expect(200)
	api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Expect(200)
}

// The support turns it off at the user's request, with the reason, in the platform's audit; an
// owner cannot turn on what the support turned off, nor for a user of other companies
func TestAnOperatorTurnsOffTheSocialLoginOfAUser(t *testing.T) {
	api, idp := startSocial(t)
	op, _ := api.operator()
	owner := api.signup("Loja Suporte Social")
	seller := api.member(owner, "seller")
	api.post("/v1/auth/social", social("apple", idp.token(t, "apple", "p-1", seller.Email)), nil).Expect(200)
	detail := api.get("/v1/platform/users/"+seller.UserID, op).Expect(200)
	eqJSON(t, at(detail, "socialLoginEnabled"), "true")
	eqJSON(t, at(detail, "socialProviders"), `["apple"]`)
	api.post("/v1/platform/users/"+seller.UserID+"/disable-social-login", M{}, op).Invalid("reason")
	detail = api.post("/v1/platform/users/"+seller.UserID+"/disable-social-login",
		M{"reason": "Pedido do usuário por e-mail; identidade conferida"}, op).Expect(200)
	eqJSON(t, at(detail, "socialLoginEnabled"), "false")
	eqJSON(t, at(detail, "socialLoginDisabledBy"), `"platform"`)
	eqJSON(t, at(detail, "socialProviders"), "[]")
	eqJSON(t, at(detail, "sessions"), "0")
	eq(t, mails(t, seller.Email, "social_login_disabled"), int64(1))
	eq(t, scalar[int64](t, "", "select count(*) from public.platform_audit where action = 'user.social_login_disabled' and target_id = $1",
		seller.UserID), int64(1))
	api.post("/v1/platform/users/"+seller.UserID+"/disable-social-login", M{"reason": "De novo"}, op).
		Problem(409, "social_login_disabled")
	member := api.memberID(owner, seller.Email)
	api.post("/v1/users/"+member+"/enable-social-login", nil, owner).Problem(403, "social_login_disabled_by_platform")
	api.post("/v1/platform/users/"+seller.UserID+"/enable-social-login", M{"reason": "Pedido do usuário"}, op).Expect(200)
	eq(t, mails(t, seller.Email, "social_login_enabled"), int64(1))
	api.post("/v1/auth/social", social("apple", idp.token(t, "apple", "p-1", seller.Email)), nil).Expect(200)

	// A user of two companies: either owner turns it off, only the support on
	second := api.signup("Loja Dois Social")
	tok := api.invite(second, seller.Email, "seller")
	api.post("/v1/auth/invitations/"+tok+"/accept", M{"password": password}, nil).Expect(200)
	api.post("/v1/users/"+member+"/disable-social-login", nil, owner).Expect(200)
	api.post("/v1/users/"+member+"/enable-social-login", nil, owner).Problem(403, "multi_company_user")
}
