package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"image"
	"image/color"
	"image/jpeg"
	"image/png"
	"io"
	"log/slog"
	"math"
	"mime"
	"mime/multipart"
	"strings"
	"time"

	"github.com/disintegration/imaging"
	"github.com/gofiber/fiber/v3"
	_ "golang.org/x/image/webp"
)

const (
	cacheControl = "public, max-age=31536000, immutable"
	maxInputSide = 8000
	// At most 24 MP decoded (about 96 MB as RGBA): a small PNG of 8000×8000 would take 256 MB
	// per upload (API-17)
	maxInputPixels = 24_000_000
	maxSide        = 1600
	thumbSide      = 320
	jpegQuality    = 82
)

type Processed struct {
	Image, Thumbnail []byte
	ContentType      string
	Extension        string
}

func isJPEG(b []byte) bool { return len(b) >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF }
func isPNG(b []byte) bool  { return bytes.HasPrefix(b, []byte{0x89, 'P', 'N', 'G', 13, 10, 0x1A, 10}) }
func isWebP(b []byte) bool {
	return len(b) >= 12 && string(b[0:4]) == "RIFF" && string(b[8:12]) == "WEBP"
}

// IsImage says whether the bytes are an image ProcessImage takes (JPEG, PNG or WebP, by content)
func IsImage(b []byte) bool { return isJPEG(b) || isPNG(b) || isWebP(b) }

func invalidImage() error { return Invalid("file", "Imagem inválida ou corrompida.") }

// ProcessImage normalizes an uploaded image (02 §9.3): JPEG, PNG or WebP by content, at most
// 8000 px on a side and 24 megapixels, turned by the EXIF orientation, without metadata, at most 1600 px on the
// longest side plus a 320 px thumbnail. Written as JPEG (quality 82), or PNG when there is
// transparency.
func ProcessImage(data []byte) (*Processed, error) {
	if !isJPEG(data) && !isPNG(data) && !isWebP(data) {
		return nil, NewProblem(415, "unsupported_media_type", "Tipo de arquivo não suportado",
			"Envie uma imagem JPEG, PNG ou WebP.")
	}
	config, _, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil {
		return nil, invalidImage()
	}
	if config.Width <= 0 || config.Height <= 0 {
		return nil, invalidImage()
	}
	if config.Width > maxInputSide || config.Height > maxInputSide || int64(config.Width)*int64(config.Height) > maxInputPixels {
		return nil, Invalid("file", "A imagem pode ter no máximo 8000 pixels de lado e 24 megapixels.")
	}
	source, err := imaging.Decode(bytes.NewReader(data), imaging.AutoOrientation(true))
	if err != nil {
		return nil, invalidImage()
	}
	alpha := hasAlpha(config) && !opaque(source)
	scaled := scale(source, maxSide)
	thumb := scale(scaled, thumbSide)
	encode := func(img image.Image) ([]byte, error) {
		var out bytes.Buffer
		var err error
		if alpha {
			err = png.Encode(&out, img)
		} else {
			err = jpeg.Encode(&out, flatten(img), &jpeg.Options{Quality: jpegQuality})
		}
		return out.Bytes(), err
	}
	p := &Processed{ContentType: "image/jpeg", Extension: "jpg"}
	if alpha {
		p.ContentType, p.Extension = "image/png", "png"
	}
	if p.Image, err = encode(scaled); err != nil {
		return nil, invalidImage()
	}
	if p.Thumbnail, err = encode(thumb); err != nil {
		return nil, invalidImage()
	}
	return p, nil
}

func hasAlpha(config image.Config) bool {
	switch config.ColorModel {
	case color.NRGBAModel, color.RGBAModel, color.NRGBA64Model, color.RGBA64Model:
		return true
	}
	_, paletted := config.ColorModel.(color.Palette)
	return paletted
}

// opaque says whether every pixel is opaque: a PNG of truecolor without an alpha channel
// decodes as RGBA too, and must still go out as JPEG
func opaque(img image.Image) bool {
	o, ok := img.(interface{ Opaque() bool })
	return ok && o.Opaque()
}

func flatten(img image.Image) image.Image {
	if _, ok := img.(*image.NRGBA); ok {
		return imaging.Overlay(imaging.New(img.Bounds().Dx(), img.Bounds().Dy(), image.Black.C), img, image.Pt(0, 0), 1)
	}
	return img
}

func scale(img image.Image, side int) image.Image {
	w, h := img.Bounds().Dx(), img.Bounds().Dy()
	longest := max(w, h)
	if longest <= side {
		return img
	}
	ratio := float64(side) / float64(longest)
	return imaging.Resize(img, max(int(math.Round(float64(w)*ratio)), 1), max(int(math.Round(float64(h)*ratio)), 1), imaging.Lanczos)
}

// Images stores the images: each upload is processed (at most IMAGE_MAX_CONCURRENT at once)
// and kept with its thumbnail
type Images struct {
	Storage        Storage
	permits        chan struct{}
	maxUploadBytes int64
	presignTTL     time.Duration
}

func NewImages(storage Storage, s *Settings) *Images {
	return &Images{Storage: storage, permits: make(chan struct{}, s.ImageMaxConcurrent),
		maxUploadBytes: s.MaxUploadBytes, presignTTL: time.Duration(s.S3PresignTTLSeconds) * time.Second}
}

// Presigned is a link to a private file for a while (S3_PRESIGN_TTL_SECONDS), even where the
// bucket is public: the attachments of the support tickets
func (i *Images) Presigned(ctx context.Context, key string) string {
	return i.Storage.PresignedGet(ctx, key, i.presignTTL)
}

// URL of a key (nil for none)
func (i *Images) URL(ctx context.Context, key *string) any {
	if key == nil {
		return nil
	}
	if u, ok := i.Storage.PublicURL(*key); ok {
		return u
	}
	return i.Storage.PresignedGet(ctx, *key, i.presignTTL)
}

func (i *Images) ThumbnailURL(ctx context.Context, key *string) any {
	if key == nil {
		return nil
	}
	thumb := ThumbnailKey(*key)
	return i.URL(ctx, &thumb)
}

// URLOf and ThumbnailURLOf take the value of a text field
func (i *Images) URLOf(ctx context.Context, v any) any {
	if s, ok := v.(string); ok {
		return i.URL(ctx, &s)
	}
	return nil
}

func (i *Images) ThumbnailURLOf(ctx context.Context, v any) any {
	if s, ok := v.(string); ok {
		return i.ThumbnailURL(ctx, &s)
	}
	return nil
}

// CheckSize is 413 above MAX_UPLOAD_BYTES, naming the limit
func (i *Images) CheckSize(size int) error {
	if int64(size) > i.maxUploadBytes {
		return NewProblem(413, "payload_too_large", "Arquivo muito grande",
			fmt.Sprintf("O arquivo pode ter no máximo %d MB.", i.maxUploadBytes/(1024*1024)))
	}
	return nil
}

func (i *Images) upload(ctx context.Context, prefix string, data []byte) (string, error) {
	if err := i.CheckSize(len(data)); err != nil {
		return "", err
	}
	select {
	case i.permits <- struct{}{}:
	case <-ctx.Done():
		return "", Unavailable()
	}
	processed, err := func() (*Processed, error) {
		defer func() { <-i.permits }()
		return ProcessImage(data)
	}()
	if err != nil {
		return "", err
	}
	key := fmt.Sprintf("%s/%s.%s", prefix, NewID(), processed.Extension)
	if err := i.Storage.Put(ctx, key, processed.Image, processed.ContentType, cacheControl); err != nil {
		return "", &Internal{Cause: err}
	}
	if err := i.Storage.Put(ctx, ThumbnailKey(key), processed.Thumbnail, processed.ContentType, cacheControl); err != nil {
		i.Delete(ctx, key)
		return "", &Internal{Cause: err}
	}
	return key, nil
}

// Delete removes an image and its thumbnail; a failure leaves an orphan, never a failed
// request
func (i *Images) Delete(ctx context.Context, key string) {
	for _, each := range []string{key, ThumbnailKey(key)} {
		if err := i.Storage.Delete(ctx, each); err != nil {
			slog.Warn("Could not delete from the storage", "key", each, "error", err)
		}
	}
}

// Replace uploads the bytes (nil removes the image), then runs swap with the new key, which
// stores it (in its transaction) and returns the key it replaces. The old objects are
// deleted only after the commit; if swap fails, the new ones are deleted.
func (i *Images) Replace(ctx context.Context, prefix string, data []byte, swap func(key *string) (*string, error)) error {
	var key *string
	if data != nil {
		k, err := i.upload(ctx, prefix, data)
		if err != nil {
			return err
		}
		key = &k
	}
	previous, err := swap(key)
	if err != nil {
		if key != nil {
			i.Delete(ctx, *key)
		}
		return err
	}
	if previous != nil && (key == nil || *previous != *key) {
		i.Delete(ctx, *previous)
	}
	return nil
}

// ThumbnailKey is a/b/0192f7cc.png -> a/b/0192f7cc_thumb.png
func ThumbnailKey(key string) string {
	if dot := strings.LastIndex(key, "."); dot >= 0 {
		return key[:dot] + "_thumb" + key[dot:]
	}
	return key + "_thumb"
}

// Upload is the file of a multipart upload (field "file") and the other fields of the form
// (an altText): 415 for another content type, 422 without the file
func Upload(c fiber.Ctx) ([]byte, map[string]string, error) {
	kind, params, err := mime.ParseMediaType(c.Get(fiber.HeaderContentType))
	if err != nil || kind != "multipart/form-data" || params["boundary"] == "" {
		return nil, nil, UnsupportedMediaType()
	}
	// The body is whole in memory (the server read it under the limit); its parts are copied
	reader := multipart.NewReader(bytes.NewReader(c.Body()), params["boundary"])
	var file []byte
	fields := map[string]string{}
	for {
		part, err := reader.NextPart()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			return nil, nil, multipartError(err)
		}
		data, err := io.ReadAll(part)
		if err != nil {
			return nil, nil, multipartError(err)
		}
		name := part.FormName()
		if name == "file" && file == nil {
			file = data
		} else if _, ok := fields[name]; !ok {
			fields[name] = string(data)
		}
	}
	if file == nil {
		return nil, nil, Invalid("file", "Envie a imagem no campo file.")
	}
	return file, fields, nil
}

func multipartError(err error) error {
	if errors.Is(err, multipart.ErrMessageTooLarge) {
		return TooLarge()
	}
	return BadRequest(err.Error())
}
