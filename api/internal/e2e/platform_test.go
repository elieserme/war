package e2e_test

import (
	"context"
	"net/url"
	"testing"
	"time"

	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/platform"
)

// operatorAccount writes a platform operator straight in the database, as the CLI does
func (a *API) operatorAccount(address string) string {
	a.t.Helper()
	tx, err := core.Begin(context.Background(), a.app, "", uuid.Nil)
	if err != nil {
		a.t.Fatal(err)
	}
	defer tx.Close()
	id, err := platform.CreateAccount(tx, nil, a.app.Passwords, address, "Operadora", password, core.PlatformOperator)
	if err != nil {
		a.t.Fatal(err)
	}
	if err := tx.Commit(); err != nil {
		a.t.Fatal(err)
	}
	return id.String()
}

// code is the TOTP code of the secret at the step
func code(t *testing.T, secret string, step int64) string {
	t.Helper()
	c, err := core.TOTPCode(secret, step)
	if err != nil {
		t.Fatal(err)
	}
	return c
}

// operator is a signed-in operator (its second factor set up) and its TOTP secret
func (a *API) operator() (*Session, string) {
	a.t.Helper()
	address := email("operadora")
	a.operatorAccount(address)
	first := a.post("/v1/platform/auth/signin", M{"email": address, "password": password}, nil).Expect(200)
	eq(a.t, s(a.t, first, "step"), "setup")
	secret := s(a.t, first, "secret")
	step := core.TOTPStep(time.Now())
	auth := a.post("/v1/platform/auth/verify", M{"challenge": s(a.t, first, "challenge"), "code": code(a.t, secret, step)}, nil).Expect(200)
	return &Session{Access: s(a.t, auth, "accessToken"), Refresh: s(a.t, auth, "refreshToken"), UserID: s(a.t, auth, "account.id"),
		Email: address, TOTPStep: step}, secret
}

// An operator signs in with password and the code of the app: the first time it sets the
// app up; a code is taken once; wrong codes lock the account
func TestAnOperatorSignsInWithTOTP(t *testing.T) {
	api := start(t)
	op, secret := api.operator()
	me := api.get("/v1/platform/auth/me", op).Expect(200)
	eq(t, s(t, me, "email"), op.Email)
	eqJSON(t, at(me, "mfaEnabled"), "true")
	// Next time: the step is the code, no new secret
	again := api.post("/v1/platform/auth/signin", M{"email": op.Email, "password": password}, nil).Expect(200)
	eq(t, s(t, again, "step"), "totp")
	eqJSON(t, at(again, "secret"), "null")
	// The code of the step already used is refused; the next step is taken. The steps are
	// those of the sign-in, not of the clock: the test may cross into the next 30 s
	api.post("/v1/platform/auth/verify", M{"challenge": s(t, again, "challenge"), "code": code(t, secret, op.TOTPStep)}, nil).Problem(401, "invalid_code")
	api.post("/v1/platform/auth/verify", M{"challenge": s(t, again, "challenge"), "code": code(t, secret, op.TOTPStep+1)}, nil).Expect(200)
	// Wrong password
	api.post("/v1/platform/auth/signin", M{"email": op.Email, "password": "errada"}, nil).Problem(401, "invalid_credentials")
	api.post("/v1/platform/auth/signin", M{"email": "ninguem@e2e.test", "password": "errada"}, nil).Problem(401, "invalid_credentials")
	// A company token does not open the platform, nor a platform token a company
	owner := api.signup("Loja P")
	api.get("/v1/platform/companies", owner).Problem(401, "token_invalid")
	api.get("/v1/auth/me", op).Problem(401, "token_invalid")
	// Nor does the challenge
	api.get("/v1/platform/auth/me", &Session{Access: s(t, again, "challenge")}).Problem(401, "token_invalid")
	// Refresh rotates; used again it ends the session
	refreshed := api.post("/v1/platform/auth/refresh", M{"refreshToken": op.Refresh}, nil).Expect(200)
	api.post("/v1/platform/auth/refresh", M{"refreshToken": op.Refresh}, nil).Problem(401, "token_invalid")
	api.get("/v1/platform/auth/me", &Session{Access: s(t, refreshed, "accessToken")}).Problem(401, "token_invalid")
	// Five failures in a row lock it (one above)
	challenge := s(t, api.post("/v1/platform/auth/signin", M{"email": op.Email, "password": password}, nil).Expect(200), "challenge")
	for range 3 {
		api.post("/v1/platform/auth/verify", M{"challenge": challenge, "code": "000000"}, nil).Problem(401, "invalid_code")
	}
	api.post("/v1/platform/auth/verify", M{"challenge": challenge, "code": "000001"}, nil).Problem(401, "invalid_code")
	api.post("/v1/platform/auth/signin", M{"email": op.Email, "password": password}, nil).Problem(401, "account_locked")
}

// The operator blocks a company: nobody enters, its sessions end; unblocked it is back
func TestAnOperatorBlocksACompany(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	owner := api.signup("Loja Bloqueada")
	seller := api.member(owner, "seller")
	list := api.get("/v1/platform/companies?q=Bloqueada", op).Expect(200)
	eq(t, s(t, list, "[0].id"), owner.CompanyID)
	eq(t, s(t, list, "[0].owners"), owner.Email)
	detail := api.get("/v1/platform/companies/"+owner.CompanyID, op).Expect(200)
	eq(t, size(t, at(detail, "users")), 2)
	api.post("/v1/platform/companies/"+owner.CompanyID+"/block", M{}, op).Invalid("reason")
	blocked := api.post("/v1/platform/companies/"+owner.CompanyID+"/block", M{"reason": "Fraude"}, op).Expect(200)
	eq(t, s(t, blocked, "status"), "suspended")
	eq(t, s(t, blocked, "blockedReason"), "Fraude")
	api.get("/v1/colors", owner).Problem(403, "membership_inactive")
	api.post("/v1/auth/refresh", M{"refreshToken": seller.Refresh}, nil).Problem(401, "token_invalid")
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Problem(403, "company_blocked")
	eq(t, s(t, api.get("/v1/platform/audit?targetType=company&targetId="+owner.CompanyID, op).Expect(200), "[0].action"),
		"company.blocked")
	api.post("/v1/platform/companies/"+owner.CompanyID+"/unblock", nil, op).Expect(200)
	again := api.signin(owner.Email, password)
	api.get("/v1/auth/me", again).Expect(200)
}

// The operator blocks a user account: it enters no company; unblocked it signs in again
func TestAnOperatorBlocksAUserAccount(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	owner := api.signup("Loja U")
	users := api.get("/v1/platform/users?q="+url.QueryEscape(owner.Email), op).Expect(200)
	eq(t, s(t, users, "[0].id"), owner.UserID)
	api.post("/v1/platform/users/"+owner.UserID+"/block", M{"reason": "Pedido do titular"}, op).Expect(200)
	api.get("/v1/colors", owner).Problem(403, "membership_inactive")
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Problem(403, "account_blocked")
	// A wrong password does not tell the account is blocked
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": "errada123"}, nil).Problem(401, "invalid_credentials")
	eq(t, size(t, api.get("/v1/platform/users?blocked=true&q="+url.QueryEscape(owner.Email), op).Expect(200)), 1)
	api.post("/v1/platform/users/"+owner.UserID+"/unblock", nil, op).Expect(200)
	api.signin(owner.Email, password)
	// Signing out ends its sessions without blocking
	detail := api.post("/v1/platform/users/"+owner.UserID+"/signout", nil, op).Expect(200)
	eqJSON(t, at(detail, "sessions"), "0")
	eqJSON(t, at(detail, "blockedAt"), "null")
}

// Operators make operators; one is blocked (its sessions end) but never the last nor itself
func TestOperatorsManageOperators(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	address := email("segundo")
	api.post("/v1/platform/accounts", M{"email": address, "name": "Segundo", "password": "curta"}, op).Invalid("password")
	second := api.post("/v1/platform/accounts", M{"email": address, "name": "Segundo", "password": password}, op).Expect(201)
	api.post("/v1/platform/accounts", M{"email": address, "name": "Outro", "password": password}, op).Problem(409, "email_already_registered")
	id := s(t, second, "id")
	api.post("/v1/platform/accounts/"+op.UserID+"/block", nil, op).Problem(409, "self")
	api.post("/v1/platform/accounts/"+id+"/block", nil, op).Expect(200)
	api.post("/v1/platform/auth/signin", M{"email": address, "password": password}, nil).Problem(403, "account_blocked")
	api.post("/v1/platform/accounts/"+id+"/unblock", nil, op).Expect(200)
	eq(t, s(t, api.put("/v1/platform/accounts/"+id, M{"name": "Segunda"}, op).Expect(200), "name"), "Segunda")
	reset := api.post("/v1/platform/accounts/"+op.UserID+"/reset-mfa", nil, op).Expect(200)
	eqJSON(t, at(reset, "mfaEnabled"), "false")
	// Its own session ended with the reset
	api.get("/v1/platform/auth/me", op).Problem(401, "token_invalid")
	eq(t, s(t, api.post("/v1/platform/auth/signin", M{"email": op.Email, "password": password}, nil).Expect(200), "step"), "setup")
}

// Behind Cloudflare the audit and the sessions of the operators keep the IP of the client
// (CF-Connecting-IP), not the one of the edge of Cloudflare that connected to the API
func TestTheAuditKeepsTheIPOfTheOperator(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	owner := api.signup("Loja IP")
	api.send("POST", "/v1/platform/companies/"+owner.CompanyID+"/block", M{"reason": "Teste do IP"}, token(op),
		"CF-Connecting-IP", "203.0.113.7", "X-Forwarded-For", "198.51.100.9, 172.69.11.63").Expect(200)
	audit := api.get("/v1/platform/audit?targetType=company&targetId="+owner.CompanyID, op).Expect(200)
	eq(t, s(t, audit, "[0].action"), "company.blocked")
	eq(t, s(t, audit, "[0].ip"), "203.0.113.7")
	// Without Cloudflare, the peer: X-Forwarded-For is not read
	api.send("POST", "/v1/platform/companies/"+owner.CompanyID+"/unblock", M{}, token(op),
		"X-Forwarded-For", "198.51.100.9, 10.0.0.1").Expect(200)
	audit = api.get("/v1/platform/audit?targetType=company&targetId="+owner.CompanyID, op).Expect(200)
	truth(t, s(t, audit, "[0].ip") != "198.51.100.9", "X-Forwarded-For was believed")
}
