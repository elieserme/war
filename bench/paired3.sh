#!/bin/bash
# paired3.sh: three builds of the API in rounds of slices, as paired.sh with three sides. Each
# round runs one SLICE of each, in one of the six orders of the three, every order once in six
# rounds, so a machine whose speed drifts favours none of them.
#
#   A_URL=... A_PID=... B_URL=... B_PID=... C_URL=... C_PID=... \
#   EMAIL=dono.bench@demo.decisao.net PASSWORD=benchdemo1 ./paired3.sh out.jsonl
#
# Optional: EPS (comma-separated endpoints of load2), ROUNDS (6), SLICE (3s), C (8).
set -eu
out=$1
L=${L:-$(dirname "$0")/load2/load2}
EPS=${EPS:-health,signin,openapi,products,search,product,categories,partners,sales,titles,cash,dashboard,chart,reports,service-orders}
ROUNDS=${ROUNDS:-6}
ORDERS=(abc bca cab acb cba bac)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
: >"$out"
slice() { # side endpoint round
	local url pid
	case $1 in
	a) url=$A_URL pid=$A_PID ;;
	b) url=$B_URL pid=$B_PID ;;
	c) url=$C_URL pid=$C_PID ;;
	esac
	rm -f "$work/s.jsonl"
	"$L" -url="$url" -pid="$pid" -email="$EMAIL" -password="$PASSWORD" -time="${SLICE:-3s}" -c="${C:-8}" \
		-endpoints="$2" -out="$work/s.jsonl" >/dev/null 2>>"$work/stderr.txt"
	sed "s/^{/{\"side\":\"$1\",\"pair\":$3,/" "$work/s.jsonl" >>"$out"
}
for ep in ${EPS//,/ }; do
	for k in $(seq 1 "$ROUNDS"); do
		order=${ORDERS[$(((k - 1) % 6))]}
		for i in 0 1 2; do
			slice "${order:$i:1}" "$ep" "$k"
		done
	done
	echo "$(date +%T) $ep done"
done
if [ -s "$work/stderr.txt" ]; then
	cp "$work/stderr.txt" "${out%.jsonl}.stderr.txt"
fi
