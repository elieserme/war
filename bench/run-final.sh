#!/bin/bash
# run-final.sh: Go (fiber, no RLS) vs Rust (no RLS), with the earlier builds as reference
set -u
cd /tmp/opencode/bench
L=./bench/load2/load2
EPS=health,signin,openapi,products,search,product,categories,partners,sales,titles,cash,dashboard,chart,reports,service-orders
T="-email=dono.demo4973000170@demo.decisao.net -password=benchdemo1 -time=10s -c=8"
PID_GO=$(pgrep -x api-fiber-norls | head -1)
PID_RUST_NEW=$(pgrep -x decisao-core | tail -1)
PID_RUST_OLD=$(pgrep -x decisao-core | head -1)
PID_GO_OLD=$(pgrep -x api-huma | head -1)
echo "go new=$PID_GO  rust new=$PID_RUST_NEW  rust old=$PID_RUST_OLD  go old=$PID_GO_OLD"

run () { # $1 = label $2 = url $3 = pid
  label=$1; url=$2; pid=$3
  $L -url=$url -pid=$pid -endpoints=$EPS $T -out=results-final-$label.jsonl >stdout-final-$label.txt 2>stderr-final-$label.txt
  echo "round $label done"
}

for i in 1 2 3 4; do
  run go-new-r$i   http://localhost:8082 "$PID_GO"
  run rust-new-r$i http://localhost:8083 "$PID_RUST_NEW"
  run go-old-r$i   http://localhost:8080 "$PID_GO_OLD"
  run rust-old-r$i http://localhost:8081 "$PID_RUST_OLD"
done
echo ALL DONE
