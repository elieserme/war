# The logos of the packages (docs/12 §11), from the icon of the app on a blue square
# (docs/branding/web-app-manifest-512x512.png). Run once on Windows when the brand changes:
#   pwsh desktop/tools/logos.ps1
# Writes packaging/windows/Assets (the tiles of the MSIX, at scale 100 and 200, and the icon of the
# taskbar by target size, read through resources.pri) and packaging/linux/decisao.png (256 px).
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$source = [System.Drawing.Image]::FromFile((Resolve-Path "$root/../docs/branding/web-app-manifest-512x512.png"))
$blue = ([System.Drawing.Bitmap]$source).GetPixel(4, 4)

function Save-Logo([string]$file, [int]$width, [int]$height, [double]$fill = 1.0, [bool]$plate = $true) {
    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    if ($plate) { $g.Clear($blue) } else { $g.Clear([System.Drawing.Color]::Transparent) }
    $side = [int]([Math]::Min($width, $height) * $fill)
    $g.DrawImage($source, [int](($width - $side) / 2), [int](($height - $side) / 2), $side, $side)
    $g.Dispose()
    $bitmap.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

$assets = "$root/packaging/windows/Assets"
New-Item -ItemType Directory -Force $assets | Out-Null
foreach ($scale in 100, 200) {
    $k = $scale / 100
    Save-Logo "$assets/StoreLogo.scale-$scale.png" (50 * $k) (50 * $k)
    Save-Logo "$assets/Square44x44Logo.scale-$scale.png" (44 * $k) (44 * $k)
    Save-Logo "$assets/Square150x150Logo.scale-$scale.png" (150 * $k) (150 * $k) 0.6
    Save-Logo "$assets/Wide310x150Logo.scale-$scale.png" (310 * $k) (150 * $k) 0.6
}
foreach ($size in 16, 24, 32, 48, 256) {
    Save-Logo "$assets/Square44x44Logo.targetsize-$size.png" $size $size
    Save-Logo "$assets/Square44x44Logo.targetsize-${size}_altform-unplated.png" $size $size
}
Save-Logo "$root/packaging/linux/decisao.png" 256 256
$source.Dispose()
