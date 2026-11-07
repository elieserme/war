package e2e_test

import (
	"context"
	"testing"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The pool reads numerics and UUIDs from the binary format into shopspring/decimal and
// google/uuid, with the scale, the sign and NULL as they are in the database; a zero comes
// without its scale, as it always did
func TestThePoolReadsNumericsAndUUIDs(t *testing.T) {
	ctx := context.Background()
	settings, err := core.SettingsFrom(func(k string) string { return baseEnv("")[k] })
	if err != nil {
		t.Fatal(err)
	}
	db, err := core.Connect(ctx, settings)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Pool.Close()
	id := uuid.MustParse("01a1b3b4-0950-7d4c-8396-6ada650ad1af")
	var (
		cents, zero, negative, big, fraction decimal.Decimal
		null, present                        decimal.NullDecimal
		pointer, nilPointer                  *decimal.Decimal
		u                                    uuid.UUID
		nu, nuNull                           uuid.NullUUID
		up, upNil                            *uuid.UUID
		list                                 []uuid.UUID
		amounts                              []decimal.Decimal
	)
	err = db.Pool.QueryRow(ctx, `select 10.50::numeric(12,2), 0::numeric(12,2), -1234.5600::numeric(14,4),
		123456789012345.678::numeric(18,3), 0.0001::numeric, null::numeric, 7.10::numeric(5,2),
		2.30::numeric(5,2), null::numeric, $1::uuid, $1::uuid, null::uuid, $1::uuid, null::uuid,
		array[$1::uuid, $1::uuid], array[1.10, 2.00, 0]::numeric(5,2)[]`, id).
		Scan(&cents, &zero, &negative, &big, &fraction, &null, &present, &pointer, &nilPointer,
			&u, &nu, &nuNull, &up, &upNil, &list, &amounts)
	if err != nil {
		t.Fatal(err)
	}
	for _, c := range []struct {
		got  decimal.Decimal
		want string
	}{{cents, "10.50"}, {zero, "0"}, {negative, "-1234.5600"}, {big, "123456789012345.678"},
		{fraction, "0.0001"}, {present.Decimal, "7.10"}, {*pointer, "2.30"}, {amounts[0], "1.10"}, {amounts[1], "2.00"}, {amounts[2], "0"}} {
		if !c.got.Equal(decimal.RequireFromString(c.want)) || core.Plain(c.got) != c.want {
			t.Errorf("numeric %s read as %s (exp %d)", c.want, c.got.String(), c.got.Exponent())
		}
	}
	if null.Valid || !present.Valid || nilPointer != nil {
		t.Errorf("NULL numerics: %v %v %v", null.Valid, present.Valid, nilPointer)
	}
	if u != id || !nu.Valid || nu.UUID != id || nuNull.Valid || up == nil || *up != id || upNil != nil {
		t.Errorf("uuids: %v %v %v %v %v", u, nu, nuNull, up, upNil)
	}
	if len(list) != 2 || list[0] != id || list[1] != id {
		t.Errorf("uuid[]: %v", list)
	}
	// A NULL into a decimal.Decimal is an error, as before
	var notNull decimal.Decimal
	if err := db.Pool.QueryRow(ctx, "select null::numeric").Scan(&notNull); err == nil {
		t.Error("NULL scanned into decimal.Decimal without an error")
	}
}
