package support

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"mime"
	"mime/multipart"
	"net/http"
	"path"
	"regexp"
	"strings"
	"unicode/utf8"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// A message takes up to 5 files of 10 MB in all: under MAX_BODY_BYTES (11 MB) with the envelope
const (
	maxFiles      = 5
	maxFilesBytes = 10 << 20
)

// The kinds of file a message takes, by their content (not by the name or the header)
var fileKinds = map[string]bool{"image/jpeg": true, "image/png": true, "image/gif": true, "image/webp": true, "application/pdf": true}

type upload struct {
	Name string
	Data []byte
}

// stored is a file written to S3, to insert with its message
type stored struct {
	ID                     uuid.UUID
	Name, ContentType, Key string
	Size                   int
}

type messageRequest struct {
	CompanyID *string    `json:"companyId"`
	UserID    *uuid.UUID `json:"userId"`
	Subject   *string    `json:"subject"`
	Category  *string    `json:"category"`
	Body      *string    `json:"body"`
}

func value(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

// readMessage reads a message as JSON, or as multipart/form-data with its files in the part
// "files" (one part per file) and the other fields as text parts
func readMessage(c fiber.Ctx) (*message, error) {
	kind, params, err := mime.ParseMediaType(c.Get(fiber.HeaderContentType))
	if err != nil || kind != "multipart/form-data" {
		body, err := core.ReadBody(c)
		if err != nil {
			return nil, err
		}
		var r messageRequest
		if err := body.Parse("request", &r); err != nil {
			return nil, err
		}
		return &message{CompanyID: strings.ToUpper(strings.TrimSpace(value(r.CompanyID))), UserID: r.UserID,
			Subject: value(r.Subject), Category: value(r.Category), Body: value(r.Body)}, nil
	}
	if params["boundary"] == "" {
		return nil, core.UnsupportedMediaType()
	}
	reader := multipart.NewReader(bytes.NewReader(c.Body()), params["boundary"])
	m := &message{}
	for {
		part, err := reader.NextPart()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			return nil, core.BadRequest(err.Error())
		}
		data, err := io.ReadAll(part)
		if err != nil {
			return nil, core.BadRequest(err.Error())
		}
		switch part.FormName() {
		case "files", "file":
			m.Files = append(m.Files, upload{Name: part.FileName(), Data: data})
		case "companyId":
			m.CompanyID = strings.ToUpper(strings.TrimSpace(string(data)))
		case "userId":
			if id, err := uuid.Parse(strings.TrimSpace(string(data))); err == nil {
				m.UserID = &id
			} else if strings.TrimSpace(string(data)) != "" {
				return nil, core.Invalid("userId", "deve ser um UUID")
			}
		case "subject":
			m.Subject = string(data)
		case "category":
			m.Category = string(data)
		case "body":
			m.Body = string(data)
		}
	}
	return m, nil
}

// checkFiles is 422 for an empty file or files above 10 MB in all, 415 for one that is not an image or a PDF;
// it answers their content types
func checkFiles(files []upload) ([]string, error) {
	kinds := make([]string, len(files))
	total := 0
	for _, f := range files {
		total += len(f.Data)
	}
	if total > maxFilesBytes {
		return nil, core.Invalid("files", "os arquivos devem somar até 10 MB")
	}
	for i, f := range files {
		field := fmt.Sprintf("files[%d]", i)
		if len(f.Data) == 0 {
			return nil, core.Invalid(field, "arquivo vazio")
		}
		kind := http.DetectContentType(f.Data)
		if kind == "application/octet-stream" && bytes.HasPrefix(f.Data, []byte("RIFF")) && len(f.Data) > 12 && string(f.Data[8:12]) == "WEBP" {
			kind = "image/webp"
		}
		if !fileKinds[kind] {
			return nil, core.NewProblem(415, "unsupported_media_type", "Tipo de arquivo não suportado",
				"Envie imagens (JPEG, PNG, GIF ou WebP) ou PDF.")
		}
		kinds[i] = kind
	}
	return kinds, nil
}

var unsafeName = regexp.MustCompile(`[^A-Za-z0-9._-]+`)

// fileName is the name shown (the base of what was sent, up to 255 characters) and the one of
// the key (only safe characters, up to 80)
func fileName(sent string) (string, string) {
	name := strings.TrimSpace(path.Base(strings.ReplaceAll(sent, `\`, "/")))
	if name == "" || name == "." || name == "/" {
		name = "arquivo"
	}
	if utf8.RuneCountInString(name) > 255 {
		name = string([]rune(name)[:255])
	}
	safe := strings.Trim(unsafeName.ReplaceAllString(name, "-"), "-.")
	if safe == "" {
		safe = "arquivo"
	}
	if len(safe) > 80 {
		safe = safe[len(safe)-80:]
	}
	return name, safe
}

// store writes the files to S3 under {company}/support/{ticket}/ (deleted with the company);
// remove deletes them again when the transaction that refers to them fails
func (h *handlers) store(ctx context.Context, company string, ticketID uuid.UUID, files []upload) ([]stored, func(), error) {
	kinds, err := checkFiles(files)
	if err != nil {
		return nil, func() {}, err
	}
	var written []stored
	remove := func() {
		for _, f := range written {
			if err := h.app.Images.Storage.Delete(context.WithoutCancel(ctx), f.Key); err != nil {
				slog.Warn("A file of a support ticket was not deleted", "key", f.Key, "error", err)
			}
		}
	}
	for i, f := range files {
		id := core.NewID()
		name, safe := fileName(f.Name)
		key := fmt.Sprintf("%s/support/%s/%s/%s", company, ticketID, id, safe)
		if err := h.app.Images.Storage.Put(ctx, key, f.Data, kinds[i], "private, max-age=86400"); err != nil {
			remove()
			return nil, func() {}, core.NewProblem(503, "storage_unavailable", "Armazenamento indisponível",
				"Não foi possível guardar os arquivos. Tente de novo.")
		}
		written = append(written, stored{ID: id, Name: name, ContentType: kinds[i], Key: key, Size: len(f.Data)})
	}
	return written, remove, nil
}
