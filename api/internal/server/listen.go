package server

import (
	"context"
	"crypto/tls"
	"fmt"
	"log"
	"log/slog"
	"net"
	"net/http"
	"os"
	"strings"
	"sync"
	"time"

	"github.com/labstack/echo/v5"

	"decisao/internal/core"
)

// HTTPServer is the server of the API, with HTTP/1.1 and HTTP/2:
//   - with TLS_CERT_FILE and TLS_KEY_FILE, HTTPS (TLS 1.2+), HTTP/2 negotiated by ALPN; the
//     certificate is read again when its files change, so a renewal needs no restart;
//   - without them, clear text, which also takes HTTP/2 with prior knowledge (h2c) from a
//     proxy in front that terminates TLS and speaks HTTP/2 to the API.
func HTTPServer(s *core.Settings, handler http.Handler) (*http.Server, error) {
	server := &http.Server{Addr: fmt.Sprintf(":%d", s.Port), Handler: handler,
		ReadHeaderTimeout: 30 * time.Second, IdleTimeout: 120 * time.Second,
		ErrorLog: log.New(serverLog{}, "", 0)}
	protocols := new(http.Protocols)
	protocols.SetHTTP1(true)
	protocols.SetHTTP2(true)
	if s.TLSCertFile == "" {
		protocols.SetUnencryptedHTTP2(true)
	} else {
		certificates, err := loadCertificates(s.TLSCertFile, s.TLSKeyFile)
		if err != nil {
			return nil, err
		}
		server.TLSConfig = &tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: certificates.get}
	}
	server.Protocols = protocols
	return server, nil
}

// Serve answers on the listener until Shutdown, over TLS when the server has it
func Serve(server *http.Server, listener net.Listener) error {
	if server.TLSConfig != nil {
		// The certificate comes from TLSConfig.GetCertificate, not from files given here
		return server.ServeTLS(listener, "", "")
	}
	return server.Serve(listener)
}

// serverLog takes the log of net/http to slog. A failed TLS handshake (scanners, clients
// without TLS 1.2) is routine on a public port: debug; the rest is a warning.
type serverLog struct{}

func (serverLog) Write(p []byte) (int, error) {
	message := strings.TrimSpace(string(p))
	level := slog.LevelWarn
	if strings.Contains(message, "TLS handshake error") {
		level = slog.LevelDebug
	}
	slog.Log(context.Background(), level, message, "source", "net/http")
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
func hsts(next echo.HandlerFunc) echo.HandlerFunc {
	return func(c *echo.Context) error {
		if c.Request().TLS != nil {
			c.Response().Header().Set("Strict-Transport-Security", "max-age=31536000")
		}
		return next(c)
	}
}
