// pairs: the table of a paired run of paired.sh. For each endpoint, the ratio B/A of the
// requests per second and of the CPU per request in each pair, and the median of the pairs:
// both sides of a pair ran within seconds of each other, so the drift of the machine cancels
// in the ratio, where it would not in the absolute numbers. The peak RSS of each side is the
// median of the peaks of its slices.
//
//	pairs out.jsonl       (B/A: B measured against A)
//	pairs out.jsonl a/b   (A/B: A measured against B)
package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"math"
	"os"
	"sort"
	"strings"
)

type slice struct {
	Side     string         `json:"side"`
	Pair     int            `json:"pair"`
	Endpoint string         `json:"endpoint"`
	RPS      float64        `json:"req_per_sec"`
	P50      float64        `json:"p50_ms"`
	CPU      float64        `json:"cpu_seconds_per_1000_req"`
	RSS      float64        `json:"rss_peak_mb"`
	Statuses map[string]int `json:"statuses"`
}

func median(v []float64) float64 {
	v = append([]float64(nil), v...)
	sort.Float64s(v)
	n := len(v)
	if n%2 == 1 {
		return v[n/2]
	}
	return (v[n/2-1] + v[n/2]) / 2
}

func main() {
	file, err := os.Open(os.Args[1])
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
	defer file.Close()
	// The side measured and the side it is measured against
	x, y := "b", "a"
	if len(os.Args) > 2 && os.Args[2] == "a/b" {
		x, y = "a", "b"
	}
	ratio := strings.ToUpper(x) + "/" + strings.ToUpper(y)
	type key struct {
		endpoint string
		pair     int
	}
	sides := map[key]map[string]slice{}
	var order []string
	seen := map[string]bool{}
	non200 := 0
	scanner := bufio.NewScanner(file)
	scanner.Buffer(make([]byte, 1<<20), 1<<20)
	for scanner.Scan() {
		var s slice
		if json.Unmarshal(scanner.Bytes(), &s) != nil || s.RPS == 0 {
			continue
		}
		for code, n := range s.Statuses {
			if code != "200" {
				non200 += n
			}
		}
		k := key{s.Endpoint, s.Pair}
		if sides[k] == nil {
			sides[k] = map[string]slice{}
		}
		sides[k][s.Side] = s
		if !seen[s.Endpoint] {
			seen[s.Endpoint] = true
			order = append(order, s.Endpoint)
		}
	}
	fmt.Printf("| Endpoint | pairs | A req/s | B req/s | %[1]s req/s | range | A p50 ms | B p50 ms | %[1]s CPU per request | A peak RSS MB | B peak RSS MB |\n", ratio)
	fmt.Println("|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|")
	logSum, endpoints := 0.0, 0
	for _, endpoint := range order {
		var ratios, cpu, aRPS, bRPS, aP50, bP50, aRSS, bRSS []float64
		for k, pair := range sides {
			a, okA := pair["a"]
			b, okB := pair["b"]
			if k.endpoint != endpoint || !okA || !okB {
				continue
			}
			measured, against := pair[x], pair[y]
			ratios = append(ratios, measured.RPS/against.RPS)
			cpu = append(cpu, measured.CPU/against.CPU)
			aRPS, bRPS = append(aRPS, a.RPS), append(bRPS, b.RPS)
			aP50, bP50 = append(aP50, a.P50), append(bP50, b.P50)
			aRSS, bRSS = append(aRSS, a.RSS), append(bRSS, b.RSS)
		}
		if len(ratios) == 0 {
			continue
		}
		low, high := ratios[0], ratios[0]
		for _, r := range ratios {
			low, high = min(low, r), max(high, r)
		}
		m := median(ratios)
		logSum += math.Log(m)
		endpoints++
		fmt.Printf("| %s | %d | %.0f | %.0f | **%.2f×** | %.2f–%.2f | %.1f | %.1f | %.2f× | %.0f | %.0f |\n", endpoint,
			len(ratios), median(aRPS), median(bRPS), m, low, high, median(aP50), median(bP50), median(cpu),
			median(aRSS), median(bRSS))
	}
	fmt.Printf("\nGeometric mean of the medians %s: %.2f×. Responses other than 200: %d.\n", ratio,
		math.Exp(logSum/float64(endpoints)), non200)
}
