package core

import (
	"fmt"
	"net/netip"
	"strings"
	"sync/atomic"

	"github.com/gofiber/fiber/v3"
)

// DefaultTrustedProxies are the peers whose forwarding headers are believed when
// TRUSTED_PROXIES is not set: loopback and the private networks. In production, where only
// Cloudflare connects (Authenticated Origin Pulls), docker-compose.prod.yml trusts every peer
const DefaultTrustedProxies = "127.0.0.0/8,::1/128,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,fc00::/7"

var trustedProxies atomic.Pointer[[]netip.Prefix]

// ParseTrustedProxies reads TRUSTED_PROXIES: networks (CIDR) or addresses separated by
// commas; "none" trusts no peer (the API reached directly)
func ParseTrustedProxies(raw string) ([]netip.Prefix, error) {
	if strings.TrimSpace(strings.ToLower(raw)) == "none" {
		return []netip.Prefix{}, nil
	}
	var list []netip.Prefix
	for _, part := range strings.Split(raw, ",") {
		part = strings.TrimSpace(part)
		if part == "" {
			continue
		}
		if !strings.Contains(part, "/") {
			addr, err := netip.ParseAddr(part)
			if err != nil {
				return nil, fmt.Errorf("TRUSTED_PROXIES: %q is no address or network", part)
			}
			list = append(list, netip.PrefixFrom(addr, addr.BitLen()))
			continue
		}
		prefix, err := netip.ParsePrefix(part)
		if err != nil {
			return nil, fmt.Errorf("TRUSTED_PROXIES: %q is no network (CIDR)", part)
		}
		list = append(list, prefix.Masked())
	}
	return list, nil
}

// TrustProxies sets the peers whose X-Forwarded-* and CF-Connecting-IP are believed (API-19)
func TrustProxies(list []netip.Prefix) { trustedProxies.Store(&list) }

// fromTrustedProxy says whether the connection came from a trusted proxy. An unspecified
// peer (a request served in memory, by fiber's app.Test) counts as one.
func fromTrustedProxy(c fiber.Ctx) bool {
	remote := c.RequestCtx().RemoteIP()
	addr, ok := netip.AddrFromSlice(remote)
	if !ok {
		return false
	}
	addr = addr.Unmap()
	if addr.IsUnspecified() {
		return true
	}
	list := trustedProxies.Load()
	if list == nil {
		defaults, _ := ParseTrustedProxies(DefaultTrustedProxies)
		list = &defaults
	}
	for _, prefix := range *list {
		if prefix.Contains(addr) {
			return true
		}
	}
	return false
}

// ClientIP is the address of whoever made the request, as the sessions, the audit and the
// rate limit see it.
//
// From a trusted proxy (TRUSTED_PROXIES), it is CF-Connecting-IP, which Cloudflare (in front
// of the API in production) sets to the address that connected to it, replacing one the
// client sent; without it (no Cloudflare: dev, another proxy), the first of X-Forwarded-For.
// X-Forwarded-For comes after: Cloudflare keeps the one a client sends and appends to it, so
// its first entry can be forged. From any other peer the headers are ignored and the IP is
// the peer's (API-19).
func ClientIP(c fiber.Ctx) string {
	ip := ""
	if fromTrustedProxy(c) {
		ip = strings.TrimSpace(c.Get("CF-Connecting-IP"))
		if forwarded := c.Get("X-Forwarded-For"); ip == "" && forwarded != "" {
			ip = strings.TrimSpace(strings.Split(forwarded, ",")[0])
		}
	}
	if ip == "" {
		if remote := c.RequestCtx().RemoteIP(); remote != nil && !remote.IsUnspecified() {
			ip = remote.String()
		}
	}
	if len(ip) > 45 {
		ip = ip[:45]
	}
	return ip
}
