#!/bin/bash
# run-3way.sh: Go (fiber, no RLS) vs Go (huma) vs Rust, alternating rounds, with CPU/RAM
set -u
cd /tmp/opencode/bench
L=./bench/load2/load2
EPS=health,signin,openapi,products,search,product,categories,partners,sales,titles,cash,dashboard,chart,reports,service-orders
T="-email=dono.demo4973000170@demo.decisao.net -password=benchdemo1 -time=10s -c=8"
PID_NEW=$(pgrep -x api-fiber-norls | head -1)
PID_OLD=$(pgrep -x api-huma | head -1)
PID_RUST=$(pgrep -x decisao-core | head -1)
echo "new(go fiber no rls) PID=$PID_NEW  old(go huma) PID=$PID_OLD  rust PID=$PID_RUST"

run () { # $1 = label $2 = url $3 = pid
  label=$1; url=$2; pid=$3
  $L -url=$url -pid=$pid -endpoints=$EPS $T -out=results-3way-$label.jsonl >stdout-3way-$label.txt 2>stderr-3way-$label.txt
  echo "round $label done"
}

for i in 1 2 3 4; do
  run new-r$i  http://localhost:8082 "$PID_NEW"
  run old-r$i  http://localhost:8080 "$PID_OLD"
  run rust-r$i http://localhost:8081 "$PID_RUST"
done
echo ALL DONE
