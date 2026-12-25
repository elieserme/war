#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../../.."
old=$(realpath "${1:?Pass the previous native executable}")
new=$(realpath "${2:?Pass the current native executable}")
out=$(realpath -m "${3:?Pass a new output directory}")
mkdir "$out"
export BENCH_CONTROL=catalog-profile
for scenario in asymmetric balanced; do
    mkdir "$out/$scenario"
    export CATALOG_BALANCED=0
    if [[ $scenario == balanced ]]; then export CATALOG_BALANCED=1; fi
    for i in 1 2 3 4; do
        if [[ $i == 2 || $i == 3 ]]; then
            CATALOG_REVERSE=1 bash bench/access/saturation/run.sh "$new" "$old" shared > "$out/$scenario/run-$i.jsonl"
        else
            CATALOG_REVERSE=0 bash bench/access/saturation/run.sh "$old" "$new" shared > "$out/$scenario/run-$i.jsonl"
        fi
    done
done
python3 bench/rls/catalog/profile/summary.py "$out"
