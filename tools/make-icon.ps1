# Generates ReduxInstaller\Resources\Icons\app.ico (multi-size, PNG-compressed frames).
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param(
    [string]$OutIco = (Join-Path $PSScriptRoot '..\ReduxInstaller\Resources\Icons\app.ico'),
    [string]$PreviewPng = ''
)

Add-Type -AssemblyName System.Drawing

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [single]($size * 0.04)
    $side = [single]($size - 2 * $pad)
    $radius = [single]($side * 0.235)
    $shape = New-RoundedRect $pad $pad $side $side $radius

    # Background: pink -> magenta -> violet
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $side, $side)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::Black, [System.Drawing.Color]::Black, 45.0)
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
    $blend.Colors = @(
        [System.Drawing.Color]::FromArgb(255, 255, 94, 148),
        [System.Drawing.Color]::FromArgb(255, 233, 30, 99),
        [System.Drawing.Color]::FromArgb(255, 124, 58, 237))
    $blend.Positions = @([single]0.0, [single]0.5, [single]1.0)
    $brush.InterpolationColors = $blend
    $g.FillPath($brush, $shape)

    # Soft highlight in the top-left corner
    $g.SetClip($shape)
    $glowRect = New-Object System.Drawing.RectangleF([single](-$size * 0.35), [single](-$size * 0.45), [single]($size * 1.1), [single]($size * 0.95))
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse($glowRect)
    $glow = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glow.CenterColor = [System.Drawing.Color]::FromArgb(90, 255, 255, 255)
    $glow.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($glow, $glowPath)
    $g.ResetClip()

    # Letter
    $family = $null
    foreach ($name in @('Segoe UI Black', 'Arial Black', 'Segoe UI')) {
        try {
            $candidate = New-Object System.Drawing.FontFamily($name)
            if ($candidate.Name -eq $name) { $family = $candidate; break }
        } catch { }
    }
    if ($null -eq $family) { $family = [System.Drawing.FontFamily]::GenericSansSerif }

    $letter = New-Object System.Drawing.Drawing2D.GraphicsPath
    $format = New-Object System.Drawing.StringFormat
    $style = [int][System.Drawing.FontStyle]::Bold
    if (-not $family.IsStyleAvailable([System.Drawing.FontStyle]::Bold)) { $style = [int][System.Drawing.FontStyle]::Regular }
    $letter.AddString('R', $family, $style, [single]100, (New-Object System.Drawing.PointF(0, 0)), $format)

    # Fit the glyph outline into the badge
    $bounds = $letter.GetBounds()
    $target = [single]($size * 0.50)
    $scale = $target / $bounds.Height
    $matrix = New-Object System.Drawing.Drawing2D.Matrix
    $offsetX = [single](($size - $bounds.Width * $scale) / 2 - $bounds.X * $scale + $size * 0.012)
    $offsetY = [single](($size - $bounds.Height * $scale) / 2 - $bounds.Y * $scale)
    $matrix.Translate($offsetX, $offsetY)
    $matrix.Scale($scale, $scale)
    $letter.Transform($matrix)

    if ($size -ge 48) {
        $shadow = $letter.Clone()
        $shadowMatrix = New-Object System.Drawing.Drawing2D.Matrix
        $shadowMatrix.Translate(0, [single]($size * 0.022))
        $shadow.Transform($shadowMatrix)
        $shadowBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(60, 60, 0, 60))
        $g.FillPath($shadowBrush, $shadow)
    }

    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPath($white, $letter)

    $g.Dispose()
    return $bmp
}

$sizes = @(256, 128, 64, 48, 32, 24, 16)
$frames = @()
foreach ($s in $sizes) {
    $bmp = New-Frame $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += , ($ms.ToArray())
    if ($s -eq 256 -and $PreviewPng) { $bmp.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

$outDir = Split-Path -Parent $OutIco
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$fs = [System.IO.File]::Create($OutIco)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim)
    $bw.Write([byte]$dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$frames[$i].Length)
    $bw.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $bw.Write($frame) }
$bw.Flush()
$fs.Close()

Write-Output "Icon written: $OutIco ($((Get-Item $OutIco).Length) bytes)"
