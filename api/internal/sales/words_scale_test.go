package sales

import (
	"math"
	"testing"
)

// API-24: the scales reach the whole int64, with no index out of range
func TestIntegerCoversInt64(t *testing.T) {
	if got := Integer(2_000_000_000_000); got != "dois trilhões" {
		t.Fatalf("got %q", got)
	}
	for _, v := range []int64{math.MaxInt64, math.MinInt64, -5} {
		if Integer(v) == "" {
			t.Fatalf("empty for %d", v)
		}
	}
}
