package sales

import (
	"testing"

	"github.com/shopspring/decimal"
)

func TestAmountsAreWrittenInWords(t *testing.T) {
	for amount, want := range map[string]string{
		"180.35":  "cento e oitenta reais e trinta e cinco centavos",
		"1":       "um real",
		"0.01":    "um centavo",
		"0":       "zero reais",
		"1000000": "um milhão de reais",
		"1000100": "um milhão e cem reais",
		"2345.67": "dois mil, trezentos e quarenta e cinco reais e sessenta e sete centavos",
		"1200":    "mil e duzentos reais",
	} {
		if got := InWords(decimal.RequireFromString(amount)); got != want {
			t.Errorf("%s: %q, want %q", amount, got, want)
		}
	}
}
