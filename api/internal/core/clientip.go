package core

import (
	"net/netip"
	"strings"

	"github.com/gofiber/fiber/v3"
)

// ClientIP is the address of whoever made the request, as the sessions and the audit keep it:
// CF-Connecting-IP, which Cloudflare (in front of the API in production) sets to the address
// that connected to it, replacing one the client sent; without it (dev, the tests), the peer
// of the connection. Only Cloudflare reaches the API in production (Authenticated Origin Pulls,
// 02 §18.4), and the IP is informative only: nothing is decided by it.
func ClientIP(c fiber.Ctx) string {
	if addr, err := netip.ParseAddr(strings.TrimSpace(c.Get("CF-Connecting-IP"))); err == nil {
		return addr.Unmap().String()
	}
	if remote := c.RequestCtx().RemoteIP(); remote != nil && !remote.IsUnspecified() {
		return remote.String()
	}
	return ""
}
