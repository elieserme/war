#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
dest=$(realpath -m "${1:?Pass an unused directory outside core/src}")
mkdir "$dest"
cp core/{Directory.Build.props,global.json} "$dest/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$dest"
case ${2:-timing} in
    cpu|sync|sequential|scope-before) patch -d "$dest" -p0 < bench/rls/sync/company/scope/before.patch ;;
esac
if [[ ${2:-timing} == sync || ${2:-timing} == sequential ]]; then
    patch -d "$dest" -p0 < bench/rls/sync/batch/before.patch
fi
case ${2:-timing} in
    sequential|scope-before) ;;
    cpu) patch -d "$dest" -p0 < bench/rls/sync/company/cpu/trace.patch ;;
    timing|membership|sync) patch -d "$dest" -p0 < "bench/rls/${2:-timing}/trace.patch" ;;
    *) exit 2 ;;
esac
cd "$dest"
dotnet publish src/Decisao.Core.Api -r linux-x64 -c Release -p:NuGetAudit=false -o "$dest/out"
