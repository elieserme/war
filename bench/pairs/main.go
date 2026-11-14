// pairs: the table of a paired run of paired.sh. For each endpoint, the ratio B/A of the
// requests per second and of the CPU per request in each pair, and the median of the pairs:
// both sides of a pair ran within seconds of each other, so the drift of the machine cancels
// in the ratio, where it would not in the absolute numbers.
//
//	pairs out.jsonl
package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"math"
	"os"
	"sort"
)

type slice struct {
	Side     string         `json:"side"`
	Pair     int            `json:"pair"`
	Endpoint string         `json:"endpoint"`
	RPS      float64        `json:"req_per_sec"`
	P50      float64        `json:"p50_ms"`
	CPU      float64        `json:"cpu_seconds_per_1000_req"`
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
	fmt.Println("| Endpoint | pairs | A req/s | B req/s | B/A req/s | range | A p50 ms | B p50 ms | B/A CPU per request |")
	fmt.Println("|---|---:|---:|---:|---:|---|---:|---:|---:|")
	logSum, endpoints := 0.0, 0
	for _, endpoint := range order {
		var ratios, cpu, aRPS, bRPS, aP50, bP50 []float64
		for k, pair := range sides {
			a, okA := pair["a"]
			b, okB := pair["b"]
			if k.endpoint != endpoint || !okA || !okB {
				continue
			}
			ratios = append(ratios, b.RPS/a.RPS)
			cpu = append(cpu, b.CPU/a.CPU)
			aRPS, bRPS = append(aRPS, a.RPS), append(bRPS, b.RPS)
			aP50, bP50 = append(aP50, a.P50), append(bP50, b.P50)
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
		fmt.Printf("| %s | %d | %.0f | %.0f | **%.2f×** | %.2f–%.2f | %.1f | %.1f | %.2f× |\n", endpoint, len(ratios),
			median(aRPS), median(bRPS), m, low, high, median(aP50), median(bP50), median(cpu))
	}
	fmt.Printf("\nGeometric mean of the medians B/A: %.2f×. Responses other than 200: %d.\n",
		math.Exp(logSum/float64(endpoints)), non200)
}
