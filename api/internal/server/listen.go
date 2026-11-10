package server

import (
	"context"
	"crypto/tls"
	"fmt"
	"log/slog"
	"os"
	"strings"
	"sync"
	"time"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// TLSConfig is the TLS of the server, read again when its files change, so a renewal needs
// no restart. Fasthttp answers HTTP/1.1: HTTP/2 is gone with echo, which served h2c and ALPN
// from net/http; behind a proxy that terminates TLS this is not a loss.
func TLSConfig(s *core.Settings) (*tls.Config, error) {
	certificates, err := loadCertificates(s.TLSCertFile, s.TLSKeyFile)
	if err != nil {
		return nil, err
	}
	return &tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: certificates.get}, nil
}

// serverLog takes the log of fasthttp to slog. A failed TLS handshake (scanners, clients
// without TLS 1.2) is routine on a public port: debug; the rest is a warning.
type serverLog struct{}

func (serverLog) Write(p []byte) (int, error) {
	message := strings.TrimSpace(string(p))
	level := slog.LevelWarn
	if strings.Contains(message, "TLS handshake error") {
		level = slog.LevelDebug
	}
	slog.Log(context.Background(), level, message, "source", "fasthttp")
	return len(p), nil
}

// certificateCheckEvery is how often a handshake looks at the files for a new certificate
var certificateCheckEvery = time.Minute

// certificates is the certificate of the server, read again when its files change
type certificates struct {
	certFile, keyFile string
	mu                sync.Mutex
	current           *tls.Certificate
	modified          time.Time // the latest modification of the two files when read
	checked           time.Time
}

func loadCertificates(certFile, keyFile string) (*certificates, error) {
	c := &certificates{certFile: certFile, keyFile: keyFile, checked: time.Now()}
	if err := c.load(); err != nil {
		return nil, fmt.Errorf("TLS certificate: %w", err)
	}
	return c, nil
}

func (c *certificates) load() error {
	modified, err := c.modTime()
	if err != nil {
		return err
	}
	pair, err := tls.LoadX509KeyPair(c.certFile, c.keyFile)
	if err != nil {
		return err
	}
	c.current, c.modified = &pair, modified
	return nil
}

func (c *certificates) modTime() (time.Time, error) {
	var latest time.Time
	for _, name := range []string{c.certFile, c.keyFile} {
		info, err := os.Stat(name)
		if err != nil {
			return time.Time{}, err
		}
		if info.ModTime().After(latest) {
			latest = info.ModTime()
		}
	}
	return latest, nil
}

// get gives the certificate of a handshake. A renewal half written (the chain new, the key
// still old) fails to load: the current certificate stays and the next check tries again.
func (c *certificates) get(*tls.ClientHelloInfo) (*tls.Certificate, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if now := time.Now(); now.Sub(c.checked) >= certificateCheckEvery {
		c.checked = now
		if modified, err := c.modTime(); err == nil && !modified.Equal(c.modified) {
			if err := c.load(); err != nil {
				slog.Warn("TLS certificate not reloaded, the current one stays", "error", err)
			} else {
				slog.Info("TLS certificate reloaded", "file", c.certFile)
			}
		}
	}
	return c.current, nil
}

// hsts asks the browsers to keep to HTTPS for a year (only when the API itself serves TLS;
// behind a proxy, the proxy sends it)
func hsts(c fiber.Ctx) error {
	if c.Scheme() == "https" {
		c.Set("Strict-Transport-Security", "max-age=31536000")
	}
	return c.Next()
}
