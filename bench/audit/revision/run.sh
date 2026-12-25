#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
previous=$(realpath "${1:?Pass the original API}")
batch=$(realpath "${2:?Pass the NpgsqlBatch API}")
cte=$(realpath "${3:?Pass the CTE API}")
dest=$(realpath "${4:?Pass an unused output directory}")
mkdir "$dest"
export BENCH_CONTROL=settlement BENCH_REVISION=1
for mode in limited shared; do
    for reverse in 0 1; do
        for comparison in previous batch; do
            reference=$previous
            if [[ $comparison == batch ]]; then reference=$batch; fi
            BENCH_REVERSE=$reverse bash bench/access/saturation/run.sh "$reference" "$cte" "$mode" \
                > "$dest/$comparison-$mode-$reverse.jsonl"
        done
    done
done
python3 bench/mapper/finance/settlement.py --revision "$dest"
