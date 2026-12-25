#!/usr/bin/env bash
set -euo pipefail
dest=$(realpath -m "${1:?Pass an unused directory for the instrumented copy}")
mkdir "$dest"
cp core/{Directory.Build.props,global.json} "$dest/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$dest"
cd "$dest"
api=src/Decisao.Core.Api
sed -i '/^await app.RunAsync();/i app.MapGet("/__allocated", () => Results.Text(GC.GetTotalAllocatedBytes(true).ToString())).ExcludeFromDescription();' "$api/Program.cs"
grep -q __allocated "$api/Program.cs"
dotnet publish "$api" -r linux-x64 -c Release -p:EmitCompilerGeneratedFiles=true -p:NuGetAudit=false -o "$dest/out"
