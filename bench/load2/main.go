package main

import (
	"bytes"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"net/http"
	"os"
	"runtime"
	"sort"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"
	"unsafe"
)

var (
	url        = flag.String("url", "", "base URL of the API")
	pid        = flag.Int("pid", 0, "PID of the API process for CPU/RAM measurement")
	endpoints  = flag.String("endpoints", "", "comma-separated endpoint names")
	timeEach   = flag.Duration("time", 10*time.Second, "time per endpoint")
	workersInt = flag.Int("c", 8, "concurrency")
	email      = flag.String("email", "", "signin email")
	password   = flag.String("password", "", "signin password")
	out        = flag.String("out", "", "output JSONL file")
)

var scenarios = map[string]func(map[string]string) (method, path string, body []byte){
	"health":         func(map[string]string) (string, string, []byte) { return "GET", "/health", nil },
	"signin":         func(map[string]string) (string, string, []byte) { return "POST", "/v1/auth/signin", []byte(fmt.Sprintf(`{"email":%q,"password":%q}`, *email, *password)) },
	"products":       func(map[string]string) (string, string, []byte) { return "GET", "/v1/products?size=20", nil },
	"search":         func(map[string]string) (string, string, []byte) { return "GET", "/v1/products?q=pro&size=20", nil },
	"product":        func(ids map[string]string) (string, string, []byte) { return "GET", "/v1/products/" + ids["product"], nil },
	"categories":     func(map[string]string) (string, string, []byte) { return "GET", "/v1/product-categories?size=20", nil },
	"partners":       func(map[string]string) (string, string, []byte) { return "GET", "/v1/partners?size=20", nil },
	"sales":          func(map[string]string) (string, string, []byte) { return "GET", "/v1/sales-orders?size=20", nil },
	"titles":         func(map[string]string) (string, string, []byte) { return "GET", "/v1/financial-titles?size=20", nil },
	"cash":           func(map[string]string) (string, string, []byte) { return "GET", "/v1/cash-sessions?size=20", nil },
	"dashboard":      func(map[string]string) (string, string, []byte) { return "GET", "/v1/dashboard/summary", nil },
	"chart":          func(map[string]string) (string, string, []byte) { return "GET", "/v1/dashboard/sales-chart", nil },
	"reports":        func(map[string]string) (string, string, []byte) { return "GET", "/v1/reports", nil },
	"service-orders": func(map[string]string) (string, string, []byte) { return "GET", "/v1/service-orders?size=20", nil },
	"openapi":        func(map[string]string) (string, string, []byte) { return "GET", "/openapi/v1.json", nil },
}

type result struct {
	Endpoint      string            `json:"endpoint"`
	URL           string            `json:"url"`
	Seconds       float64           `json:"seconds"`
	Requests      int64             `json:"requests"`
	ReqPerSec     float64           `json:"req_per_sec"`
	Statuses      map[string]int64  `json:"statuses"`
	P50Ms         float64           `json:"p50_ms"`
	P95Ms         float64           `json:"p95_ms"`
	P99Ms         float64           `json:"p99_ms"`
	MeanMs        float64           `json:"mean_ms"`
	BytesPerReq   int               `json:"bytes_per_req"`
	CpuSeconds    float64           `json:"cpu_seconds"`
	CpuPercent    float64           `json:"cpu_percent"`
	CpuPer1000    float64           `json:"cpu_seconds_per_1000_req"`
	RssStartMb    float64           `json:"rss_start_mb"`
	RssEndMb      float64           `json:"rss_end_mb"`
	RssPeakMb     float64           `json:"rss_peak_mb"`
}

func bump(m *sync.Map, k string) {
	v, _ := m.LoadOrStore(k, new(int64))
	atomic.AddInt64(v.(*int64), 1)
}

// cpuSecondsOf returns the process CPU time (user plus system) in seconds: on Linux
// from /proc/<pid>/stat in jiffies (USER_HZ=100), on Windows from GetProcessTimes.
func cpuSecondsOf(pid int) float64 {
	if runtime.GOOS == "windows" {
		return cpuWindows(pid)
	}
	b, err := os.ReadFile(fmt.Sprintf("/proc/%d/stat", pid))
	if err != nil {
		return -1
	}
	parts := strings.Fields(string(b))
	if len(parts) < 15 {
		return -1
	}
	utime, _ := strconv.ParseFloat(parts[13], 64)
	stime, _ := strconv.ParseFloat(parts[14], 64)
	return (utime + stime) / 100
}

func rssKB(pid int) int64 {
	if runtime.GOOS == "windows" {
		return rssWindows(pid)
	}
	b, err := os.ReadFile(fmt.Sprintf("/proc/%d/statm", pid))
	if err != nil {
		return 0
	}
	parts := strings.Fields(string(b))
	if len(parts) < 2 {
		return 0
	}
	pages, _ := strconv.ParseInt(parts[1], 10, 64)
	return pages * int64(os.Getpagesize()) / 1024
}

var (
	modkernel32             = syscall.NewLazyDLL("kernel32.dll")
	modpsapi                = syscall.NewLazyDLL("psapi.dll")
	procOpenProcess         = modkernel32.NewProc("OpenProcess")
	procCloseHandle         = modkernel32.NewProc("CloseHandle")
	procGetProcessTimes     = modkernel32.NewProc("GetProcessTimes")
	procGetProcessMemoryInfo = modpsapi.NewProc("GetProcessMemoryInfo")
)

const processQueryLimitedInformation = 0x1000

type winFiletime struct{ LowDateTime, HighDateTime uint32 }

func (f winFiletime) seconds() float64 {
	nsec := int64(f.HighDateTime)<<32 | int64(f.LowDateTime)
	return float64(nsec) / 1e7
}

func openForQuery(pid int) uintptr {
	h, _, _ := procOpenProcess.Call(processQueryLimitedInformation, 0, uintptr(pid))
	return h
}

func cpuWindows(pid int) float64 {
	h := openForQuery(pid)
	if h == 0 {
		return -1
	}
	defer procCloseHandle.Call(h)
	var creation, exit, kernel, user winFiletime
	r, _, _ := procGetProcessTimes.Call(h,
		uintptr(unsafe.Pointer(&creation)), uintptr(unsafe.Pointer(&exit)),
		uintptr(unsafe.Pointer(&kernel)), uintptr(unsafe.Pointer(&user)))
	if r == 0 {
		return -1
	}
	return kernel.seconds() + user.seconds()
}

type memCounters struct {
	cb                          uint32
	PageFaultCount              uint32
	PeakWorkingSetSize          uintptr
	WorkingSetSize              uintptr
	QuotaPeakPagedPoolUsage     uintptr
	QuotaPagedPoolUsage         uintptr
	QuotaPeakNonPagedPoolUsage  uintptr
	QuotaNonPagedPoolUsage      uintptr
	PagefileUsage               uintptr
	PeakPagefileUsage           uintptr
}

func rssWindows(pid int) int64 {
	h := openForQuery(pid)
	if h == 0 {
		return 0
	}
	defer procCloseHandle.Call(h)
	var mc memCounters
	mc.cb = uint32(unsafe.Sizeof(mc))
	r, _, _ := procGetProcessMemoryInfo.Call(h, uintptr(unsafe.Pointer(&mc)), uintptr(mc.cb))
	if r == 0 {
		return 0
	}
	return int64(mc.WorkingSetSize) / 1024
}

func main() {
	flag.Parse()

	if *url == "" || *endpoints == "" {
		fmt.Fprintf(os.Stderr, "Usage: load2 -url=http://host -pid=PID -endpoints=ep1,ep2 -time=10s -c=8\n")
		os.Exit(1)
	}

	eps := strings.Split(*endpoints, ",")
	for i := range eps {
		eps[i] = strings.TrimSpace(eps[i])
	}

	base := strings.TrimSuffix(*url, "/")
	workers := *workersInt

	client := &http.Client{
		Transport: &http.Transport{
			MaxIdleConns:        workers * len(eps),
			MaxIdleConnsPerHost: workers * len(eps),
			IdleConnTimeout:     120 * time.Second,
		},
	}

	var token string
	if *email != "" && *password != "" {
		reqBody := fmt.Sprintf(`{"email":%q,"password":%q}`, *email, *password)
		req, _ := http.NewRequest("POST", base+"/v1/auth/signin", bytes.NewReader([]byte(reqBody)))
		req.Header.Set("Content-Type", "application/json")
		resp, err := client.Do(req)
		if err == nil {
			body, _ := io.ReadAll(resp.Body)
			resp.Body.Close()
			var respJSON map[string]any
			if json.Unmarshal(body, &respJSON) == nil {
				if tok, ok := respJSON["accessToken"].(string); ok {
					token = tok
				}
			}
		}
	}

	ids := map[string]string{}
	for _, ep := range eps {
		if ep == "product" {
			id, err := firstID(base, token, client, "/v1/products?size=1")
			if err != nil {
				fmt.Fprintf(os.Stderr, "products: %v\n", err)
				os.Exit(1)
			}
			ids["product"] = id
		}
	}

	var outFile *os.File
	if *out != "" {
		var err error
		outFile, err = os.OpenFile(*out, os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0644)
		if err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		defer outFile.Close()
	}

	for _, ep := range eps {
		make, ok := scenarios[ep]
		if !ok {
			fmt.Fprintf(os.Stderr, "unknown endpoint %s\n", ep)
			os.Exit(1)
		}
		method, path, body := make(ids)
		result := runEndpoint(base, token, client, ep, method, path, body, workers, *timeEach, *pid)
		outJSON, _ := json.Marshal(result)
		outFile.Write(outJSON)
		outFile.Write([]byte("\n"))
		fmt.Fprintf(os.Stderr, "%-14s %8.1f req/s  p50 %6.1f  p95 %6.1f  p99 %6.1f  cpu/1000: %.4f  RSS: %d MB\n",
			ep, result.ReqPerSec, result.P50Ms, result.P95Ms, result.P99Ms, result.CpuPer1000, int(result.RssPeakMb))
	}
}

func runEndpoint(base, token string, client *http.Client, name, method, path string, body []byte, workers int, timeEach time.Duration, pid int) result {
	target := base + path

	newRequest := func() *http.Request {
		var reader io.Reader
		if len(body) > 0 {
			reader = bytes.NewReader(body)
		}
		req, _ := http.NewRequest(method, target, reader)
		if token != "" {
			req.Header.Set("Authorization", "Bearer "+token)
		}
		if len(body) > 0 {
			// The APIs that ask for it (the Rust one answers 415 without it)
			req.Header.Set("Content-Type", "application/json")
		}
		return req
	}

	// Warmup
	if timeEach > 0 {
		stop := time.Now().Add(2 * time.Second)
		for i := 0; i < workers*20 && time.Now().Before(stop); i++ {
			res, err := client.Do(newRequest())
			if err != nil {
				break
			}
			io.Copy(io.Discard, res.Body)
			res.Body.Close()
		}
	}

	var statuses sync.Map
	var samples []uint32
	var samplesMu sync.Mutex
	var bytesTotal int64
	var started int64
	wallStart := time.Now()
	deadline := wallStart.Add(timeEach)

	cpuStart := cpuSecondsOf(pid)
	rssStart := rssKB(pid)
	rssPeak := rssStart
	stopWatch := make(chan struct{})
	var watchWg sync.WaitGroup
	if pid != 0 {
		watchWg.Add(1)
		go func() {
			defer watchWg.Done()
			tick := time.NewTicker(100 * time.Millisecond)
			defer tick.Stop()
			for {
				select {
				case <-stopWatch:
					return
				case <-tick.C:
					if kb := rssKB(pid); kb > rssPeak {
						rssPeak = kb
					}
				}
			}
		}()
	}

	var waited sync.WaitGroup
	waited.Add(workers)
	for i := 0; i < workers; i++ {
		go func() {
			defer waited.Done()
			for {
				if time.Now().After(deadline) {
					return
				}
				req := newRequest()
				start := time.Now()
				res, err := client.Do(req)
				elapsed := uint32(time.Since(start).Microseconds())
				if err != nil {
					bump(&statuses, "err")
					continue
				}
				n, _ := io.Copy(io.Discard, res.Body)
				res.Body.Close()
				atomic.AddInt64(&bytesTotal, int64(n))
				atomic.AddInt64(&started, 1)
				bump(&statuses, fmt.Sprint(res.StatusCode))
				samplesMu.Lock()
				samples = append(samples, elapsed)
				samplesMu.Unlock()
			}
		}()
	}
	time.Sleep(time.Until(deadline) + 100*time.Millisecond)
	waited.Wait()
	close(stopWatch)
	watchWg.Wait()

	cpuSeconds := cpuSecondsOf(pid) - cpuStart
	rssEnd := rssKB(pid)

	sort.Slice(samples, func(i, j int) bool { return samples[i] < samples[j] })
	n := int64(len(samples))
	if n == 0 {
		n = 1
	}
	rank := func(p float64) float64 {
		if len(samples) == 0 {
			return 0
		}
		idx := int(p * float64(len(samples)-1))
		return float64(samples[idx]) / 1000
	}
	var sum uint64
	for _, v := range samples {
		sum += uint64(v)
	}

	statusCodes := make(map[string]int64)
	statuses.Range(func(k, v any) bool {
		statusCodes[k.(string)] = atomic.LoadInt64(v.(*int64))
		return true
	})

	wallSeconds := time.Since(wallStart).Seconds()

	return result{
		Endpoint:      name,
		URL:           path,
		Seconds:       wallSeconds,
		Requests:      started,
		ReqPerSec:     float64(started) / wallSeconds,
		Statuses:      statusCodes,
		P50Ms:         rank(0.50),
		P95Ms:         rank(0.95),
		P99Ms:         rank(0.99),
		MeanMs:        float64(sum) / float64(n) / 1000,
		BytesPerReq:   int(float64(bytesTotal) / float64(n)),
		CpuSeconds:    cpuSeconds,
		CpuPercent:    cpuSeconds / wallSeconds * 100,
		CpuPer1000:    cpuSeconds / float64(started) * 1000,
		RssStartMb:    float64(rssStart) / 1024,
		RssEndMb:      float64(rssEnd) / 1024,
		RssPeakMb:     float64(rssPeak) / 1024,
	}
}

func firstID(base, token string, client *http.Client, list string) (string, error) {
	req, _ := http.NewRequest("GET", base+list, nil)
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	res, err := client.Do(req)
	if err != nil {
		return "", err
	}
	defer res.Body.Close()
	body, _ := io.ReadAll(res.Body)
	var items []map[string]any
	if err := json.Unmarshal(body, &items); err != nil {
		var wrapped struct {
			Items []map[string]any `json:"items"`
		}
		if err := json.Unmarshal(body, &wrapped); err != nil {
			return "", fmt.Errorf("no items")
		}
		items = wrapped.Items
	}
	if len(items) == 0 {
		return "", fmt.Errorf("no items")
	}
	id, _ := items[0]["id"].(string)
	return id, nil
}
