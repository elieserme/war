package demo

import (
	"bytes"
	"testing"

	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

func TestTheCheckDigitsAreTheOnesOfTheCNPJ(t *testing.T) {
	if got := CNPJ("123456780001"); got != "12345678000195" {
		t.Fatal(got)
	}
	if !core.IsValidCNPJ(CNPJ("DEMO12340001")) || !core.IsValidGTIN(GTIN("200000000001")) {
		t.Fatal("check digits")
	}
	if got := slug("Clínica Bem Estar"); got != "clinica.bem.estar" {
		t.Fatal(got)
	}
	if got := round(decimal.RequireFromString("123.456")); !got.Equal(decimal.RequireFromString("123.90")) {
		t.Fatal(got)
	}
	if got := money(decimal.NewFromInt(7)); got != "7.00" {
		t.Fatal(got)
	}
}

func TestTheOptionsAreRead(t *testing.T) {
	o, err := Parse([]string{"--cnpj", "X", "--seed", "7", "--no-images"})
	if err != nil || o.CNPJ != "X" || o.Seed != 7 || o.Images {
		t.Fatal(o, err)
	}
	if _, err := Parse([]string{"--what"}); err == nil {
		t.Fatal("an unknown option")
	}
}

func TestTheCategoryImageIsAPNG(t *testing.T) {
	data, err := categoryPNG("Áudio e vídeo", "#fdd835")
	if err != nil || !bytes.HasPrefix(data, []byte("\x89PNG")) {
		t.Fatal(err)
	}
}
