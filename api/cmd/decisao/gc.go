package main

import (
	"os"
	"runtime/debug"
	"strconv"
	"strings"
)

// tuneGC: the collector runs half as often as Go's default (GOGC 200), and a memory limit of
// 80% of the container keeps it from growing past it. GOGC and GOMEMLIMIT still win.
func tuneGC() {
	if os.Getenv("GOGC") == "" {
		debug.SetGCPercent(200)
	}
	if os.Getenv("GOMEMLIMIT") != "" {
		return
	}
	data, err := os.ReadFile("/sys/fs/cgroup/memory.max")
	if err != nil {
		return
	}
	limit, err := strconv.ParseInt(strings.TrimSpace(string(data)), 10, 64)
	if err == nil && limit > 0 {
		debug.SetMemoryLimit(limit / 10 * 8)
	}
}
