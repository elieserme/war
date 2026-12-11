# The MSIX bundle of the app (docs/12 §11), from the outputs of dotnet publish:
#
#   pwsh desktop/packaging/windows/pack.ps1 -Version 0.1.0 -Publish desktop/artifacts/publish `
#        -Identity decisao.decisao.net -Publisher "CN=..." -PublisherName "decisao.net" -Out desktop/artifacts/store
#
# -Publish holds one folder per architecture (win-x64, win-arm64). For each one: the layout (the app,
# the manifest filled in, the logos), resources.pri (the logos by scale and size) and the .msix; then
# the .msixbundle of all of them. -Pfx and -PfxPassword sign the packages (the package of the GitHub);
# without them the bundle goes unsigned (the Store signs the one it receives). -AppInstaller also
# writes decisao.appinstaller next to the bundle.
param(
    [Parameter(Mandatory)] [string]$Version,
    [Parameter(Mandatory)] [string]$Publish,
    [Parameter(Mandatory)] [string]$Identity,
    [Parameter(Mandatory)] [string]$Publisher,
    [Parameter(Mandatory)] [string]$PublisherName,
    [Parameter(Mandatory)] [string]$Out,
    [string]$Pfx = "",
    [string]$PfxPassword = "",
    [switch]$AppInstaller
)
$ErrorActionPreference = "Stop"

$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $kit) { throw "makeappx.exe not found: install the Windows SDK" }
$bin = $kit.Directory.FullName
$here = $PSScriptRoot

function Invoke-Tool([string]$tool) {
    & "$bin\$tool" @args
    if ($LASTEXITCODE -ne 0) { throw "$tool failed ($LASTEXITCODE)" }
}

function Set-Fields([string]$text, [string]$arch) {
    $text.Replace("{IDENTITY}", $Identity).Replace("{PUBLISHER}", [System.Security.SecurityElement]::Escape($Publisher)).
        Replace("{PUBLISHER_NAME}", [System.Security.SecurityElement]::Escape($PublisherName)).
        Replace("{VERSION}", $Version).Replace("{ARCH}", $arch)
}

New-Item -ItemType Directory -Force $Out | Out-Null
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("decisao-msix-" + [guid]::NewGuid().ToString("N"))
$packages = Join-Path $work "packages"
New-Item -ItemType Directory -Force $packages | Out-Null
try {
    foreach ($rid in "win-x64", "win-arm64") {
        $source = Join-Path $Publish $rid
        if (-not (Test-Path $source)) { continue }
        $arch = $rid.Substring(4)
        $layout = Join-Path $work $rid
        Copy-Item $source $layout -Recurse
        Copy-Item "$here\Assets" "$layout\Assets" -Recurse
        Set-Content "$layout\AppxManifest.xml" (Set-Fields (Get-Content "$here\Package.appxmanifest" -Raw) $arch) -Encoding utf8NoBOM
        # The logos by scale and target size are found through resources.pri
        Push-Location $layout
        try {
            Invoke-Tool makepri.exe createconfig /cf "$work\priconfig-$arch.xml" /dq pt-BR /pv 10.0.0 /o
            Invoke-Tool makepri.exe new /pr $layout /cf "$work\priconfig-$arch.xml" /mn "$layout\AppxManifest.xml" /of "$layout\resources.pri" /o
        }
        finally { Pop-Location }
        $msix = Join-Path $packages "decisao-$Version-$arch.msix"
        Invoke-Tool makeappx.exe pack /d $layout /p $msix /o
        if ($Pfx) { Invoke-Tool signtool.exe sign /fd SHA256 /f $Pfx /p $PfxPassword /tr http://timestamp.digicert.com /td SHA256 $msix }
    }
    if (-not (Get-ChildItem $packages)) { throw "no win-x64 or win-arm64 in $Publish" }
    $bundle = Join-Path $Out "decisao-$Version.msixbundle"
    Invoke-Tool makeappx.exe bundle /d $packages /p $bundle /bv "$Version.0" /o
    if ($Pfx) { Invoke-Tool signtool.exe sign /fd SHA256 /f $Pfx /p $PfxPassword /tr http://timestamp.digicert.com /td SHA256 $bundle }
    if ($AppInstaller) {
        Set-Content (Join-Path $Out "decisao.appinstaller") (Set-Fields (Get-Content "$here\decisao.appinstaller" -Raw) "") -Encoding utf8NoBOM
    }
    Write-Host "Bundle: $bundle"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
