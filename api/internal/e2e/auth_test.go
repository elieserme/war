package e2e_test

// Signup, signin, tokens, sessions and passwords (02 §5, 04 §3)

import (
	"strings"
	"testing"
)

func TestSignupCreatesTheCompanyWithItsOwner(t *testing.T) {
	api := start(t)
	address, id := email("dona"), cnpj()
	body := api.post("/v1/auth/signup", signupBody(address, id, "Loja A"), nil).Expect(201)
	_, ok := at(body, "accessToken").(string)
	truth(t, ok, "accessToken")
	_, ok = at(body, "refreshToken").(string)
	truth(t, ok, "refreshToken")
	eqJSON(t, at(body, "roles"), `["owner"]`)
	eqJSON(t, at(body, "permissions"), `["*"]`)
	eq(t, s(t, body, "company.id"), id)
	eq(t, s(t, body, "company.cnpj"), id)
	truth(t, at(body, "company.logoUrl") == nil, "logoUrl")
	eq(t, s(t, body, "user.email"), address)
	truth(t, at(body, "user.avatarUrl") == nil, "avatarUrl")
	eq(t, s(t, body, "companies[0].tenantId"), id)
	api.mailedToken(address, "welcome")
}

// CNPJs of digits only keep working next to the alphanumeric ones
func TestSignupTakesANumericCNPJ(t *testing.T) {
	api := start(t)
	id := numericCNPJ()
	body := api.post("/v1/auth/signup", signupBody(email("dona"), id, "Loja Numérica"), nil).Expect(201)
	eq(t, s(t, body, "company.id"), id)
}

func TestSignupRefusesInvalidDataAndExistingCompanyOrEmail(t *testing.T) {
	api := start(t)
	body := api.post("/v1/auth/signup", M{
		"user":    M{"name": "X", "email": "bad", "password": "short", "acceptTerms": false},
		"company": M{"cnpj": "11111111111111", "legalName": "X", "tradeName": "X"},
	}, nil).Problem(422, "validation_error")
	_, ok := at(body, "errors").(map[string]any)["user.email"].([]any)
	truth(t, ok, jsonOf(body))
	owner := api.signup("Loja A")
	api.post("/v1/auth/signup", signupBody(email("outra"), owner.CompanyID, "Outra"), nil).
		Problem(409, "company_already_registered")
	api.post("/v1/auth/signup", signupBody(owner.Email, cnpj(), "Outra"), nil).
		Problem(409, "email_already_registered")
}

func TestSigninChecksTheCredentials(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": "Errada123"}, nil).Problem(401, "invalid_credentials")
	api.post("/v1/auth/signin", M{"email": email("ninguem"), "password": password}, nil).Problem(401, "invalid_credentials")
	// The e-mail is compared in lower case
	session := api.signin(strings.ToUpper(owner.Email), password)
	me := api.get("/v1/auth/me", session).Expect(200)
	eq(t, s(t, me, "user.email"), owner.Email)
	eq(t, s(t, me, "company.tradeName"), "Loja A")
	eqJSON(t, at(me, "roles"), `["owner"]`)
}

func TestProtectedRoutesNeedAValidToken(t *testing.T) {
	api := start(t)
	api.get("/v1/colors", nil).Problem(401, "unauthorized")
	api.send("GET", "/v1/colors", nil, "not.a.jwt").Problem(401, "token_invalid")
}

func TestRefreshRotatesAndReuseEndsTheSession(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	rotated := s(t, api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Expect(200), "refreshToken")
	truth(t, rotated != owner.Refresh, "the token rotates")
	// Presenting the old token again revokes the whole family, the newest token too
	api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Problem(401, "token_invalid")
	api.post("/v1/auth/refresh", M{"refreshToken": rotated}, nil).Problem(401, "token_invalid")
}

func TestSignoutRevokesTheRefreshToken(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.post("/v1/auth/signout", M{"refreshToken": owner.Refresh}, owner).Expect(204)
	api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Problem(401, "token_invalid")
}

func TestSessionsCanBeListedAndEnded(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	other := api.signin(owner.Email, password)
	sessions := api.get("/v1/auth/sessions", owner).Expect(200)
	find(t, sessions, "current", "true")
	family := s(t, find(t, sessions, "current", "false"), "familyId")
	api.delete("/v1/auth/sessions/"+family, owner).Expect(204)
	api.post("/v1/auth/refresh", M{"refreshToken": other.Refresh}, nil).Expect(401)
	api.delete("/v1/auth/sessions/"+uuidV7(), owner).Problem(404, "not_found")
}

// Behind Cloudflare the IP of a session is CF-Connecting-IP, never the X-Forwarded-For, which a
// client can forge
func TestTheSessionKeepsTheIPOfCloudflare(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	signin := func(headers ...string) *Session {
		auth := api.send("POST", "/v1/auth/signin", M{"email": owner.Email, "password": password}, "", headers...).Expect(200)
		return sessionOf(t, auth, owner.Email)
	}
	cloudflare := signin("CF-Connecting-IP", "203.0.113.7", "X-Forwarded-For", "198.51.100.9, 203.0.113.7")
	sessions := api.get("/v1/auth/sessions", cloudflare).Expect(200)
	truth(t, s(t, find(t, sessions, "current", "true"), "ip") == "203.0.113.7", "the IP of CF-Connecting-IP", sessions)
	forged := signin("X-Forwarded-For", "198.51.100.9, 10.0.0.1", "CF-Connecting-IP", "not an IP")
	sessions = api.get("/v1/auth/sessions", forged).Expect(200)
	truth(t, s(t, find(t, sessions, "current", "true"), "ip") != "198.51.100.9", "X-Forwarded-For was believed", sessions)
}

func TestChangePasswordEndsTheOtherSessions(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	other := api.signin(owner.Email, password)
	api.post("/v1/auth/change-password", M{"currentPassword": "Errada123", "newPassword": "Nova@Senha2026"}, owner).
		Invalid("currentPassword")
	api.post("/v1/auth/change-password", M{"currentPassword": password, "newPassword": "Nova@Senha2026"}, owner).Expect(204)
	api.post("/v1/auth/refresh", M{"refreshToken": other.Refresh}, nil).Expect(401)
	api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Expect(200)
	api.signin(owner.Email, "Nova@Senha2026")
}

func TestRecoverAndResetThePassword(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.post("/v1/auth/recover-password", M{"email": email("ninguem")}, nil).Expect(202)
	api.post("/v1/auth/recover-password", M{"email": owner.Email}, nil).Expect(202)
	tok := api.mailedToken(owner.Email, "reset_password")
	// Asked again right away: the same answer, and no second e-mail to that account
	api.post("/v1/auth/recover-password", M{"email": owner.Email}, nil).Expect(202)
	eq(t, scalar[int64](t, "", `select count(*) from public.email_outbox where to_email = $1 and template = 'reset_password'`,
		strings.ToLower(owner.Email)), int64(1))
	api.post("/v1/auth/reset-password", M{"token": tok, "newPassword": "123"}, nil).Invalid("newPassword")
	api.post("/v1/auth/reset-password", M{"token": tok, "newPassword": "Outra@Senha2026"}, nil).Expect(204)
	// Single use
	api.post("/v1/auth/reset-password", M{"token": tok, "newPassword": "Outra@Senha2026"}, nil).Invalid("token")
	// A reset ends every session
	api.post("/v1/auth/refresh", M{"refreshToken": owner.Refresh}, nil).Expect(401)
	api.signin(owner.Email, "Outra@Senha2026")
}

func TestFiveWrongPasswordsLockTheAccount(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	for range 5 {
		api.post("/v1/auth/signin", M{"email": owner.Email, "password": "Errada123"}, nil).Problem(401, "invalid_credentials")
	}
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Problem(401, "account_locked")
}

func TestMeCanBeUpdated(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.put("/v1/auth/me", M{"name": "Maria Souza", "phone": "11988887777", "locale": "pt-BR"}, owner).Expect(200)
	me := api.get("/v1/auth/me", owner).Expect(200)
	eq(t, s(t, me, "user.name"), "Maria Souza")
	eq(t, s(t, me, "user.phone"), "11988887777")
	eqJSON(t, at(me, "permissions"), `["*"]`)
	api.put("/v1/auth/me", M{"name": " "}, owner).Invalid("name")
}

func TestTheAvatarAndTheLogoAreImages(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	me := api.send("PUT", "/v1/auth/me/avatar", fileForm(pngImage(), "a.png", "image/png"), owner.Access).Expect(200)
	truth(t, strings.HasPrefix(s(t, me, "user.avatarUrl"), "memory://users/"), jsonOf(me))
	_, ok := at(me, "user.avatarThumbUrl").(string)
	truth(t, ok, "avatarThumbUrl")
	api.send("PUT", "/v1/auth/me/avatar", fileForm([]byte("texto"), "a.txt", "text/plain"), owner.Access).
		Problem(415, "unsupported_media_type")
	api.delete("/v1/auth/me/avatar", owner).Expect(204)
	truth(t, at(api.get("/v1/auth/me", owner).Expect(200), "user.avatarUrl") == nil, "no avatar")
	company := api.send("PUT", "/v1/companies/current/logo", fileForm(pngImage(), "l.png", "image/png"), owner.Access).Expect(200)
	truth(t, strings.Contains(s(t, company, "logoUrl"), owner.CompanyID+"/company/logo"), jsonOf(company))
	seller := api.member(owner, "seller")
	api.send("PUT", "/v1/companies/current/logo", fileForm(pngImage(), "l.png", "image/png"), seller.Access).
		Problem(403, "forbidden")
	api.delete("/v1/companies/current/logo", owner).Expect(204)
}
