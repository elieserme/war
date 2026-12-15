//go:build !windows

package main

import (
	"os/exec"
	"strconv"
	"strings"
)

func cpuWindows(int) float64 { return -1 }

func rssWindows(int) int64 { return 0 }

// ps asks ps for one column of the process
func ps(pid int, column string) string {
	out, err := exec.Command("ps", "-o", column+"=", "-p", strconv.Itoa(pid)).Output()
	if err != nil {
		return ""
	}
	return strings.TrimSpace(string(out))
}

// cpuPs is the CPU time of ps (macOS): [[dd-]hh:]mm:ss.cc
func cpuPs(pid int) float64 {
	text := ps(pid, "time")
	if text == "" {
		return -1
	}
	days := 0.0
	if d, rest, found := strings.Cut(text, "-"); found {
		days, _ = strconv.ParseFloat(d, 64)
		text = rest
	}
	seconds := 0.0
	for _, part := range strings.Split(text, ":") {
		n, _ := strconv.ParseFloat(part, 64)
		seconds = seconds*60 + n
	}
	return days*86400 + seconds
}

// rssPs is the resident set of ps, in KB
func rssPs(pid int) int64 {
	n, _ := strconv.ParseInt(ps(pid, "rss"), 10, 64)
	return n
}
