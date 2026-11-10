package server

import (
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/pem"
	"io"
	"math/big"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// writeCertificate writes a self-signed certificate for 127.0.0.1 with the serial, and
// returns it for the client to trust
func writeCertificate(t *testing.T, dir string, serial int64, modified time.Time) *x509.Certificate {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	template := &x509.Certificate{SerialNumber: big.NewInt(serial), Subject: pkix.Name{CommonName: "decisao test"},
		NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour),
		IPAddresses: []net.IP{net.ParseIP("127.0.0.1")}, KeyUsage: x509.KeyUsageDigitalSignature,
		ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}}
	der, err := x509.CreateCertificate(rand.Reader, template, template, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	keyDER, err := x509.MarshalPKCS8PrivateKey(key)
	if err != nil {
		t.Fatal(err)
	}
	certFile, keyFile := filepath.Join(dir, "fullchain.pem"), filepath.Join(dir, "privkey.pem")
	write := func(name, kind string, der []byte) {
		if err := os.WriteFile(name, pem.EncodeToMemory(&pem.Block{Type: kind, Bytes: der}), 0o600); err != nil {
			t.Fatal(err)
		}
		if err := os.Chtimes(name, modified, modified); err != nil {
			t.Fatal(err)
		}
	}
	write(certFile, "CERTIFICATE", der)
	write(keyFile, "PRIVATE KEY", keyDER)
	parsed, err := x509.ParseCertificate(der)
	if err != nil {
		t.Fatal(err)
	}
	return parsed
}

// start serves a tiny fiber app (with the middlewares of TLS) on a free port
func start(t *testing.T, settings *core.Settings) string {
	t.Helper()
	e := fiber.New(fiber.Config{ErrorHandler: core.ErrorHandler})
	if settings.TLSCertFile != "" {
		e.Use(hsts)
	}
	e.Get("/ping", func(c fiber.Ctx) error { return c.SendString("pong") })
	// The scheme of the Location and Link headers
	e.Get("/origin", func(c fiber.Ctx) error { return c.SendString(core.OriginOf(c).Scheme) })
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	addr := listener.Addr().String()
	if settings.TLSCertFile != "" {
		var tlsConfig *tls.Config
		if tlsConfig, err = TLSConfig(settings); err != nil {
			t.Fatal(err)
		}
		listener = tls.NewListener(listener, tlsConfig)
	}
	ctx, cancel := context.WithCancel(context.Background())
	go func() {
		_ = e.Listener(listener, fiber.ListenConfig{GracefulContext: ctx, DisableStartupMessage: true})
	}()
	t.Cleanup(func() { cancel(); _ = e.Shutdown() })
	return addr
}

func client(roots *x509.CertPool) *http.Client {
	return &http.Client{Timeout: 5 * time.Second, Transport: &http.Transport{
		DisableKeepAlives: true, TLSClientConfig: &tls.Config{RootCAs: roots}}}
}

func get(t *testing.T, c *http.Client, url string) (*http.Response, string) {
	t.Helper()
	response, err := c.Get(url)
	if err != nil {
		t.Fatal(err)
	}
	defer response.Body.Close()
	body, _ := io.ReadAll(response.Body)
	return response, string(body)
}

func tlsSettings(dir string) *core.Settings {
	return &core.Settings{TLSCertFile: filepath.Join(dir, "fullchain.pem"), TLSKeyFile: filepath.Join(dir, "privkey.pem")}
}

func TestHTTPSWithHTTP1(t *testing.T) {
	dir := t.TempDir()
	roots := x509.NewCertPool()
	roots.AddCert(writeCertificate(t, dir, 1, time.Now()))
	url := "https://" + start(t, tlsSettings(dir)) + "/ping"

	response, body := get(t, client(roots), url)
	if response.ProtoMajor != 1 || body != "pong" {
		t.Fatalf("HTTP/1.1 over TLS: client %s", response.Proto)
	}
	if hsts := response.Header.Get("Strict-Transport-Security"); hsts != "max-age=31536000" {
		t.Fatalf("HSTS %q", hsts)
	}
	if _, scheme := get(t, client(roots), strings.Replace(url, "/ping", "/origin", 1)); scheme != "https" {
		t.Fatalf("links over TLS without a proxy: %s", scheme)
	}

	// TLS 1.1 and older are refused
	old := client(roots)
	old.Transport.(*http.Transport).TLSClientConfig.MaxVersion = tls.VersionTLS11
	if _, err := old.Get(url); err == nil {
		t.Fatal("TLS 1.1 accepted")
	}
	// Clear text on the TLS port is not served
	if response, err := client(nil).Get(strings.Replace(url, "https", "http", 1)); err == nil && response.StatusCode == http.StatusOK {
		t.Fatal("clear text served on the TLS port")
	}
}

func TestClearText(t *testing.T) {
	url := "http://" + start(t, &core.Settings{}) + "/ping"
	response, body := get(t, client(nil), url)
	if response.ProtoMajor != 1 || body != "pong" {
		t.Fatalf("HTTP/1.1: client %s", response.Proto)
	}
	if hsts := response.Header.Get("Strict-Transport-Security"); hsts != "" {
		t.Fatalf("HSTS in clear text: %q", hsts)
	}
	if _, scheme := get(t, client(nil), strings.Replace(url, "/ping", "/origin", 1)); scheme != "http" {
		t.Fatalf("links in clear text: %s", scheme)
	}
	// A proxy in front says the scheme the client used
	request, _ := http.NewRequest(http.MethodGet, strings.Replace(url, "/ping", "/origin", 1), nil)
	request.Header.Set("X-Forwarded-Proto", "https")
	if response, err := client(nil).Do(request); err != nil {
		t.Fatal(err)
	} else {
		scheme, _ := io.ReadAll(response.Body)
		response.Body.Close()
		if string(scheme) != "https" {
			t.Fatalf("links behind a proxy: %s", scheme)
		}
	}
}

func TestCertificateReload(t *testing.T) {
	every := certificateCheckEvery
	certificateCheckEvery = 0
	t.Cleanup(func() { certificateCheckEvery = every })

	dir := t.TempDir()
	roots := x509.NewCertPool()
	roots.AddCert(writeCertificate(t, dir, 1, time.Now().Add(-time.Hour)))
	addr := start(t, tlsSettings(dir))
	serial := func() int64 {
		t.Helper()
		connection, err := tls.Dial("tcp", addr, &tls.Config{InsecureSkipVerify: true})
		if err != nil {
			t.Fatal(err)
		}
		defer connection.Close()
		return connection.ConnectionState().PeerCertificates[0].SerialNumber.Int64()
	}
	if got := serial(); got != 1 {
		t.Fatalf("serial %d", got)
	}
	// A renewal: the next handshake takes the new certificate, without a restart
	roots.AddCert(writeCertificate(t, dir, 2, time.Now()))
	if got := serial(); got != 2 {
		t.Fatalf("serial after the renewal %d", got)
	}
	// A renewal half written (a key that does not match): the current certificate stays
	if err := os.WriteFile(filepath.Join(dir, "privkey.pem"), []byte("broken"), 0o600); err != nil {
		t.Fatal(err)
	}
	if got := serial(); got != 2 {
		t.Fatalf("serial with a broken key %d", got)
	}
	// And a broken file at the start fails the start
	if _, err := TLSConfig(tlsSettings(dir)); err == nil {
		t.Fatal("started with a broken key")
	}
}

func TestTLSSettingsGoTogether(t *testing.T) {
	for _, env := range []map[string]string{{"TLS_CERT_FILE": "/c.pem"}, {"TLS_KEY_FILE": "/k.pem"}} {
		if _, err := core.SettingsFrom(func(k string) string { return env[k] }); err == nil {
			t.Fatalf("accepted %v", env)
		}
	}
	both := map[string]string{"TLS_CERT_FILE": "/c.pem", "TLS_KEY_FILE": "/k.pem"}
	s, err := core.SettingsFrom(func(k string) string { return both[k] })
	if err != nil || s.TLSCertFile != "/c.pem" || s.TLSKeyFile != "/k.pem" {
		t.Fatalf("both: %v %+v", err, s)
	}
}
