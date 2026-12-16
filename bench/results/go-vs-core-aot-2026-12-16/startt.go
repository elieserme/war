// startt: runs an API binary N times; per run prints ms to the first 200 of /health/ready,
// ms of the first signin and the first GET /v1/products, and RSS after that.
package main

import (
	"bytes"
	"encoding/json"
	"flag"
	"fmt"
	"net/http"
	"os"
	"os/exec"
	"strconv"
	"strings"
	"syscall"
	"time"
)

func rssMB(pid int) float64 {
	b, _ := os.ReadFile(fmt.Sprintf("/proc/%d/status", pid))
	for _, l := range strings.Split(string(b), "\n") {
		if strings.HasPrefix(l, "VmRSS:") {
			f := strings.Fields(l)
			kb, _ := strconv.Atoi(f[1])
			return float64(kb) / 1024
		}
	}
	return 0
}

func main() {
	url := flag.String("url", "http://127.0.0.1:8080", "")
	n := flag.Int("n", 5, "")
	email := flag.String("email", "", "")
	pw := flag.String("password", "", "")
	name := flag.String("name", "", "")
	flag.Parse()
	cl := &http.Client{Timeout: 5 * time.Second}
	for i := 0; i < *n; i++ {
		cmd := exec.Command(flag.Arg(0), flag.Args()[1:]...)
		cmd.Stderr = os.Stderr
		t0 := time.Now()
		if err := cmd.Start(); err != nil {
			panic(err)
		}
		var ready time.Duration
		for {
			r, err := cl.Get(*url + "/health/ready")
			if err == nil {
				r.Body.Close()
				if r.StatusCode == 200 {
					ready = time.Since(t0)
					break
				}
			}
			if time.Since(t0) > 60*time.Second {
				panic("not ready")
			}
			time.Sleep(time.Millisecond)
		}
		rssReady := rssMB(cmd.Process.Pid)
		t1 := time.Now()
		r, err := cl.Post(*url+"/v1/auth/signin", "application/json", bytes.NewReader([]byte(fmt.Sprintf(`{"email":%q,"password":%q}`, *email, *pw))))
		if err != nil {
			panic(err)
		}
		var tok map[string]any
		json.NewDecoder(r.Body).Decode(&tok)
		r.Body.Close()
		signin := time.Since(t1)
		at, _ := tok["access_token"].(string)
		if at == "" {
			at, _ = tok["accessToken"].(string)
		}
		req, _ := http.NewRequest("GET", *url+"/v1/products?size=20", nil)
		req.Header.Set("Authorization", "Bearer "+at)
		t2 := time.Now()
		r, err = cl.Do(req)
		if err != nil {
			panic(err)
		}
		r.Body.Close()
		first := time.Since(t2)
		code := r.StatusCode
		t3 := time.Now()
		r, _ = cl.Do(req)
		r.Body.Close()
		second := time.Since(t3)
		fmt.Printf("{\"api\":%q,\"run\":%d,\"ready_ms\":%.1f,\"rss_ready_mb\":%.1f,\"signin_ms\":%.1f,\"first_products_ms\":%.1f,\"second_products_ms\":%.1f,\"products_status\":%d,\"rss_after_mb\":%.1f}\n",
			*name, i+1, ms(ready), rssReady, ms(signin), ms(first), ms(second), code, rssMB(cmd.Process.Pid))
		cmd.Process.Signal(syscall.SIGTERM)
		cmd.Wait()
		time.Sleep(500 * time.Millisecond)
	}
}

func ms(d time.Duration) float64 { return float64(d.Microseconds()) / 1000 }
