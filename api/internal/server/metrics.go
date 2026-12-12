package server

import (
	"context"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/jackc/pgx/v5/pgxpool"
)

// The metrics of the process (02 §13) in the text format of Prometheus, served at /metrics
// on a listener of their own (METRICS_ADDR), never on the public port: the requests by route
// pattern and status class, their durations, the pool of the database and the Go runtime.
// Kept without a dependency: a few counters and one histogram.

// durationBuckets are the upper bounds, in seconds, of the histogram of the requests
var durationBuckets = []float64{0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10}

type routeKey struct{ method, route string }

type routeSeries struct {
	statuses [6]atomic.Uint64 // by the first digit of the status: 1xx..5xx
	buckets  []atomic.Uint64
	count    atomic.Uint64
	sumNanos atomic.Uint64
}

type metrics struct {
	started  time.Time
	inFlight atomic.Int64
	mu       sync.RWMutex
	routes   map[routeKey]*routeSeries
}

func newMetrics() *metrics {
	return &metrics{started: time.Now(), routes: map[routeKey]*routeSeries{}}
}

// processMetrics are the metrics of this process, of every Fiber app it builds
var processMetrics = newMetrics()

func (m *metrics) series(method, route string) *routeSeries {
	key := routeKey{method, route}
	m.mu.RLock()
	s := m.routes[key]
	m.mu.RUnlock()
	if s != nil {
		return s
	}
	m.mu.Lock()
	defer m.mu.Unlock()
	if s = m.routes[key]; s == nil {
		s = &routeSeries{buckets: make([]atomic.Uint64, len(durationBuckets))}
		m.routes[key] = s
	}
	return s
}

// observe counts a finished request; the route is the pattern (/v1/stores/:id), never the
// path, so the series stay few
func (m *metrics) observe(method, route string, status int, took time.Duration) {
	if route == "" || route == "/" && status == fiber.StatusNotFound {
		route = "unmatched"
	}
	s := m.series(method, route)
	class := status / 100
	if class < 1 || class > 5 {
		class = 0
	}
	s.statuses[class].Add(1)
	seconds := took.Seconds()
	for i, bound := range durationBuckets {
		if seconds <= bound {
			s.buckets[i].Add(1)
		}
	}
	s.count.Add(1)
	s.sumNanos.Add(uint64(took.Nanoseconds()))
}

func label(v string) string {
	return strings.NewReplacer(`\`, `\\`, `"`, `\"`, "\n", `\n`).Replace(v)
}

func number(v float64) string { return strconv.FormatFloat(v, 'g', -1, 64) }

// write writes the metrics; pool is nil when there is no database (a test)
func (m *metrics) write(w io.Writer, pool *pgxpool.Pool) {
	m.mu.RLock()
	keys := make([]routeKey, 0, len(m.routes))
	for k := range m.routes {
		keys = append(keys, k)
	}
	m.mu.RUnlock()
	slices.SortFunc(keys, func(a, b routeKey) int {
		if c := strings.Compare(a.route, b.route); c != 0 {
			return c
		}
		return strings.Compare(a.method, b.method)
	})
	fmt.Fprintln(w, "# HELP http_requests_total Requests answered, by route pattern and status class.")
	fmt.Fprintln(w, "# TYPE http_requests_total counter")
	for _, k := range keys {
		s := m.series(k.method, k.route)
		for class := range s.statuses {
			if n := s.statuses[class].Load(); n > 0 {
				status := "other"
				if class > 0 {
					status = strconv.Itoa(class) + "xx"
				}
				fmt.Fprintf(w, "http_requests_total{method=\"%s\",route=\"%s\",status=\"%s\"} %d\n", label(k.method), label(k.route), status, n)
			}
		}
	}
	fmt.Fprintln(w, "# HELP http_request_duration_seconds Time to answer a request.")
	fmt.Fprintln(w, "# TYPE http_request_duration_seconds histogram")
	for _, k := range keys {
		s := m.series(k.method, k.route)
		labels := fmt.Sprintf("method=\"%s\",route=\"%s\"", label(k.method), label(k.route))
		for i, bound := range durationBuckets {
			fmt.Fprintf(w, "http_request_duration_seconds_bucket{%s,le=\"%s\"} %d\n", labels, number(bound), s.buckets[i].Load())
		}
		count := s.count.Load()
		fmt.Fprintf(w, "http_request_duration_seconds_bucket{%s,le=\"+Inf\"} %d\n", labels, count)
		fmt.Fprintf(w, "http_request_duration_seconds_sum{%s} %s\n", labels, number(float64(s.sumNanos.Load())/1e9))
		fmt.Fprintf(w, "http_request_duration_seconds_count{%s} %d\n", labels, count)
	}
	gauge := func(name, help string, value string) {
		fmt.Fprintf(w, "# HELP %s %s\n# TYPE %s gauge\n%s %s\n", name, help, name, name, value)
	}
	counter := func(name, help string, value string) {
		fmt.Fprintf(w, "# HELP %s %s\n# TYPE %s counter\n%s %s\n", name, help, name, name, value)
	}
	gauge("http_requests_in_flight", "Requests being answered.", strconv.FormatInt(m.inFlight.Load(), 10))
	if pool != nil {
		stat := pool.Stat()
		gauge("db_pool_connections_max", "Most connections the pool opens.", strconv.Itoa(int(stat.MaxConns())))
		gauge("db_pool_connections_total", "Connections open.", strconv.Itoa(int(stat.TotalConns())))
		gauge("db_pool_connections_acquired", "Connections in use.", strconv.Itoa(int(stat.AcquiredConns())))
		gauge("db_pool_connections_idle", "Connections idle.", strconv.Itoa(int(stat.IdleConns())))
		counter("db_pool_acquires_total", "Connections acquired.", strconv.FormatInt(stat.AcquireCount(), 10))
		counter("db_pool_acquires_empty_total", "Acquires that waited for a connection.", strconv.FormatInt(stat.EmptyAcquireCount(), 10))
		counter("db_pool_acquires_canceled_total", "Acquires given up (the timeout of the acquisition).", strconv.FormatInt(stat.CanceledAcquireCount(), 10))
		counter("db_pool_acquire_wait_seconds_total", "Time spent waiting for a connection.", number(stat.AcquireDuration().Seconds()))
	}
	var memory runtime.MemStats
	runtime.ReadMemStats(&memory)
	gauge("go_goroutines", "Goroutines.", strconv.Itoa(runtime.NumGoroutine()))
	gauge("go_memstats_heap_alloc_bytes", "Bytes of the heap in use.", strconv.FormatUint(memory.HeapAlloc, 10))
	gauge("go_memstats_sys_bytes", "Bytes taken from the system.", strconv.FormatUint(memory.Sys, 10))
	counter("go_gc_cycles_total", "Garbage collections.", strconv.FormatUint(uint64(memory.NumGC), 10))
	gauge("process_start_time_seconds", "When the process started, in seconds since the epoch.", strconv.FormatInt(m.started.Unix(), 10))
}

// ServeMetrics serves /metrics on addr (METRICS_ADDR, e.g. 127.0.0.1:9090 or the internal
// network of the replicas) until ctx ends; addr empty serves nothing
func ServeMetrics(ctx context.Context, addr string, pool *pgxpool.Pool) {
	if addr == "" {
		return
	}
	mux := http.NewServeMux()
	mux.HandleFunc("GET /metrics", func(w http.ResponseWriter, _ *http.Request) {
		w.Header().Set("Content-Type", "text/plain; version=0.0.4; charset=utf-8")
		processMetrics.write(w, pool)
	})
	server := &http.Server{Addr: addr, Handler: mux, ReadHeaderTimeout: 5 * time.Second}
	go func() {
		slog.Info("Metrics", "addr", addr)
		if err := server.ListenAndServe(); err != nil && !errors.Is(err, http.ErrServerClosed) {
			slog.Error("Metrics stopped", "error", err)
		}
	}()
	go func() {
		<-ctx.Done()
		shutdown, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		_ = server.Shutdown(shutdown)
	}()
}
