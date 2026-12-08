package core

import (
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/gofiber/fiber/v3"
)

const (
	rateWindow      = time.Minute
	maxRateBuckets  = 10_000
	rateCleanupStep = 256
)

type rateBucket struct {
	count   int
	resetAt time.Time
}

// authRateTier classifies public authentication endpoints into a bucket tier ("" if not limited).
func authRateTier(method, path string) (tier string, multiplier int) {
	if method != fiber.MethodPost {
		return "", 0
	}
	switch path {
	case "/v1/auth/signin",
		"/v1/auth/signup",
		"/v1/auth/recover-password",
		"/v1/auth/reset-password",
		"/v1/auth/mfa/verify",
		"/v1/platform/auth/signin",
		"/v1/platform/auth/verify":
		return "auth", 1
	case "/v1/auth/refresh",
		"/v1/platform/auth/refresh":
		return "refresh", 2
	case "/v1/contact":
		return "contact", 1
	}
	if strings.HasPrefix(path, "/v1/auth/invitations/") && strings.HasSuffix(path, "/accept") {
		return "auth", 1
	}
	return "", 0
}

// AuthRateLimit enforces an in-memory per-IP fixed-window rate limit on sensitive public
// authentication routes. A perMinute <= 0 disables rate limiting (useful in tests).
func AuthRateLimit(perMinute int) fiber.Handler {
	if perMinute <= 0 {
		return func(c fiber.Ctx) error { return c.Next() }
	}
	var (
		mu      sync.Mutex
		buckets = make(map[string]rateBucket, 128)
		ops     uint64
	)
	return func(c fiber.Ctx) error {
		tier, mult := authRateTier(c.Method(), c.Path())
		if tier == "" {
			return c.Next()
		}
		limit := perMinute * mult
		ip := ClientIP(c)
		if ip == "" {
			ip = "unknown"
		}
		key := tier + ":" + ip
		now := time.Now()

		mu.Lock()
		ops++
		if ops%rateCleanupStep == 0 || len(buckets) >= maxRateBuckets {
			for k, b := range buckets {
				if !now.Before(b.resetAt) {
					delete(buckets, k)
				}
			}
			// Hard cap fallback if flooded with distinct spoofed IPs within a single window.
			if len(buckets) >= maxRateBuckets {
				clear(buckets)
			}
		}
		b, ok := buckets[key]
		if !ok || !now.Before(b.resetAt) {
			b = rateBucket{count: 1, resetAt: now.Add(rateWindow)}
			buckets[key] = b
			mu.Unlock()
			return c.Next()
		}
		if b.count >= limit {
			retryAfter := int(b.resetAt.Sub(now).Seconds()) + 1
			if retryAfter < 1 {
				retryAfter = 1
			}
			mu.Unlock()
			c.Set("Retry-After", strconv.Itoa(retryAfter))
			return TooManyRequests()
		}
		b.count++
		buckets[key] = b
		mu.Unlock()
		return c.Next()
	}
}
