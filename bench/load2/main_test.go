package main

import (
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

func TestLatencyIncludesResponseBody(t *testing.T) {
	const delay = 15 * time.Millisecond
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.(http.Flusher).Flush()
		time.Sleep(delay)
		w.Write([]byte("done"))
	}))
	defer server.Close()

	got := runEndpoint(server.URL, "", server.Client(), "test", "GET", "/", nil, 1, 50*time.Millisecond, 0)
	if got.Requests == 0 || got.P50Ms < float64(delay.Milliseconds()) || got.BytesPerReq != 4 {
		t.Fatalf("expected the full body to be measured: %+v", got)
	}
}

func TestTruncatedBodyIsNotASuccess(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Length", "10")
		w.Write([]byte("short"))
	}))
	defer server.Close()

	got := runEndpoint(server.URL, "", server.Client(), "test", "GET", "/", nil, 1, 50*time.Millisecond, 0)
	if got.Requests != 0 || got.Statuses["read_err"] == 0 || got.Statuses["200"] != 0 {
		t.Fatalf("expected only read errors: %+v", got)
	}
}
