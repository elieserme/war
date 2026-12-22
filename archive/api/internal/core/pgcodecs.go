package core

import (
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5/pgtype"
	"github.com/shopspring/decimal"

	pgxdecimal "github.com/jackc/pgx-shopspring-decimal"
	pgxuuid "github.com/vgarvardt/pgx-google-uuid/v5"
)

// The numeric and uuid codecs read decimal.Decimal, decimal.NullDecimal, uuid.UUID and
// uuid.NullUUID straight from the binary format. pgx tries a sql.Scanner before the wrappers
// that pgxdecimal and pgxuuid register, and these four types are sql.Scanners: without the
// codecs each value went through text (binary → string → parse), 13% of the CPU of a list.
// The values are the same as through text, a zero without its scale included ("0", not
// "0.00": pgx's binary numeric has no digits for it).

type numericCodec struct{ pgxdecimal.NumericCodec }

func (c numericCodec) PlanScan(m *pgtype.Map, oid uint32, format int16, target any) pgtype.ScanPlan {
	switch target.(type) {
	case *decimal.Decimal:
		if next := c.NumericCodec.PlanScan(m, oid, format, (*pgxdecimal.Decimal)(nil)); next != nil {
			return scanDecimal{next}
		}
	case *decimal.NullDecimal:
		if next := c.NumericCodec.PlanScan(m, oid, format, (*pgxdecimal.NullDecimal)(nil)); next != nil {
			return scanNullDecimal{next}
		}
	}
	return c.NumericCodec.PlanScan(m, oid, format, target)
}

type uuidCodec struct{ pgxuuid.UUIDCodec }

func (c uuidCodec) PlanScan(m *pgtype.Map, oid uint32, format int16, target any) pgtype.ScanPlan {
	switch target.(type) {
	case *uuid.UUID:
		if next := c.UUIDCodec.PlanScan(m, oid, format, (*pgxuuid.UUID)(nil)); next != nil {
			return scanUUID{next}
		}
	case *uuid.NullUUID:
		if next := c.UUIDCodec.PlanScan(m, oid, format, (*pgxuuid.NullUUID)(nil)); next != nil {
			return scanNullUUID{next}
		}
	}
	return c.UUIDCodec.PlanScan(m, oid, format, target)
}

type scanDecimal struct{ next pgtype.ScanPlan }

func (p scanDecimal) Scan(src []byte, target any) error {
	return p.next.Scan(src, (*pgxdecimal.Decimal)(target.(*decimal.Decimal)))
}

type scanNullDecimal struct{ next pgtype.ScanPlan }

func (p scanNullDecimal) Scan(src []byte, target any) error {
	return p.next.Scan(src, (*pgxdecimal.NullDecimal)(target.(*decimal.NullDecimal)))
}

type scanUUID struct{ next pgtype.ScanPlan }

func (p scanUUID) Scan(src []byte, target any) error {
	return p.next.Scan(src, (*pgxuuid.UUID)(target.(*uuid.UUID)))
}

type scanNullUUID struct{ next pgtype.ScanPlan }

func (p scanNullUUID) Scan(src []byte, target any) error {
	return p.next.Scan(src, (*pgxuuid.NullUUID)(target.(*uuid.NullUUID)))
}

// registerTypes: UUIDs as google/uuid and numerics as shopspring/decimal, scanned from binary
func registerTypes(m *pgtype.Map) {
	pgxuuid.Register(m)
	pgxdecimal.Register(m)
	m.RegisterType(&pgtype.Type{Name: "uuid", OID: pgtype.UUIDOID, Codec: uuidCodec{}})
	m.RegisterType(&pgtype.Type{Name: "numeric", OID: pgtype.NumericOID, Codec: numericCodec{}})
}
