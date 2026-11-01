package core

import (
	"encoding/json"
	"strconv"
	"unicode/utf8"
)

// The writer of the JSON of the API: the types the handlers answer with (objects, lists,
// strings, integers, booleans, null) are written directly into one buffer; any other value
// goes through encoding/json, as before. The output is the one of encoding/json without
// HTML escaping.

func appendValue(b []byte, v any) ([]byte, error) {
	switch t := v.(type) {
	case nil:
		return append(b, "null"...), nil
	case string:
		return appendString(b, t), nil
	case *Object:
		if t == nil {
			return append(b, "null"...), nil
		}
		return t.appendJSON(b)
	case []any:
		if t == nil {
			return append(b, "null"...), nil
		}
		b = append(b, '[')
		for i, each := range t {
			if i > 0 {
				b = append(b, ',')
			}
			var err error
			if b, err = appendValue(b, each); err != nil {
				return nil, err
			}
		}
		return append(b, ']'), nil
	case []*Object:
		if t == nil {
			return append(b, "null"...), nil
		}
		b = append(b, '[')
		for i, each := range t {
			if i > 0 {
				b = append(b, ',')
			}
			var err error
			if b, err = appendValue(b, each); err != nil {
				return nil, err
			}
		}
		return append(b, ']'), nil
	case []string:
		if t == nil {
			return append(b, "null"...), nil
		}
		b = append(b, '[')
		for i, each := range t {
			if i > 0 {
				b = append(b, ',')
			}
			b = appendString(b, each)
		}
		return append(b, ']'), nil
	case bool:
		return strconv.AppendBool(b, t), nil
	case int:
		return strconv.AppendInt(b, int64(t), 10), nil
	case int16:
		return strconv.AppendInt(b, int64(t), 10), nil
	case int32:
		return strconv.AppendInt(b, int64(t), 10), nil
	case int64:
		return strconv.AppendInt(b, t, 10), nil
	case json.Number:
		if t == "" {
			return append(b, '0'), nil
		}
		return append(b, t...), nil
	case json.RawMessage:
		if t == nil {
			return append(b, "null"...), nil
		}
		return append(b, t...), nil
	}
	out, err := marshalStd(v)
	if err != nil {
		return nil, err
	}
	return append(b, out...), nil
}

func (o *Object) appendJSON(b []byte) ([]byte, error) {
	b = append(b, '{')
	for i, k := range o.keys {
		if i > 0 {
			b = append(b, ',')
		}
		b = appendString(b, k)
		b = append(b, ':')
		var err error
		if b, err = appendValue(b, o.values[k]); err != nil {
			return nil, err
		}
	}
	return append(b, '}'), nil
}

const (
	hexDigits = "0123456789abcdef"
	backslash = byte(0x5C)
)

// appendString quotes s as encoding/json does with SetEscapeHTML(false)
func appendString(b []byte, s string) []byte {
	b = append(b, '"')
	start := 0
	for i := 0; i < len(s); {
		if c := s[i]; c < utf8.RuneSelf {
			if c >= 0x20 && c != '"' && c != backslash {
				i++
				continue
			}
			b = append(b, s[start:i]...)
			switch c {
			case '"', backslash:
				b = append(b, backslash, c)
			case 0x08:
				b = append(b, backslash, 'b')
			case 0x0C:
				b = append(b, backslash, 'f')
			case 0x0A:
				b = append(b, backslash, 'n')
			case 0x0D:
				b = append(b, backslash, 'r')
			case 0x09:
				b = append(b, backslash, 't')
			default:
				b = append(b, backslash, 'u', '0', '0', hexDigits[c>>4], hexDigits[c&0xF])
			}
			i++
			start = i
			continue
		}
		r, size := utf8.DecodeRuneInString(s[i:])
		if r == utf8.RuneError && size == 1 {
			b = append(b, s[start:i]...)
			b = utf8.AppendRune(b, utf8.RuneError)
			i += size
			start = i
			continue
		}
		if r == 0x2028 || r == 0x2029 {
			b = append(b, s[start:i]...)
			b = append(b, backslash, 'u', '2', '0', '2', hexDigits[r&0xF])
			i += size
			start = i
			continue
		}
		i += size
	}
	b = append(b, s[start:]...)
	return append(b, '"')
}
