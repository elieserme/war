package core

import (
	"bytes"
	"compress/gzip"
	"net/http"
	"strconv"
	"strings"

	"github.com/gofiber/fiber/v3"
)

// AcceptsGzip is an Accept-Encoding that takes gzip (or any encoding) with a weight above 0
func AcceptsGzip(header string) bool {
	for _, part := range strings.Split(header, ",") {
		name, params, _ := strings.Cut(strings.TrimSpace(part), ";")
		if name = strings.ToLower(strings.TrimSpace(name)); name != "gzip" && name != "*" {
			continue
		}
		if q, ok := strings.CutPrefix(strings.ReplaceAll(params, " ", ""), "q="); ok {
			if weight, err := strconv.ParseFloat(q, 64); err == nil && weight == 0 {
				return false
			}
		}
		return true
	}
	return false
}

// Precompressed is an answer that does not change (the OpenAPI document, the report catalog
// of a set of permissions), gzipped once at the best compression instead of at each request
type Precompressed struct {
	ContentType string
	Plain, Gzip []byte
}

func NewPrecompressed(contentType string, body []byte) *Precompressed {
	var buffer bytes.Buffer
	writer, _ := gzip.NewWriterLevel(&buffer, gzip.BestCompression)
	writer.Write(body)
	writer.Close()
	return &Precompressed{ContentType: contentType, Plain: body, Gzip: buffer.Bytes()}
}

// Send answers it, gzipped to the clients that take gzip (the compression of the server
// leaves alone an answer encoded already)
func (p *Precompressed) Send(c fiber.Ctx) error {
	c.Vary(fiber.HeaderAcceptEncoding)
	if AcceptsGzip(c.Get(fiber.HeaderAcceptEncoding)) {
		c.Set(fiber.HeaderContentEncoding, "gzip")
		return Blob(c, http.StatusOK, p.ContentType, p.Gzip)
	}
	return Blob(c, http.StatusOK, p.ContentType, p.Plain)
}
