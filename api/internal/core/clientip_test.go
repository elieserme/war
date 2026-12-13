package core

import (
	"net/netip"
	"testing"
)

func TestParseTrustedProxies(t *testing.T) {
	list, err := ParseTrustedProxies(DefaultTrustedProxies + ", 203.0.113.9")
	if err != nil {
		t.Fatal(err)
	}
	has := func(ip string) bool {
		for _, p := range list {
			if p.Contains(netip.MustParseAddr(ip)) {
				return true
			}
		}
		return false
	}
	for ip, want := range map[string]bool{"127.0.0.1": true, "172.18.0.5": true, "203.0.113.9": true, "198.51.100.1": false, "::1": true} {
		if has(ip) != want {
			t.Errorf("%s: got %v", ip, !want)
		}
	}
	if none, _ := ParseTrustedProxies("none"); len(none) != 0 {
		t.Error("none trusts someone")
	}
	if _, err := ParseTrustedProxies("10.0.0.0/33"); err == nil {
		t.Error("a bad network was taken")
	}
}
