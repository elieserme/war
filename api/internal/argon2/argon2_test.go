package argon2

import (
	"bytes"
	"testing"

	reference "golang.org/x/crypto/argon2"
)

// The hashes are those of x/crypto, also on memory a hash before left dirty
func TestTheHashesAreThoseOfXCrypto(t *testing.T) {
	salt := []byte("0123456789abcdef")
	for round := 0; round < 3; round++ {
		for _, c := range []struct {
			time, memory uint32
			threads      uint8
		}{{2, 19456, 1}, {1, 64, 1}, {3, 1024, 4}, {2, 19456, 2}, {1, 37, 1}} {
			for _, password := range []string{"benchdemo1", "", "outra senha qualquer"} {
				want := reference.IDKey([]byte(password), salt, c.time, c.memory, c.threads, 32)
				if got := IDKey([]byte(password), salt, c.time, c.memory, c.threads, 32); !bytes.Equal(got, want) {
					t.Fatalf("IDKey %+v %q: %x, want %x", c, password, got, want)
				}
				want = reference.Key([]byte(password), salt, c.time, c.memory, c.threads, 24)
				if got := Key([]byte(password), salt, c.time, c.memory, c.threads, 24); !bytes.Equal(got, want) {
					t.Fatalf("Key %+v %q: %x, want %x", c, password, got, want)
				}
			}
		}
	}
}

func BenchmarkPooled(b *testing.B) {
	for b.Loop() {
		IDKey([]byte("benchdemo1"), []byte("0123456789abcdef"), 2, 19456, 1, 32)
	}
}

func BenchmarkXCrypto(b *testing.B) {
	for b.Loop() {
		reference.IDKey([]byte("benchdemo1"), []byte("0123456789abcdef"), 2, 19456, 1, 32)
	}
}
