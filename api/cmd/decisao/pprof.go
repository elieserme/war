//go:build pprof

package main

import (
	"log/slog"
	"net/http"
	_ "net/http/pprof"
)

// Built with -tags pprof (benchmarks only): the profiles on :6060
func init() {
	go func() { slog.Info("pprof", "error", http.ListenAndServe(":6060", nil)) }()
}
