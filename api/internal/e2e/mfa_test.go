package e2e_test

import (
	"strings"
	"testing"
	"time"

	"decisao/internal/core"
)

// A code of the app now, for the user: the step last taken is cleared first, so a test that
// runs within one 30 s step can take a code more than once
func (a *API) appCode(userID, secret string) string {
	a.t.Helper()
	exec(a.t, "", "update public.custom_user set totp_last_step = 0 where id = $1", userID)
	return code(a.t, secret, core.TOTPStep(time.Now()))
}

// withMFA turns the second factor of the session's user on; its secret and recovery codes
func (a *API) withMFA(session *Session) (string, []string) {
	a.t.Helper()
	secret := s(a.t, a.post("/v1/auth/mfa/setup", nil, session).Expect(200), "secret")
	enabled := a.post("/v1/auth/mfa/enable", M{"code": a.appCode(session.UserID, secret)}, session).Expect(200)
	var codes []string
	for _, c := range at(enabled, "recoveryCodes").([]any) {
		codes = append(codes, c.(string))
	}
	return secret, codes
}

// The user turns the second factor on with a code of the app; the password then asks for a
// code, of the app or a recovery code (each taken once); off with a code
func TestAUserTurnsOnTheSecondFactor(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja MFA")
	other := api.signin(owner.Email, password)
	status := api.get("/v1/auth/mfa", owner).Expect(200)
	eqJSON(t, at(status, "enabled"), "false")
	// Enable needs the setup first, and a right code
	api.post("/v1/auth/mfa/enable", M{"code": "123456"}, owner).Problem(409, "mfa_setup_required")
	setup := api.post("/v1/auth/mfa/setup", nil, owner).Expect(200)
	secret := s(t, setup, "secret")
	if !strings.HasPrefix(s(t, setup, "otpauthUrl"), "otpauth://totp/") {
		t.Fatal(s(t, setup, "otpauthUrl"))
	}
	api.post("/v1/auth/mfa/enable", M{"code": "000000"}, owner).Invalid("code")
	enabled := api.post("/v1/auth/mfa/enable", M{"code": api.appCode(owner.UserID, secret)}, owner).Expect(200)
	codes := at(enabled, "recoveryCodes").([]any)
	eq(t, len(codes), 10)
	eq(t, mails(t, owner.Email, "mfa_enabled"), int64(1))
	eqJSON(t, at(api.get("/v1/auth/me", owner).Expect(200), "user.mfaEnabled"), "true")
	// The other sessions end
	api.post("/v1/auth/refresh", M{"refreshToken": other.Refresh}, nil).Problem(401, "token_invalid")
	api.post("/v1/auth/mfa/setup", nil, owner).Problem(409, "mfa_enabled")

	// The password answers a challenge, which opens nothing but verify
	challenge := api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Expect(200)
	eqJSON(t, at(challenge, "mfaRequired"), "true")
	eqJSON(t, at(challenge, "accessToken"), "null")
	ch := s(t, challenge, "challenge")
	api.get("/v1/auth/me", &Session{Access: ch}).Problem(401, "token_invalid")
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": "000000"}, nil).Problem(401, "invalid_code")
	auth := api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": api.appCode(owner.UserID, secret)}, nil).Expect(200)
	eq(t, s(t, auth, "company.id"), owner.CompanyID)
	// The same step is not taken twice
	c := code(t, secret, core.TOTPStep(time.Now()))
	exec(t, "", "update public.custom_user set totp_last_step = 0 where id = $1", owner.UserID)
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": c}, nil).Expect(200)
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": c}, nil).Problem(401, "invalid_code")

	// A recovery code, in upper case and without the dash too, once
	recovery := strings.ToUpper(strings.ReplaceAll(codes[0].(string), "-", ""))
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": recovery}, nil).Expect(200)
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": recovery}, nil).Problem(401, "invalid_code")
	eq(t, mails(t, owner.Email, "mfa_recovery_used"), int64(1))
	eqJSON(t, at(api.get("/v1/auth/mfa", owner).Expect(200), "recoveryCodesLeft"), "9")

	// New recovery codes: the old ones stop working
	fresh := api.post("/v1/auth/mfa/recovery-codes", M{"code": api.appCode(owner.UserID, secret)}, owner).Expect(200)
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": codes[1]}, nil).Problem(401, "invalid_code")
	// A recovery code does not make new ones
	api.post("/v1/auth/mfa/recovery-codes", M{"code": s(t, fresh, "recoveryCodes[0]")}, owner).Invalid("code")

	// Off with a recovery code; the password alone signs in again, and the challenge is void
	api.post("/v1/auth/mfa/disable", M{"code": s(t, fresh, "recoveryCodes[1]")}, owner).Expect(204)
	eq(t, mails(t, owner.Email, "mfa_disabled"), int64(1))
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": api.appCode(owner.UserID, secret)}, nil).Problem(401, "token_invalid")
	api.post("/v1/auth/mfa/disable", M{"code": "123456"}, owner).Problem(409, "mfa_disabled")
	api.signin(owner.Email, password)
}

// Wrong codes count as wrong passwords: five in a row lock the account
func TestWrongCodesLockTheAccount(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja Trava")
	api.withMFA(owner)
	ch := s(t, api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Expect(200), "challenge")
	for range 4 {
		api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": "000000"}, nil).Problem(401, "invalid_code")
	}
	// The right password does not clear the count
	ch = s(t, api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Expect(200), "challenge")
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": "000000"}, nil).Problem(401, "invalid_code")
	api.post("/v1/auth/signin", M{"email": owner.Email, "password": password}, nil).Problem(401, "account_locked")
	api.post("/v1/auth/mfa/verify", M{"challenge": ch, "code": "000000"}, nil).Problem(401, "account_locked")
}

// An invited user who already has an account and the second factor accepts with the password
// and then the code
func TestAnInvitationAcceptedWithThePasswordAsksForTheCode(t *testing.T) {
	api := start(t)
	first := api.signup("Loja Um")
	secret, _ := api.withMFA(first)
	second := api.signup("Loja Dois")
	tok := api.invite(second, first.Email, "seller")
	reply := api.post("/v1/auth/invitations/"+tok+"/accept", M{"password": password}, nil).Expect(200)
	eqJSON(t, at(reply, "mfaRequired"), "true")
	auth := api.post("/v1/auth/mfa/verify", M{"challenge": s(t, reply, "challenge"),
		"code": api.appCode(first.UserID, secret)}, nil).Expect(200)
	eq(t, s(t, auth, "company.id"), second.CompanyID)
}

// In an emergency (the phone and the codes lost) an owner of a company of the user turns the
// second factor off: the user's sessions end, they get an e-mail, the membership's history keeps it
func TestAnOwnerTurnsOffTheSecondFactorOfAMember(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja Emergência")
	seller := api.member(owner, "seller")
	api.withMFA(seller)
	member := api.memberID(owner, seller.Email)
	eqJSON(t, at(api.get("/v1/users/"+member, owner).Expect(200), "user.mfaEnabled"), "true")
	// Not by a seller, not on oneself
	api.post("/v1/users/"+api.memberID(owner, owner.Email)+"/reset-mfa", nil, seller).Expect(403)
	api.withMFA(owner)
	api.post("/v1/users/"+api.memberID(owner, owner.Email)+"/reset-mfa", nil, owner).Problem(409, "self")
	// An admin who is not an owner cannot
	admin := api.member(owner, "admin")
	api.post("/v1/users/"+member+"/reset-mfa", nil, admin).Expect(403)

	reset := api.post("/v1/users/"+member+"/reset-mfa", nil, owner).Expect(200)
	eqJSON(t, at(reset, "user.mfaEnabled"), "false")
	eq(t, mails(t, seller.Email, "mfa_disabled"), int64(1))
	if history := api.get("/v1/users/"+member+"/revisions", owner); history.Status != 200 || !strings.Contains(string(history.Body), "mfaResetAt") {
		t.Fatalf("no mfaResetAt in %s", history.Body)
	}
	api.post("/v1/users/"+member+"/reset-mfa", nil, owner).Problem(409, "mfa_disabled")
	// The password alone signs in now
	api.signin(seller.Email, password)
}

// The support turns it off too, with the reason, in the platform's audit
func TestAnOperatorTurnsOffTheSecondFactorOfAUser(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	owner := api.signup("Loja Suporte MFA")
	api.withMFA(owner)
	eqJSON(t, at(api.get("/v1/platform/users/"+owner.UserID, op).Expect(200), "mfaEnabled"), "true")
	api.post("/v1/platform/users/"+owner.UserID+"/reset-mfa", M{}, op).Invalid("reason")
	detail := api.post("/v1/platform/users/"+owner.UserID+"/reset-mfa", M{"reason": "Perdeu o celular; identidade conferida"}, op).Expect(200)
	eqJSON(t, at(detail, "mfaEnabled"), "false")
	eqJSON(t, at(detail, "sessions"), "0")
	eq(t, mails(t, owner.Email, "mfa_disabled"), int64(1))
	eq(t, scalar[int64](t, "", "select count(*) from public.platform_audit where action = 'user.mfa_reset' and target_id = $1",
		owner.UserID), int64(1))
	api.post("/v1/platform/users/"+owner.UserID+"/reset-mfa", M{"reason": "De novo"}, op).Problem(409, "mfa_disabled")
	api.post("/v1/platform/users/"+owner.UserID+"/reset-mfa", M{"reason": "x"}, owner).Problem(401, "token_invalid")
}
