package core

import "strings"

// CSVSafe neutralizes spreadsheet formula injection (leading =, +, -, @, \t, \r) while leaving
// plain signed numbers (e.g. "-123,45") untouched (API-16)
func CSVSafe(v string) string {
	if v == "" {
		return v
	}
	switch v[0] {
	case '=', '@', '\t', '\r':
		return "'" + v
	case '+', '-':
		if !isPlainSignedNumber(v) {
			return "'" + v
		}
	}
	return v
}

func isPlainSignedNumber(s string) bool {
	if len(s) < 2 {
		return false
	}
	digits := false
	for i := 1; i < len(s); i++ {
		c := s[i]
		switch {
		case c >= '0' && c <= '9':
			digits = true
		case c == ',' || c == '.' || (c == '%' && i == len(s)-1):
		default:
			return false
		}
	}
	return digits
}

// CSVLine writes one line of a CSV of the API (";" separated, CRLF): each cell neutralized and
// quoted when it has a separator, a quote or a line break
func CSVLine(out *strings.Builder, values []string) {
	for i, v := range values {
		v = CSVSafe(v)
		if strings.ContainsAny(v, ";\"\n\r") {
			v = `"` + strings.ReplaceAll(v, `"`, `""`) + `"`
		}
		if i > 0 {
			out.WriteByte(';')
		}
		out.WriteString(v)
	}
	out.WriteString("\r\n")
}
