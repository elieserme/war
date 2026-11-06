package core

import (
	"bytes"
	"image"
	"image/color"
	"image/png"
	"testing"
)

func pngOf(t *testing.T, img image.Image) []byte {
	t.Helper()
	var buf bytes.Buffer
	if err := png.Encode(&buf, img); err != nil {
		t.Fatal(err)
	}
	return buf.Bytes()
}

// An opaque PNG goes out as JPEG; one with transparent pixels stays PNG (02 §9.3)
func TestOnlyATransparentImageStaysPNG(t *testing.T) {
	solid := image.NewRGBA(image.Rect(0, 0, 40, 30))
	clear := image.NewNRGBA(image.Rect(0, 0, 40, 30))
	for y := range 30 {
		for x := range 40 {
			solid.Set(x, y, color.RGBA{200, 30, 30, 255})
			clear.Set(x, y, color.NRGBA{200, 30, 30, uint8(x * 6)})
		}
	}
	for name, c := range map[string]struct {
		data []byte
		ext  string
	}{"opaque": {pngOf(t, solid), "jpg"}, "transparent": {pngOf(t, clear), "png"}} {
		p, err := ProcessImage(c.data)
		if err != nil {
			t.Fatal(name, err)
		}
		if p.Extension != c.ext {
			t.Fatalf("%s: %s, want %s", name, p.Extension, c.ext)
		}
	}
}
