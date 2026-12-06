package serviceorders

// The files of an order (02 §9.4, 07 §10.2): the photos of the equipment when it comes in and
// while it is worked on, and PDFs. A photo is processed like the images of the products (at most
// 1600 px, with a 320 px thumbnail); a PDF is kept as sent. They live in the generic attachment
// table (entity_type 'service_orders') and are served by presigned links, like the files of the
// support tickets: the photos of a customer's equipment are not public.

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"log/slog"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

const (
	entityType = "service_orders"
	// maxAttachments an order takes
	maxAttachments = 30
)

var attachmentKinds = map[string]bool{"photo": true, "document": true, "other": true}

func isPDF(data []byte) bool { return bytes.HasPrefix(data, []byte("%PDF-")) }

// attachmentView is an attachment as answered, with its links
func (h handlers) attachmentView(ctx context.Context, id uuid.UUID, kind, path string, thumb *string, name, mime string, size int, description *string,
	createdAt *time.Time, createdBy *uuid.UUID) *core.Object {
	var thumbURL any
	if thumb != nil {
		thumbURL = h.app.Images.Presigned(ctx, *thumb)
	}
	return core.Obj("id", id, "kind", kind, "fileName", name, "contentType", mime, "size", size, "description", description,
		"url", h.app.Images.Presigned(ctx, path), "thumbUrl", thumbURL, "createdAt", core.InstantPtr(createdAt), "createdBy", createdBy)
}

const attachmentColumns = `id, kind, path, thumb_path, file_name, mime_type, size_bytes, description, created_at, created_by`

func (h handlers) scanAttachment(ctx context.Context, row interface{ Scan(...any) error }) (*core.Object, error) {
	var id uuid.UUID
	var kind, path, name, mime string
	var thumb, description *string
	var size int
	var createdAt *time.Time
	var createdBy *uuid.UUID
	if err := row.Scan(&id, &kind, &path, &thumb, &name, &mime, &size, &description, &createdAt, &createdBy); err != nil {
		return nil, core.DBErr(err)
	}
	return h.attachmentView(ctx, id, kind, path, thumb, name, mime, size, description, createdAt, createdBy), nil
}

// attachments lists the files of the order, the oldest first
func (h handlers) attachments(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, Order.Action("read"), "id")
	if err != nil {
		return err
	}
	items := []any{}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		order, err := core.Find(ctx, q, &Order, id, false)
		if err == nil && order == nil {
			err = core.NotFound()
		}
		if err != nil {
			return err
		}
		if err := core.RequireVisible(h.app, caller, order); err != nil {
			return err
		}
		rows, err := q.Query(ctx, `select `+attachmentColumns+` from attachment
			where tenant_id = $1 and entity_type = $2 and entity_id = $3 order by created_at, id`, q.TenantID(), entityType, id)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			view, err := h.scanAttachment(ctx, rows)
			if err != nil {
				return err
			}
			items = append(items, view)
		}
		return core.DBErr(rows.Err())
	})
	if err != nil {
		return err
	}
	return core.OK(c, items)
}

// fileNameOf is the name shown: the fileName field (its base, up to 255 characters), or a name
// of the kind
func fileNameOf(sent string, pdf bool) string {
	name := strings.TrimSpace(sent)
	if i := strings.LastIndexAny(name, `/\`); i >= 0 {
		name = name[i+1:]
	}
	if name == "" {
		if pdf {
			return "documento.pdf"
		}
		return "foto.jpg"
	}
	if utf8.RuneCountInString(name) > 255 {
		name = string([]rune(name)[:255])
	}
	return name
}

// addAttachment takes the file of the multipart field file, with kind (photo, document or other),
// description and fileName
func (h handlers) addAttachment(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	data, fields, err := core.Upload(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require(Order.Action("update")); err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	if err := h.app.Images.CheckSize(len(data)); err != nil {
		return err
	}
	image, pdf := core.IsImage(data), isPDF(data)
	if !image && !pdf {
		return core.NewProblem(415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma foto (JPEG, PNG ou WebP) ou um PDF.")
	}
	kind := strings.TrimSpace(fields["kind"])
	if kind == "" {
		kind = map[bool]string{true: "photo", false: "document"}[image]
	}
	var errs core.Errors
	if !attachmentKinds[kind] {
		errs.Add("kind", "deve ser photo, document ou other")
	}
	var description any
	if d := strings.TrimSpace(fields["description"]); d != "" {
		description = d
	}
	core.Check(&errs, "description", description, []core.Rule{core.Max(255)})
	if err := errs.Check(); err != nil {
		return err
	}
	sum := sha256.Sum256(data)
	name := fileNameOf(fields["fileName"], pdf)
	// Optional client-supplied UUIDv7 (via multipart field "id" or header "X-Idempotency-Key")
	// makes offline retries idempotent without creating duplicate S3 objects or rows.
	attachmentID := core.NewID()
	clientID := false
	rawKey := strings.TrimSpace(fields["id"])
	if rawKey == "" {
		rawKey = strings.TrimSpace(c.Get("X-Idempotency-Key"))
	}
	if rawKey != "" {
		parsed, ok := core.ParseUUID(rawKey)
		if !ok || !core.IsV7(parsed) {
			return core.BadRequest("Chave de idempotência inválida: informe um UUID v7.")
		}
		attachmentID = parsed
		clientID = true
		var existing *core.Object
		if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
			order, err := core.Find(ctx, q, &Order, id, false)
			if err != nil {
				return err
			}
			if order == nil {
				return nil
			}
			if err := core.RequireVisible(h.app, caller, order); err != nil {
				return err
			}
			row := q.QueryRow(ctx, `select `+attachmentColumns+` from attachment
				where tenant_id = $1 and id = $2 and entity_type = $3 and entity_id = $4`,
				q.TenantID(), attachmentID, entityType, id)
			v, err := h.scanAttachment(ctx, row)
			if core.IsNoRows(err) {
				return nil
			}
			existing = v
			return err
		}); err != nil {
			return err
		}
		if existing != nil {
			return core.OK(c, existing)
		}
	}
	prefix := fmt.Sprintf("%s/service-orders/%s/attachments", tenant, id)

	// insert writes the row of the stored file in the transaction that checks the order
	insert := func(path string, thumb *string, mime string) error {
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		order, err := h.lock(caller, tx, id)
		if err != nil {
			return err
		}
		if status(order) == "cancelled" {
			return core.InvalidStatus("cancelled", "anexar")
		}
		var count int
		if err := tx.Row(`select count(*) from attachment where tenant_id = $1 and entity_type = $2 and entity_id = $3`,
			tx.Tenant, entityType, id).Scan(&count); err != nil {
			return core.DBErr(err)
		}
		if count >= maxAttachments {
			return core.Invalid("file", fmt.Sprintf("Uma OS tem no máximo %d anexos.", maxAttachments))
		}
		if err := tx.X(`insert into attachment (tenant_id, id, entity_type, entity_id, kind, path, thumb_path, file_name, mime_type,
			size_bytes, checksum_sha256, description, created_at, created_by, updated_at, updated_by)
			values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $13, $14)`,
			tx.Tenant, attachmentID, entityType, id, kind, path, thumb, name, mime, len(data), hex.EncodeToString(sum[:]),
			description, tx.Now, caller.UserID); err != nil {
			return err
		}
		return tx.Commit()
	}

	if image {
		err = h.app.Images.Replace(ctx, prefix, data, func(key *string) (*string, error) {
			mime := "image/jpeg"
			if strings.HasSuffix(*key, ".png") {
				mime = "image/png"
			}
			thumb := core.ThumbnailKey(*key)
			return nil, insert(*key, &thumb, mime)
		})
	} else {
		key := fmt.Sprintf("%s/%s.pdf", prefix, attachmentID)
		if err := h.app.Images.Storage.Put(ctx, key, data, "application/pdf", "private, max-age=86400"); err != nil {
			return core.NewProblem(503, "storage_unavailable", "Armazenamento indisponível", "Não foi possível guardar o arquivo. Tente de novo.")
		}
		if err = insert(key, nil, "application/pdf"); err != nil {
			h.removeFile(ctx, key, false)
		}
	}
	if err != nil {
		// Handle concurrent duplicate retry cleanly: Images.Replace / removeFile already cleaned up the duplicate object.
		if clientID && errors.Is(err, core.ErrConflict) {
			var existing *core.Object
			readErr := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
				row := q.QueryRow(ctx, `select `+attachmentColumns+` from attachment
					where tenant_id = $1 and id = $2 and entity_type = $3 and entity_id = $4`,
					q.TenantID(), attachmentID, entityType, id)
				v, err := h.scanAttachment(ctx, row)
				if core.IsNoRows(err) {
					return nil
				}
				existing = v
				return err
			})
			if readErr == nil && existing != nil {
				return core.OK(c, existing)
			}
		}
		return err
	}
	var view *core.Object
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		view, err = h.scanAttachment(ctx, q.QueryRow(ctx, `select `+attachmentColumns+` from attachment where tenant_id = $1 and id = $2`,
			q.TenantID(), attachmentID))
		return err
	})
	if err != nil {
		return err
	}
	return core.Created(c, view, strings.TrimRight(core.OriginOf(c).URL(), "/")+"/"+attachmentID.String())
}

// removeFile deletes the objects of an attachment (an image with its thumbnail); a failure
// leaves an orphan, never a failed request
func (h handlers) removeFile(ctx context.Context, key string, image bool) {
	if image {
		h.app.Images.Delete(context.WithoutCancel(ctx), key)
		return
	}
	if err := h.app.Images.Storage.Delete(context.WithoutCancel(ctx), key); err != nil {
		slog.Warn("An attachment was not deleted", "key", key, "error", err)
	}
}

// removeAttachment deletes the row, then its objects after the commit
func (h handlers) removeAttachment(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, Order.Action("update"), "id")
	if err != nil {
		return err
	}
	attachmentID, err := core.PathID(c, "attachmentId")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if _, err := h.lock(caller, tx, id); err != nil {
		return err
	}
	var path string
	var thumb *string
	err = tx.Row(`delete from attachment where tenant_id = $1 and id = $2 and entity_type = $3 and entity_id = $4
		returning path, thumb_path`, tx.Tenant, attachmentID, entityType, id).Scan(&path, &thumb)
	if core.IsNoRows(err) {
		return core.NotFound()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.removeFile(ctx, path, thumb != nil)
	return core.NoContent(c)
}
