# Generates Winamplay's app icon (original design: dark retro tile, green play symbol,
# spectrum-analyzer bars with peak caps) as a multi-size .ico plus a PNG for the title bar.
# Usage:  .\tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$assets = Join-Path $PSScriptRoot '..\Winamplay\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function C([string]$hex) { [System.Windows.Media.ColorConverter]::ConvertFromString($hex) }
function Brush([string]$hex) { $b = New-Object System.Windows.Media.SolidColorBrush (C $hex); $b.Freeze(); $b }
function VGrad([string]$top, [string]$bottom) {
    $g = New-Object System.Windows.Media.LinearGradientBrush (C $top), (C $bottom), 90
    $g.Freeze(); $g
}
function Geo([double[]]$pts) {
    $sg = New-Object System.Windows.Media.StreamGeometry
    $ctx = $sg.Open()
    $ctx.BeginFigure((New-Object System.Windows.Point $pts[0], $pts[1]), $true, $true)
    for ($i = 2; $i -lt $pts.Length; $i += 2) {
        $ctx.LineTo((New-Object System.Windows.Point $pts[$i], $pts[$i + 1]), $true, $false)
    }
    $ctx.Close(); $sg.Freeze(); $sg
}

# Renders the icon at $size px. Drawing is done on a 256x256 canvas and scaled.
function Render-Icon([int]$size) {
    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $s = $size / 256.0
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform $s, $s))

    $small = $size -le 24
    $inset = if ($small) { 4 } else { 10 }
    $radius = if ($small) { 40 } else { 52 }
    $tile = New-Object System.Windows.Rect $inset, $inset, (256 - 2 * $inset), (256 - 2 * $inset)

    # Tile: dark brushed-metal gradient with a thin light rim and inner LCD panel
    $rim = New-Object System.Windows.Media.Pen (Brush '#5A5F6B'), ($(if ($small) { 10 } else { 6 }))
    $dc.DrawRoundedRectangle((VGrad '#3A3E48' '#121318'), $rim, $tile, $radius, $radius)
    if (-not $small) {
        $lcd = New-Object System.Windows.Rect 36, 36, 184, 184
        $dc.DrawRoundedRectangle((VGrad '#07120B' '#0B0C10'), (New-Object System.Windows.Media.Pen (Brush '#1E2A22'), 4), $lcd, 22, 22)
    }

    $green = VGrad '#9DFFB5' '#1FB650'
    $glow = New-Object System.Windows.Media.Pen (Brush '#4CFF7A'), 0

    if ($small) {
        # Simplified: a big play triangle that stays crisp at 16/24 px
        $dc.DrawGeometry($green, $null, (Geo @(78, 52, 78, 204, 206, 128)))
    }
    else {
        # Play triangle (left) + 3 spectrum bars with peak caps (right)
        $dc.DrawGeometry($green, $glow, (Geo @(60, 72, 60, 184, 150, 128)))
        $baseY = 184
        $bars = @(@(160, 70), @(181, 108), @(202, 84))   # x, height
        foreach ($b in $bars) {
            $x = $b[0]; $h = $b[1]
            $dc.DrawRectangle($green, $null, (New-Object System.Windows.Rect $x, ($baseY - $h), 15, $h))
            $dc.DrawRectangle((Brush '#FFC233'), $null, (New-Object System.Windows.Rect $x, ($baseY - $h - 14), 15, 7))
        }
    }

    $dc.Pop()
    $dc.Close()
    $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    return , $ms.ToArray()
}

# Multi-size ICO with PNG-compressed frames (supported by Windows Vista and later)
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = foreach ($sz in $sizes) { , (Render-Icon $sz) }

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $frames[$i].Length
    $w.Write([byte]($sz % 256)); $w.Write([byte]($sz % 256))   # 0 means 256
    $w.Write([byte]0); $w.Write([byte]0)                       # palette, reserved
    $w.Write([uint16]1); $w.Write([uint16]32)                  # planes, bpp
    $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($f in $frames) { $w.Write([byte[]]$f) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets 'Winamplay.ico'), $out.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $assets 'icon.png'), (Render-Icon 64))
[System.IO.File]::WriteAllBytes((Join-Path $assets 'icon-256.png'), (Render-Icon 256))
Get-ChildItem $assets | Select-Object Name, Length
