package tenancy

import (
	"strings"
	"testing"
)

// atlas.sum is checked as Atlas writes it: the directory loads, and a migration changed
// without atlas migrate hash does not
func TestAtlasSumIsTheHashOfTheMigrations(t *testing.T) {
	list, err := load()
	if err != nil {
		t.Fatal(err)
	}
	if len(list) == 0 || list[0].version != baseline {
		t.Fatalf("the first migration is not the baseline %s", baseline)
	}
	files := []sumFile{{list[0].name, []byte(list[0].sql)}}
	edited := []sumFile{{list[0].name, []byte(list[0].sql + "\n-- edited")}}
	if atlasSum(files) == atlasSum(edited) {
		t.Fatal("an edited migration has the same sum")
	}
}

func TestTheTxModeDirectiveIsReadFromTheHeader(t *testing.T) {
	for sql, none := range map[string]bool{
		"-- atlas:txmode none\n\ncreate index concurrently x on y (z);": true,
		"-- a comment\n--  atlas:txmode  none\ncreate table x ();":      true,
		"create table x ();\n-- atlas:txmode none":                      false,
		"-- Create \"company\" table\nCREATE TABLE company ();":         false,
	} {
		if got := txModeNone(sql); got != none {
			t.Errorf("%q: none %v, want %v", strings.SplitN(sql, "\n", 2)[0], got, none)
		}
	}
}
