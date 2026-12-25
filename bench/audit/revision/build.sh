#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
work=$(realpath "${1:?Pass an unused build directory}")
mkdir "$work"
build=$PWD/bench/mapper/print/build.sh
for variant in previous batch; do
    root=$work/$variant-source
    mkdir -p "$root/core"
    cp core/{Directory.Build.props,global.json} "$root/core/"
    tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$root/core"
    patch --batch --fuzz=0 -p0 -d "$root/core" < "bench/audit/revision/$variant.patch"
    (cd "$root" && bash "$build" "$work/$variant")
done
bash "$build" "$work/cte"
