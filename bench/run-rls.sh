#!/bin/bash
# run-rls.sh: the Go build with fiber v3 and no row level security against the Go build
# with echo (huma) and the row level security of the database.
#
# The two builds need different databases: the old one sets app.tenant_id per connection
# and lets the policy of the 46 company tables filter (and takes the tenant_id of the
# inserts from the default of the column), the new one filters by tenant_id itself and
# names the column. So the state of the database is switched between the rounds (bench/rls-on.sql
# and bench/rls-off.sql), and the data is the same for the two.
set -u
cd /home/elieser/Documents/war
L=bench/load2/load2
EPS=health,signin,openapi,products,search,product,categories,partners,sales,titles,cash,dashboard,chart,reports,service-orders
T="-email=dono.demo4973000170@demo.decisao.net -password=benchdemo1 -time=10s -c=8"
export PGOPTIONS="-c client_min_messages=warning"
PSQL="psql -q -h localhost -U decisao -d decisao -v ON_ERROR_STOP=1"
export PGPASSWORD=decisao
PID_NEW=$(pgrep -x api-fiber-norls | head -1)
PID_OLD=$(pgrep -x api-huma | head -1)
echo "go fiber sem RLS PID=$PID_NEW   go echo (huma) com RLS PID=$PID_OLD"

run () { # $1 = label $2 = url $3 = pid
  label=$1; url=$2; pid=$3
  $L -url=$url -pid=$pid -endpoints=$EPS $T -out=bench/results/results-rls-$label.jsonl > /dev/null 2>&1
  echo "round $label done"
}

for i in 1 2 3 4; do
  # The new build: no policy, no default
  $PSQL -f bench/rls-off.sql > /dev/null
  run fiber-norls-r$i http://localhost:8082 "$PID_NEW"
  # The old build: the policy and the default of the column
  $PSQL -f bench/rls-on.sql > /dev/null
  run echo-rls-r$i http://localhost:8080 "$PID_OLD"
done
# The database ends as the new build expects it
$PSQL -f bench/rls-off.sql > /dev/null
echo ALL DONE
