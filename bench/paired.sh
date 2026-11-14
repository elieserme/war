#!/bin/bash
# paired.sh: two builds of the API compared in paired slices, robust to a machine whose speed
# drifts (a laptop changes its clock by 3x within a minute). For each endpoint, PAIRS pairs of
# SLICE-long runs, one of each build, the order flipped every pair; pairs/ takes the median of
# the ratios B/A of each pair.
#
#   A_URL=http://localhost:8080 A_PID=1234 B_URL=http://localhost:8082 B_PID=5678 \
#   EMAIL=dono.bench@demo.decisao.net PASSWORD=benchdemo1 ./paired.sh out.jsonl
#
# Optional: EPS (comma-separated endpoints of load2), PAIRS (6), SLICE (3s), C (8).
set -eu
out=$1
L=${L:-$(dirname "$0")/load2/load2}
EPS=${EPS:-health,signin,openapi,products,search,product,categories,partners,sales,titles,cash,dashboard,chart,reports,service-orders}
PAIRS=${PAIRS:-6}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
: >"$out"
slice() { # side url pid endpoint pair
	# load2 appends to -out: a file of its own for each slice
	rm -f "$work/s.jsonl"
	"$L" -url="$2" -pid="$3" -email="$EMAIL" -password="$PASSWORD" -time="${SLICE:-3s}" -c="${C:-8}" \
		-endpoints="$4" -out="$work/s.jsonl" >/dev/null 2>>"$work/stderr.txt"
	# One line per slice, with where it belongs
	sed "s/^{/{\"side\":\"$1\",\"pair\":$5,/" "$work/s.jsonl" >>"$out"
}
for ep in ${EPS//,/ }; do
	for k in $(seq 1 "$PAIRS"); do
		if [ $((k % 2)) = 1 ]; then
			slice a "$A_URL" "$A_PID" "$ep" "$k"
			slice b "$B_URL" "$B_PID" "$ep" "$k"
		else
			slice b "$B_URL" "$B_PID" "$ep" "$k"
			slice a "$A_URL" "$A_PID" "$ep" "$k"
		fi
	done
	echo "$(date +%T) $ep done"
done
# What the client logged (an unsolicited response, a refused connection)
if [ -s "$work/stderr.txt" ]; then
	cp "$work/stderr.txt" "${out%.jsonl}.stderr.txt"
fi
