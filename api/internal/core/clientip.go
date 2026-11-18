package core

import (
	"strings"

	"github.com/gofiber/fiber/v3"
)

// ClientIP is the address of whoever made the request, as the sessions and the audit show it.
//
// It is CF-Connecting-IP, which Cloudflare (in front of the API in production) sets to the
// address that connected to it, replacing one the client sent. Without it (no Cloudflare: dev,
// another proxy), the first of X-Forwarded-For, else the peer's (c.IP() alone is the edge of
// Cloudflare). X-Forwarded-For comes after: Cloudflare keeps the one a client sends and appends
// to it, so its first entry can be forged. Even CF-Connecting-IP is forged by a client that
// reaches the server around Cloudflare, so the IP stays informative: nothing is decided on it.
func ClientIP(c fiber.Ctx) string {
	ip := strings.TrimSpace(c.Get("CF-Connecting-IP"))
	if forwarded := c.Get("X-Forwarded-For"); ip == "" && forwarded != "" {
		ip = strings.TrimSpace(strings.Split(forwarded, ",")[0])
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
