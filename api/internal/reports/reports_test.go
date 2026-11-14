package reports

import (
	"bytes"
	"fmt"
	"math"
	"testing"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

func d(text string) decimal.Decimal { return decimal.RequireFromString(text) }

func TestValuesAreFormattedAsInBrazil(t *testing.T) {
	for got, want := range map[string]string{
		brl(d("1234.5")):                   "R$ 1.234,50",
		brl(d("-0.004")):                   "R$ 0,00",
		brl(d("-1234567.891")):             "R$ -1.234.567,89",
		FormatCell(d("12.5000"), Quantity): "12,5",
		FormatCell(d("33.333"), Percent):   "33,33%",
		FormatCell(int64(12345), Integer):  "12.345",
		CellText(d("1234.50")):             "1234,50",
		cnpj("12345678000195"):             "12.345.678/0001-95",
	} {
		if got != want {
			t.Errorf("%q, want %q", got, want)
		}
	}
}

func TestConditionsAreAddedOnlyWithAValue(t *testing.T) {
	var none *uuid.UUID
	sql := (&Context{tenant: "12345678000195"}).newSQL("select 1 from t where tenant_id = $1")
	sql.and("a = ?", uuid.Nil).and("b = ?", none).when(true, "c").and("d >= ?", "x")
	if got := sql.text.String(); got != "select 1 from t where tenant_id = $1 and a = $2 and c and d >= $3" {
		t.Fatal(got)
	}
	if len(sql.args) != 3 || sql.args[0] != "12345678000195" {
		t.Fatal(sql.args)
	}
}

func TestTextIsEncodedInWinAnsi(t *testing.T) {
	if got := encode("Ação — R$ 1,50 (−)"); !bytes.Equal(got, []byte("A\xe7\xe3o \x97 R$ 1,50 (-)")) {
		t.Fatalf("%q", got)
	}
	if got := pdfString("a(b)\\ \u00e9"); got != `(a\(b\)\\ \351)` {
		t.Fatal(got)
	}
	if w := regular.width("Total", 10); math.Abs(w-22.23) > 0.01 {
		t.Fatal(w)
	}
}

func TestLongTextWraps(t *testing.T) {
	lines := wrap("Capa de silicone transparente", regular, 8, 50)
	if len(lines) < 2 {
		t.Fatal(lines)
	}
	for _, l := range lines {
		if regular.width(l, 8) > 50 {
			t.Fatal(l)
		}
	}
	if got := wrap("", regular, 8, 50); len(got) != 1 || got[0] != "" {
		t.Fatal(got)
	}
}

// Every report of the catalog renders, with many rows and without any
func TestEachReportRendersWithRowsAndWithout(t *testing.T) {
	by := "Maria Souza"
	header := &Header{CompanyName: "Loja Exemplo", CompanyCNPJ: "12.345.678/0001-95", Title: "Exemplo",
		Filters: "Período: 01/07/2026 a 30/09/2026", GeneratedAt: time.Now(), GeneratedBy: &by}
	for _, report := range All() {
		var rows []*Row
		for i := range 60 {
			r := row("group", fmt.Sprintf("Grupo %d", i/20))
			for _, column := range report.Columns {
				var value any
				switch column.Kind {
				case Money:
					value = decimal.New(int64(123_450+i*100), -2)
				case Quantity:
					value = d("12.5")
				case Percent:
					value = d("33.33")
				case Integer:
					value = int64(i)
				case DateType:
					value = core.Date{Time: time.Date(2026, 7, 1+i, 0, 0, 0, 0, time.UTC)}
				case DateTime:
					value = time.Now()
				default:
					value = fmt.Sprintf("Texto com acentuação %d", i)
				}
				r.Set(column.Key, value)
			}
			rows = append(rows, r)
		}
		for _, data := range []*Data{{Columns: report.Columns, Rows: rows, Notes: []string{"Nota de exemplo"}},
			newData(report.Columns, nil)} {
			pdf := Render(report, data, totalsOf(data), header)
			if !bytes.HasPrefix(pdf, []byte("%PDF-")) || !bytes.HasSuffix(pdf, []byte("%%EOF\n")) {
				t.Fatal(report.ID)
			}
		}
	}
}
