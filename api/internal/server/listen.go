package server

import (
	"context"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"os"
	"strings"
	"sync"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/valyala/fasthttp"

	"decisao/internal/core"
)

// Listen opens the port of the API. HTTP/1.1 only: fiber runs on fasthttp, which has no
// HTTP/2 (a proxy in front may still speak HTTP/2 to the clients).
//   - with TLS_CERT_FILE and TLS_KEY_FILE, HTTPS (TLS 1.2+); the certificate is read again
//     when its files change, so a renewal needs no restart;
//     with TLS_CLIENT_CA_FILE too, a client certificate is required (requireClientCertificates);
//   - without them, clear text.
//
// addr empty is the port of the settings on every interface.
func Listen(s *core.Settings, addr string) (net.Listener, error) {
	var config *tls.Config
	if s.TLSCertFile != "" {
		certificates, err := loadCertificates(s.TLSCertFile, s.TLSKeyFile)
		if err != nil {
			return nil, err
		}
		config = &tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: certificates.get,
			NextProtos: []string{"http/1.1"}}
		if s.TLSClientCAFile != "" {
			if config, err = requireClientCertificates(config, s.TLSClientCAFile); err != nil {
				return nil, err
			}
		}
	}
	if addr == "" {
		addr = fmt.Sprintf(":%d", s.Port)
	}
	tcp, err := net.Listen("tcp", addr)
	if err != nil {
		return nil, fmt.Errorf("listen: %w", err)
	}
	var listener net.Listener = lingerListener{tcp}
	if config != nil {
		// fasthttp sees the *tls.Conn of each connection: c.RequestCtx().IsTLS() is true
		listener = tls.NewListener(listener, config)
	}
	return listener, nil
}

// requireClientCertificates is mutual TLS (TLS_CLIENT_CA_FILE): a connection must present a
// client certificate signed by the CA of the file, or its handshake fails before any request
// is read. With the Authenticated Origin Pulls of Cloudflare the file is Cloudflare's
// origin-pull CA: only Cloudflare connects, and a client calling the IP of the server, around
// Cloudflare, cannot.
//
// The connections from the host itself (loopback) are not asked for one: the health check of
// the container (Dockerfile, curl on localhost) has no certificate, and a port published by
// Docker reaches the container from the address of the Docker network, never from loopback.
func requireClientCertificates(base *tls.Config, caFile string) (*tls.Config, error) {
	pem, err := os.ReadFile(caFile)
	if err != nil {
		return nil, fmt.Errorf("TLS_CLIENT_CA_FILE: %w", err)
	}
	pool := x509.NewCertPool()
	if !pool.AppendCertsFromPEM(pem) {
		return nil, fmt.Errorf("TLS_CLIENT_CA_FILE: no PEM certificate in %s", caFile)
	}
	required := base.Clone()
	required.ClientAuth = tls.RequireAndVerifyClientCert
	required.ClientCAs = pool
	open := base.Clone()
	open.GetConfigForClient = func(hello *tls.ClientHelloInfo) (*tls.Config, error) {
		if fromHost(hello.Conn.RemoteAddr()) {
			return nil, nil
		}
		return required, nil
	}
	return open, nil
}

// fromHost is a connection from loopback; a variable, so the tests (all on loopback) can
// make it a connection from outside
var fromHost = func(addr net.Addr) bool {
	tcp, ok := addr.(*net.TCPAddr)
	return ok && tcp.IP.IsLoopback()
}

// How long, and how much, a closed connection still reads of what the client sends
const (
	lingerFor   = time.Second
	lingerBytes = 64 << 20
)

// lingerListener closes its connections as net/http does: fasthttp answers a body above
// the limit with 413 and closes at once, while the client is still sending it. A close with
// unread bytes resets the connection (RST), and the client, still writing, loses the 413
// it was sent. Here the close sends the end of the answer (FIN) and then, in the background,
// reads and drops what still comes for up to lingerFor before closing for good.
type lingerListener struct{ net.Listener }

func (l lingerListener) Accept() (net.Conn, error) {
	conn, err := l.Listener.Accept()
	if err != nil {
		return nil, err
	}
	if tcp, ok := conn.(*net.TCPConn); ok {
		return &lingerConn{TCPConn: tcp}, nil
	}
	return conn, nil
}

type lingerConn struct {
	*net.TCPConn
	once sync.Once
}

func (c *lingerConn) Close() error {
	c.once.Do(func() {
		if c.CloseWrite() != nil {
			c.TCPConn.Close()
			return
		}
		go func() {
			c.SetReadDeadline(time.Now().Add(lingerFor))
			io.CopyN(io.Discard, c.TCPConn, lingerBytes)
			c.TCPConn.Close()
		}()
	})
	return nil
}

// Serve answers on the listener until the app is shut down
func Serve(f *fiber.App, listener net.Listener) error {
	server := f.Server()
	server.Logger = serverLog{}
	answer := server.ErrorHandler
	server.ErrorHandler = func(ctx *fasthttp.RequestCtx, err error) {
		// A read that timed out before a request was parsed: on a new connection fasthttp
		// answers it (a 408 nobody asked for, which a client's spare connection, opened and
		// never used, reads as an unsolicited response); later on a kept-alive one it closes
		// in silence. Closed in silence here too, as net/http does: what fasthttp then
		// writes goes nowhere.
		if netErr := net.Error(nil); errors.As(err, &netErr) && netErr.Timeout() {
			ctx.Conn().Close()
			return
		}
		answer(ctx, err)
	}
	return f.Listener(listener, fiber.ListenConfig{DisableStartupMessage: true})
}

// serverLog takes the log of fasthttp to slog. A failed TLS handshake (scanners, clients
// without TLS 1.2, clear text on the TLS port) is routine on a public port, and so is a write to a
// client that left (an event stream of the sync closed by its app): debug; the rest is a warning.
type serverLog struct{}

// gone: the client closed the connection while it was written to
func gone(message string) bool {
	for _, s := range []string{"broken pipe", "connection reset", "wsasend", "forcibly closed"} {
		if strings.Contains(message, s) {
			return true
		}
	}
	return false
}

func (serverLog) Printf(format string, args ...any) {
	message := strings.TrimSpace(fmt.Sprintf(format, args...))
	level := slog.LevelWarn
	if strings.Contains(message, "tls: ") || strings.Contains(message, "TLS handshake") || gone(message) {
		level = slog.LevelDebug
	}
	slog.Log(context.Background(), level, message, "source", "fasthttp")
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
	if c.RequestCtx().IsTLS() {
		c.Set("Strict-Transport-Security", "max-age=31536000")
	}
	return c.Next()
}
