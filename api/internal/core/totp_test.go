package core

import (
	"testing"
	"time"
)

// The vectors of RFC 6238 (SHA1, the secret "12345678901234567890"), as 6 digits
func TestTOTPCodesAreThoseOfTheRFC(t *testing.T) {
	secret := totpEncoding.EncodeToString([]byte("12345678901234567890"))
	for at, want := range map[int64]string{59: "287082", 1111111109: "081804", 1111111111: "050471",
		1234567890: "005924", 2000000000: "279037"} {
		code, err := TOTPCode(secret, TOTPStep(time.Unix(at, 0)))
		if err != nil || code != want {
			t.Fatalf("at %d: %s %v, want %s", at, code, err, want)
		}
	}
}

func TestATOTPCodeIsTakenOnceAroundNow(t *testing.T) {
	secret := NewTOTPSecret()
	now := time.Unix(1_800_000_000, 0)
	step := TOTPStep(now)
	code := func(s int64) string { c, _ := TOTPCode(secret, s); return c }
	if got, ok := CheckTOTP(secret, code(step-1), now, 0); !ok || got != step-1 {
		t.Fatal("the previous step")
	}
	if _, ok := CheckTOTP(secret, code(step), now, step); ok {
		t.Fatal("a step already used")
	}
	if _, ok := CheckTOTP(secret, code(step-2), now, 0); ok {
		t.Fatal("two steps ago")
	}
	if _, ok := CheckTOTP(secret, "12345", now, 0); ok {
		t.Fatal("five digits")
	}
}

func TestASealedSecretOpens(t *testing.T) {
	sealer, err := NewSealer(&Settings{PlatformTOTPKey: "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY="})
	if err != nil {
		t.Fatal(err)
	}
	sealed, err := sealer.Seal("JBSWY3DPEHPK3PXP")
	if err != nil {
		t.Fatal(err)
	}
	if opened, err := sealer.Open(sealed); err != nil || opened != "JBSWY3DPEHPK3PXP" {
		t.Fatal(opened, err)
	}
	if _, err := NewSealer(&Settings{PlatformTOTPKey: "short"}); err == nil {
		t.Fatal("a short key")
	}
}
