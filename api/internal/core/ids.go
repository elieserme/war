package core

import (
	"encoding/binary"
	"fmt"
	"strings"
	"sync"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

var (
	lastID   [16]byte
	lastIDMu sync.Mutex
)

// NewID is a UUID v7, monotonic in the process, as children are ordered by id: within a
// millisecond the random bits could go back, so the next one is the last plus one
func NewID() uuid.UUID {
	lastIDMu.Lock()
	defer lastIDMu.Unlock()
	id := uuid.Must(uuid.NewV7())
	if compare(id, lastID) <= 0 {
		id = increment(lastID)
	}
	lastID = id
	return id
}

func compare(a, b [16]byte) int {
	ah, bh := binary.BigEndian.Uint64(a[:8]), binary.BigEndian.Uint64(b[:8])
	if ah != bh {
		if ah < bh {
			return -1
		}
		return 1
	}
	al, bl := binary.BigEndian.Uint64(a[8:]), binary.BigEndian.Uint64(b[8:])
	switch {
	case al < bl:
		return -1
	case al > bl:
		return 1
	}
	return 0
}

// The low 62 bits are random; the variant and the version above them stay
func increment(id [16]byte) uuid.UUID {
	low := binary.BigEndian.Uint64(id[8:]) + 1
	if low&0x3FFFFFFFFFFFFFFF == 0 {
		high := binary.BigEndian.Uint64(id[:8]) + 1
		binary.BigEndian.PutUint64(id[:8], high)
		low = 0x8000000000000000
	}
	binary.BigEndian.PutUint64(id[8:], low)
	return id
}

// IsV7 is RFC 9562 version 7 and variant 10, as the API requires of the ids it is given
func IsV7(id uuid.UUID) bool { return id.Version() == 7 && id.Variant() == uuid.RFC4122 }

func NotV7Message(id uuid.UUID) string {
	return fmt.Sprintf("Invalid UUID version: expected version 7, got version %c", id.String()[14])
}

// ParseUUID takes a UUID in its standard form of 36 characters
func ParseUUID(text string) (uuid.UUID, bool) {
	if len(text) != 36 {
		return uuid.UUID{}, false
	}
	id, err := uuid.Parse(text)
	return id, err == nil
}

// Now in microseconds as the database keeps it, so a value answered before and after a read
// is the same
func Now() time.Time { return time.Now().UTC().Truncate(time.Microsecond) }

// SaoPaulo is Brazil's Brasília time (UTC-3, without daylight saving since 2019).
var SaoPaulo = time.FixedZone("BRT", -3*3600)

// Today in São Paulo (UTC-3, without daylight saving since 2019)
func Today() time.Time {
	y, m, d := time.Now().In(SaoPaulo).Date()
	return time.Date(y, m, d, 0, 0, 0, 0, time.UTC)
}

// StartOfDay is the start of a day of the company, in São Paulo
func StartOfDay(date time.Time) time.Time {
	return time.Date(date.Year(), date.Month(), date.Day(), 3, 0, 0, 0, time.UTC)
}

// LocalDate is the day of an instant in São Paulo, as a date (midnight UTC, as Today)
func LocalDate(at time.Time) time.Time {
	y, m, d := at.In(SaoPaulo).Date()
	return time.Date(y, m, d, 0, 0, 0, 0, time.UTC)
}

// FormatBRL formats a decimal as Brazilian reais: "R$ 1.234,56" or "-R$ 1.234,56".
func FormatBRL(d decimal.Decimal) string {
	rounded := d.Round(2)
	text := rounded.Abs().StringFixed(2)
	whole, cents, _ := strings.Cut(text, ".")
	var out strings.Builder
	out.Grow(len(whole) + len(whole)/3 + 8)
	if rounded.IsNegative() {
		out.WriteByte('-')
	}
	out.WriteString("R$ ")
	for i := 0; i < len(whole); i++ {
		if i > 0 && (len(whole)-i)%3 == 0 {
			out.WriteByte('.')
		}
		out.WriteByte(whole[i])
	}
	out.WriteByte(',')
	out.WriteString(cents)
	return out.String()
}
