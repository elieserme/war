// Package testguard collects, for the tests, the statements core.Unscoped refuses: a
// statement on the company tables without its filters by tenant_id
package testguard

import (
	"fmt"
	"os"
	"strings"
	"sync"
)

// Statements are the unscoped statements a test binary ran, each once
type Statements struct {
	mu   sync.Mutex
	seen map[string]string
}

// Add is core.TenantGuard
func (s *Statements) Add(sql, why string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.seen == nil {
		s.seen = map[string]string{}
	}
	s.seen[sql] = why
}

// Report prints them and fails the run (exit code 1) when there is any; code otherwise
func (s *Statements) Report(code int) int {
	s.mu.Lock()
	defer s.mu.Unlock()
	if len(s.seen) == 0 {
		return code
	}
	fmt.Fprintf(os.Stderr, "FAIL: %d statements on the company tables without their tenant_id:\n", len(s.seen))
	for sql, why := range s.seen {
		fmt.Fprintf(os.Stderr, "--- %s\n%s\n", why, strings.TrimSpace(sql))
	}
	return 1
}
