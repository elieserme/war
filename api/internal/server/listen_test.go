package server

import (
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

// start serves a tiny fiber app (with the middlewares of TLS) by Listen and Serve on a free
// port
func start(t *testing.T, settings *core.Settings) string {
	t.Helper()
	f := fiber.New()
	if settings.TLSCertFile != "" {
		f.Use(hsts)
	}
	f.Get("/ping", func(c fiber.Ctx) error { return c.SendString(string(c.Request().Header.Protocol())) })
	// The scheme of the Location and Link headers
	f.Get("/origin", func(c fiber.Ctx) error { return c.SendString(core.OriginOf(c).Scheme) })
	listener, err := Listen(settings, "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	go func() { _ = Serve(f, listener) }()
	t.Cleanup(func() { _ = f.Shutdown() })
	return listener.Addr().String()
}

func client(roots *x509.CertPool, http1, http2, h2c bool) *http.Client {
	protocols := new(http.Protocols)
	protocols.SetHTTP1(http1)
	protocols.SetHTTP2(http2)
	protocols.SetUnencryptedHTTP2(h2c)
	return &http.Client{Timeout: 5 * time.Second, Transport: &http.Transport{Protocols: protocols,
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

// HTTPS on HTTP/1.1: fasthttp has no HTTP/2, so a client that offers it by ALPN gets 1.1
func TestHTTPSOnHTTP1(t *testing.T) {
	dir := t.TempDir()
	roots := x509.NewCertPool()
	roots.AddCert(writeCertificate(t, dir, 1, time.Now()))
	url := "https://" + start(t, tlsSettings(dir)) + "/ping"

	response, body := get(t, client(roots, true, true, false), url)
	if response.ProtoMajor != 1 || body != "HTTP/1.1" {
		t.Fatalf("HTTP/1.1 when the client offers HTTP/2: client %s, server %s", response.Proto, body)
	}
	if hsts := response.Header.Get("Strict-Transport-Security"); hsts != "max-age=31536000" {
		t.Fatalf("HSTS %q", hsts)
	}
	response, body = get(t, client(roots, true, false, false), url)
	if response.ProtoMajor != 1 || body != "HTTP/1.1" {
		t.Fatalf("HTTP/1.1 over TLS: client %s, server %s", response.Proto, body)
	}
	if _, scheme := get(t, client(roots, true, true, false), strings.Replace(url, "/ping", "/origin", 1)); scheme != "https" {
		t.Fatalf("links over TLS without a proxy: %s", scheme)
	}

	// TLS 1.1 and older are refused
	old := client(roots, true, true, false)
	old.Transport.(*http.Transport).TLSClientConfig.MaxVersion = tls.VersionTLS11
	if _, err := old.Get(url); err == nil {
		t.Fatal("TLS 1.1 accepted")
	}
	// Clear text on the TLS port is not served
	if response, err := client(nil, true, false, false).Get(strings.Replace(url, "https", "http", 1)); err == nil && response.StatusCode == http.StatusOK {
		t.Fatal("clear text served on the TLS port")
	}
}

func TestClearTextOnHTTP1(t *testing.T) {
	url := "http://" + start(t, &core.Settings{}) + "/ping"
	// No h2c: a client with HTTP/2 prior knowledge is not answered in HTTP/2
	if response, err := client(nil, false, false, true).Get(url); err == nil {
		response.Body.Close()
		if response.ProtoMajor == 2 {
			t.Fatal("h2c served")
		}
	}
	response, body := get(t, client(nil, true, false, false), url)
	if response.ProtoMajor != 1 || body != "HTTP/1.1" {
		t.Fatalf("HTTP/1.1: client %s, server %s", response.Proto, body)
	}
	if hsts := response.Header.Get("Strict-Transport-Security"); hsts != "" {
		t.Fatalf("HSTS in clear text: %q", hsts)
	}
	if _, scheme := get(t, client(nil, true, false, false), strings.Replace(url, "/ping", "/origin", 1)); scheme != "http" {
		t.Fatalf("links in clear text: %s", scheme)
	}
	// A proxy in front says the scheme the client used
	request, _ := http.NewRequest(http.MethodGet, strings.Replace(url, "/ping", "/origin", 1), nil)
	request.Header.Set("X-Forwarded-Proto", "https")
	if response, err := client(nil, true, false, false).Do(request); err != nil {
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
	if listener, err := Listen(tlsSettings(dir), "127.0.0.1:0"); err == nil {
		listener.Close()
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

// A connection that sends no request within the read timeout (a client's spare connection)
// is closed without an answer: fasthttp alone would write a 408 nobody asked for
func TestAnIdleNewConnectionIsClosedInSilence(t *testing.T) {
	f := fiber.New(fiber.Config{ReadTimeout: 200 * time.Millisecond})
	f.Get("/ping", func(c fiber.Ctx) error { return c.SendString("pong") })
	listener, err := Listen(&core.Settings{}, "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	go func() { _ = Serve(f, listener) }()
	t.Cleanup(func() { _ = f.Shutdown() })
	connection, err := net.Dial("tcp", listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer connection.Close()
	connection.SetReadDeadline(time.Now().Add(5 * time.Second))
	got, err := io.ReadAll(connection)
	if len(got) != 0 {
		t.Fatalf("answered %q", got)
	}
	if ne, ok := err.(net.Error); ok && ne.Timeout() {
		t.Fatal("the connection was not closed")
	}
	// A request in time is still answered
	if _, body := get(t, client(nil, true, false, false), "http://"+listener.Addr().String()+"/ping"); body != "pong" {
		t.Fatalf("ping: %q", body)
	}
}

// clientCA is a CA of client certificates, written to ca.pem in dir, and a client
// certificate it signs
func clientCA(t *testing.T, dir, name string) (string, tls.Certificate) {
	t.Helper()
	caKey, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	ca := &x509.Certificate{SerialNumber: big.NewInt(1), Subject: pkix.Name{CommonName: name + " CA"},
		NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour), IsCA: true,
		BasicConstraintsValid: true, KeyUsage: x509.KeyUsageCertSign}
	caDER, err := x509.CreateCertificate(rand.Reader, ca, ca, &caKey.PublicKey, caKey)
	if err != nil {
		t.Fatal(err)
	}
	caCert, err := x509.ParseCertificate(caDER)
	if err != nil {
		t.Fatal(err)
	}
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	leaf := &x509.Certificate{SerialNumber: big.NewInt(2), Subject: pkix.Name{CommonName: name + " client"},
		NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour),
		KeyUsage: x509.KeyUsageDigitalSignature, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth}}
	leafDER, err := x509.CreateCertificate(rand.Reader, leaf, caCert, &key.PublicKey, caKey)
	if err != nil {
		t.Fatal(err)
	}
	file := filepath.Join(dir, name+"-ca.pem")
	if err := os.WriteFile(file, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: caDER}), 0o600); err != nil {
		t.Fatal(err)
	}
	return file, tls.Certificate{Certificate: [][]byte{leafDER}, PrivateKey: key}
}

// With TLS_CLIENT_CA_FILE (the Authenticated Origin Pulls of Cloudflare) a connection from
// outside the host needs a client certificate of that CA; one from the host (the health
// check of the container) does not
func TestClientCertificatesAreRequiredFromOutside(t *testing.T) {
	dir := t.TempDir()
	roots := x509.NewCertPool()
	roots.AddCert(writeCertificate(t, dir, 1, time.Now()))
	caFile, good := clientCA(t, dir, "cloudflare")
	_, other := clientCA(t, dir, "other")
	settings := tlsSettings(dir)
	settings.TLSClientCAFile = caFile
	url := "https://" + start(t, settings) + "/ping"
	with := func(certificates ...tls.Certificate) *http.Client {
		c := client(roots, true, false, false)
		c.Transport.(*http.Transport).TLSClientConfig.Certificates = certificates
		return c
	}

	// From the host (loopback, as the health check): served without a certificate
	if response, _ := get(t, with(), url); response.StatusCode != http.StatusOK {
		t.Fatalf("from the host: %d", response.StatusCode)
	}

	host := fromHost
	fromHost = func(net.Addr) bool { return false }
	t.Cleanup(func() { fromHost = host })
	if _, err := with().Get(url); err == nil {
		t.Fatal("served from outside without a client certificate")
	}
	if _, err := with(other).Get(url); err == nil {
		t.Fatal("served a client certificate of another CA")
	}
	if response, _ := get(t, with(good), url); response.StatusCode != http.StatusOK {
		t.Fatalf("with the client certificate of the CA: %d", response.StatusCode)
	}
}

func TestTheClientCANeedsTLSAndAFileOfCertificates(t *testing.T) {
	only := map[string]string{"TLS_CLIENT_CA_FILE": "/ca.pem"}
	if _, err := core.SettingsFrom(func(k string) string { return only[k] }); err == nil {
		t.Fatal("TLS_CLIENT_CA_FILE accepted without TLS")
	}
	dir := t.TempDir()
	writeCertificate(t, dir, 1, time.Now())
	for name, content := range map[string]string{"missing": "", "empty": "not a certificate"} {
		settings := tlsSettings(dir)
		settings.TLSClientCAFile = filepath.Join(dir, name+".pem")
		if content != "" {
			if err := os.WriteFile(settings.TLSClientCAFile, []byte(content), 0o600); err != nil {
				t.Fatal(err)
			}
		}
		if listener, err := Listen(settings, "127.0.0.1:0"); err == nil {
			listener.Close()
			t.Fatalf("started with a %s client CA file", name)
		}
	}
}

// The key exchange of HTTPS is post-quantum: Go's crypto/tls offers and prefers the hybrid
// X25519MLKEM768 (ML-KEM-768, FIPS 203, with X25519) when the tls.Config leaves
// CurvePreferences empty, as Listen does. A recorded session cannot then be decrypted later by a
// quantum computer ("harvest now, decrypt later"). This test fails if the config (or a
// GODEBUG=tlsmlkem=0) takes it away; a client without ML-KEM still gets the classical X25519.
func TestTheKeyExchangeIsPostQuantum(t *testing.T) {
	dir := t.TempDir()
	roots := x509.NewCertPool()
	roots.AddCert(writeCertificate(t, dir, 1, time.Now()))
	addr := start(t, tlsSettings(dir))

	handshake := func(curves []tls.CurveID) tls.ConnectionState {
		t.Helper()
		conn, err := tls.Dial("tcp", addr, &tls.Config{RootCAs: roots, CurvePreferences: curves})
		if err != nil {
			t.Fatal(err)
		}
		defer conn.Close()
		return conn.ConnectionState()
	}

	state := handshake(nil)
	if state.Version != tls.VersionTLS13 || state.CurveID != tls.X25519MLKEM768 {
		t.Fatalf("a client of today: %s with %s, want TLS 1.3 with X25519MLKEM768",
			tls.VersionName(state.Version), state.CurveID)
	}
	if state := handshake([]tls.CurveID{tls.X25519}); state.CurveID != tls.X25519 {
		t.Fatalf("a client without ML-KEM: %s, want X25519", state.CurveID)
	}
}
