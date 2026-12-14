package core

import (
	"log/slog"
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

// SecurityEvent leaves in the log (warn, so with LOG_LEVEL=info too) what an attack on an
// account looks like: an account locked by wrong passwords, a rotated refresh token used again.
// The rate limit is at the CDN, so the API is the one place that sees them by account. Ids and
// the IP only: never the e-mail, the password or a token (docs/01 §7).
func SecurityEvent(c fiber.Ctx, event string, attrs ...any) {
	SecurityLog(event, append([]any{"requestId", RequestIDOf(c), "ip", ClientIP(c)}, attrs...)...)
}

// SecurityLog is SecurityEvent where the request is not at hand
func SecurityLog(event string, attrs ...any) {
	slog.Warn("security: "+event, attrs...)
}
