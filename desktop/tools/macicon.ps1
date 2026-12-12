# The 1024 px icon of the Mac (packaging/macos/icon-1024.png) from packaging/macos/icon.svg, with the
# headless Edge of Windows (transparent background). Run when the brand changes:
#   pwsh desktop/tools/macicon.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
if (-not (Test-Path $edge)) { throw "Microsoft Edge not found" }
$svg = (Resolve-Path "$root/packaging/macos/icon.svg").Path
$png = Join-Path $root "packaging/macos/icon-1024.png"
$profile = Join-Path ([System.IO.Path]::GetTempPath()) ("edge-" + [guid]::NewGuid().ToString("N"))
try {
    & $edge --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 `
        --default-background-color=00000000 --window-size=1024,1024 --user-data-dir="$profile" `
        --screenshot="$png" ("file:///" + $svg.Replace('\', '/')) 2>$null | Out-Null
    $deadline = (Get-Date).AddSeconds(30)
    while (-not (Test-Path $png) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path $png)) { throw "Edge wrote no screenshot" }
    Write-Host $png
}
finally {
    Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue
}
