package core

import (
	"slices"
	"strings"
)

// Brazilian documents and codes checked by the registers (04 §11.7): CPF, CNPJ (numeric or
// alphanumeric), GTIN, UF and CEP. Values are compared without punctuation.

var States = []string{"AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG",
	"PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO"}

// NormalizeCNPJ is 12.ABC.345/01DE-35 -> 12ABC34501DE35
func NormalizeCNPJ(cnpj string) string {
	var b strings.Builder
	for _, c := range cnpj {
		switch {
		case c >= '0' && c <= '9', c >= 'A' && c <= 'Z':
			b.WriteRune(c)
		case c >= 'a' && c <= 'z':
			b.WriteRune(c - 'a' + 'A')
		}
	}
	return b.String()
}

// Digits is 123.456.789-09 -> 12345678909; letters are kept for the alphanumeric CNPJ; blank
// is not ok
func Digits(value string) (string, bool) {
	if strings.TrimSpace(value) == "" {
		return "", false
	}
	return NormalizeCNPJ(value), true
}

// OnlyDigits keeps the digits; blank is not ok
func OnlyDigits(value string) (string, bool) {
	if strings.TrimSpace(value) == "" {
		return "", false
	}
	var b strings.Builder
	for _, c := range value {
		if c >= '0' && c <= '9' {
			b.WriteRune(c)
		}
	}
	return b.String(), true
}

func allSame(text string) bool {
	for i := 1; i < len(text); i++ {
		if text[i] != text[0] {
			return false
		}
	}
	return true
}

func IsValidCNPJ(cnpj string) bool {
	if len(cnpj) != 14 || allSame(cnpj) {
		return false
	}
	for i := 0; i < 14; i++ {
		c := cnpj[i]
		digit := c >= '0' && c <= '9'
		if i < 12 && !digit && !(c >= 'A' && c <= 'Z') || i >= 12 && !digit {
			return false
		}
	}
	return cnpjDigit(cnpj, 12) == int(cnpj[12]-'0') && cnpjDigit(cnpj, 13) == int(cnpj[13]-'0')
}

// The value of a character is its code minus '0', so letters count as 17 (A) and up
func cnpjDigit(cnpj string, length int) int {
	sum, weight := 0, length-7
	for i := 0; i < length; i++ {
		sum += (int(cnpj[i]) - '0') * weight
		if weight == 2 {
			weight = 9
		} else {
			weight--
		}
	}
	if rest := sum % 11; rest >= 2 {
		return 11 - rest
	}
	return 0
}

func IsValidCPF(cpf string) bool {
	if len(cpf) != 11 || allSame(cpf) {
		return false
	}
	for i := 0; i < 11; i++ {
		if cpf[i] < '0' || cpf[i] > '9' {
			return false
		}
	}
	digit := func(length int) int {
		sum := 0
		for i := 0; i < length; i++ {
			sum += int(cpf[i]-'0') * (length + 1 - i)
		}
		rest := sum * 10 % 11
		if rest == 10 {
			return 0
		}
		return rest
	}
	return digit(9) == int(cpf[9]-'0') && digit(10) == int(cpf[10]-'0')
}

// IsValidGTIN checks a GTIN-8, 12, 13 or 14 with its check digit
func IsValidGTIN(gtin string) bool {
	n := len(gtin)
	if n != 8 && (n < 12 || n > 14) {
		return false
	}
	for i := 0; i < n; i++ {
		if gtin[i] < '0' || gtin[i] > '9' {
			return false
		}
	}
	sum, weight := 0, 3
	for i := n - 2; i >= 0; i-- {
		sum += int(gtin[i]-'0') * weight
		weight = 4 - weight
	}
	return (10-sum%10)%10 == int(gtin[n-1]-'0')
}

func IsValidState(state string) bool { return slices.Contains(States, state) }

func IsValidZipCode(zip string) bool {
	if len(zip) != 8 {
		return false
	}
	for i := 0; i < 8; i++ {
		if zip[i] < '0' || zip[i] > '9' {
			return false
		}
	}
	return true
}

func NormalizeEmail(email string) string { return strings.ToLower(strings.TrimSpace(email)) }
