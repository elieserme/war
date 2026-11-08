//go:build smoke

package smoke_test

// The smoke test of the image (09 §8): the image the CI built, up with PostgreSQL, RustFS and
// Mailpit (docker-compose.smoke.yml), called over HTTP as a client would. It checks what the
// tests of internal/e2e cannot, as they run the code without the image: the binary starts
// and migrates an empty database as a role that is not a superuser, answers only by its
// domain, compresses, writes the image to the S3, makes the PDF, and the outbox job sends
// the e-mail over SMTP.
//
//	SMOKE_API_URL     the API by its domain (http://localhost:18080)
//	SMOKE_MAIL_URL    the HTTP API of Mailpit (http://localhost:18025)

import (
	"bytes"
	"crypto/rand"
	"encoding/json"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"io"
	"mime/multipart"
	"net/http"
	"net/url"
	"os"
	"strings"
	"testing"
	"time"
)

func env(name, fallback string) string {
	if v := os.Getenv(name); v != "" {
		return v
	}
	return fallback
}

var (
	apiURL  = strings.TrimRight(env("SMOKE_API_URL", "http://localhost:18080"), "/")
	mailURL = strings.TrimRight(env("SMOKE_MAIL_URL", "http://localhost:18025"), "/")
	client  = &http.Client{Timeout: 30 * time.Second, Transport: &http.Transport{DisableCompression: true}}
)

type reply struct {
	status int
	header http.Header
	body   []byte
}

func (r reply) json(t *testing.T) map[string]any {
	t.Helper()
	var out map[string]any
	if err := json.Unmarshal(r.body, &out); err != nil {
		t.Fatalf("not JSON (%d): %s", r.status, r.body)
	}
	return out
}

func call(t *testing.T, method, target string, body io.Reader, contentType, token string, headers ...string) reply {
	t.Helper()
	request, err := http.NewRequest(method, target, body)
	if err != nil {
		t.Fatal(err)
	}
	if contentType != "" {
		request.Header.Set("Content-Type", contentType)
	}
	if token != "" {
		request.Header.Set("Authorization", "Bearer "+token)
	}
	for i := 0; i+1 < len(headers); i += 2 {
		request.Header.Set(headers[i], headers[i+1])
	}
	response, err := client.Do(request)
	if err != nil {
		t.Fatalf("%s %s: %v", method, target, err)
	}
	defer response.Body.Close()
	data, _ := io.ReadAll(response.Body)
	return reply{response.StatusCode, response.Header, data}
}

func expect(t *testing.T, r reply, status int, what string) {
	t.Helper()
	if r.status != status {
		t.Fatalf("%s: %d, want %d (requestId %s): %s", what, r.status, status, r.header.Get("X-Request-Id"), r.body)
	}
}

func postJSON(t *testing.T, path string, body any, token string) reply {
	t.Helper()
	data, _ := json.Marshal(body)
	return call(t, "POST", apiURL+path, bytes.NewReader(data), "application/json", token)
}

// cnpj is a valid alphanumeric CNPJ for this run
func cnpj() string {
	random := make([]byte, 3)
	rand.Read(random)
	value := fmt.Sprintf("S%07X0001", random) // 12 characters: the base and the branch
	for range 2 {
		weight, total := len(value)-7, 0
		for _, c := range value {
			total += (int(c) - 48) * weight
			if weight == 2 {
				weight = 9
			} else {
				weight--
			}
		}
		if rest := total % 11; rest < 2 {
			value += "0"
		} else {
			value += fmt.Sprint(11 - rest)
		}
	}
	return value
}

func photo() []byte {
	img := image.NewRGBA(image.Rect(0, 0, 400, 300))
	for y := range 300 {
		for x := range 400 {
			img.Set(x, y, color.RGBA{uint8(x), uint8(y), 90, 255})
		}
	}
	var buf bytes.Buffer
	png.Encode(&buf, img)
	return buf.Bytes()
}

func TestTheImage(t *testing.T) {
	// The API is up and its database answers: up to 2 minutes for the first start, which
	// migrates the empty database
	deadline := time.Now().Add(2 * time.Minute)
	for {
		response, err := client.Get(apiURL + "/health/ready")
		if err == nil {
			response.Body.Close()
			if response.StatusCode == 200 {
				break
			}
		}
		if time.Now().After(deadline) {
			t.Fatalf("%s/health/ready did not answer 200 in 2 minutes (%v)", apiURL, err)
		}
		time.Sleep(2 * time.Second)
	}
	ready := call(t, "GET", apiURL+"/health/ready", nil, "", "")
	expect(t, ready, 200, "/health/ready")
	if !bytes.Contains(ready.body, []byte(`"UP"`)) {
		t.Fatalf("/health/ready: %s", ready.body)
	}
	// Only by its domain (API_DOMAIN=localhost): by the IP, 403
	byIP := strings.Replace(apiURL, "localhost", "127.0.0.1", 1)
	forbidden := call(t, "GET", byIP+"/v1/enums", nil, "", "")
	expect(t, forbidden, 403, "the API by its IP")
	if !bytes.Contains(forbidden.body, []byte("forbidden_host")) {
		t.Fatalf("the API by its IP: %s", forbidden.body)
	}
	// The document, compressed
	doc := call(t, "GET", apiURL+"/openapi/v1.json", nil, "", "", "Accept-Encoding", "gzip")
	expect(t, doc, 200, "/openapi/v1.json")
	if doc.header.Get("Content-Encoding") != "gzip" {
		t.Fatalf("/openapi/v1.json without gzip: %v", doc.header)
	}

	// Signup: the migrations ran (the migrate service) and the company has its rows
	random := make([]byte, 4)
	rand.Read(random)
	email := fmt.Sprintf("smoke+%x@decisao.test", random)
	signup := postJSON(t, "/v1/auth/signup", map[string]any{
		"user":    map[string]any{"name": "Fumaça", "email": email, "password": "Senha@Smoke2026", "acceptTerms": true},
		"company": map[string]any{"cnpj": cnpj(), "legalName": "Loja Fumaça LTDA", "tradeName": "Loja Fumaça"},
	}, "")
	expect(t, signup, 201, "signup")
	token, _ := signup.json(t)["accessToken"].(string)

	// The image goes to RustFS and is read back by its public URL as a JPEG
	category := postJSON(t, "/v1/product-categories", map[string]any{"name": "Fumaça"}, token)
	expect(t, category, 201, "category")
	id, _ := category.json(t)["id"].(string)
	var form bytes.Buffer
	w := multipart.NewWriter(&form)
	part, _ := w.CreateFormFile("file", "c.png")
	part.Write(photo())
	w.Close()
	uploaded := call(t, "PUT", apiURL+"/v1/product-categories/"+id+"/image", &form, w.FormDataContentType(), token)
	expect(t, uploaded, 200, "upload")
	imageURL, _ := uploaded.json(t)["imageUrl"].(string)
	stored := call(t, "GET", imageURL, nil, "", "")
	expect(t, stored, 200, "the image in the S3 ("+imageURL+")")
	if !bytes.HasPrefix(stored.body, []byte{0xFF, 0xD8, 0xFF}) {
		t.Fatalf("the image in the S3 is not a JPEG: %q", stored.body[:min(16, len(stored.body))])
	}

	// A report in PDF, made by the image
	units := call(t, "GET", apiURL+"/v1/units?code=UN", nil, "", token)
	expect(t, units, 200, "units")
	var list []map[string]any
	json.Unmarshal(units.body, &list)
	if len(list) != 1 {
		t.Fatalf("units: %s", units.body)
	}
	product := postJSON(t, "/v1/products", map[string]any{"sku": "SMOKE-1", "name": "Produto de fumaça",
		"unitId": list[0]["id"], "categoryId": id, "salePrice": "19.90"}, token)
	expect(t, product, 201, "product")
	pdf := call(t, "GET", apiURL+"/v1/reports/price-list?format=pdf", nil, "", token)
	expect(t, pdf, 200, "price list in PDF")
	if pdf.header.Get("Content-Type") != "application/pdf" || !bytes.HasPrefix(pdf.body, []byte("%PDF-")) {
		t.Fatalf("price list: %v %q", pdf.header, pdf.body[:min(16, len(pdf.body))])
	}

	// The welcome e-mail: the outbox job sends it over SMTP within a run or two (10 s each)
	deadline = time.Now().Add(60 * time.Second)
	for {
		found := call(t, "GET", mailURL+"/api/v1/search?query="+url.QueryEscape("to:"+email), nil, "", "")
		expect(t, found, 200, "Mailpit")
		var result struct {
			Messages []struct{ Subject string } `json:"messages"`
		}
		json.Unmarshal(found.body, &result)
		if len(result.Messages) > 0 {
			if !strings.Contains(result.Messages[0].Subject, "Loja Fumaça") {
				t.Fatalf("the welcome e-mail: %q", result.Messages[0].Subject)
			}
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("no e-mail to %s in Mailpit after 60 s", email)
		}
		time.Sleep(2 * time.Second)
	}
}
