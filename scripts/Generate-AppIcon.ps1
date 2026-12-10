$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetDirectory = Join-Path $PSScriptRoot '../src/SplitPersonality/Assets'
[IO.Directory]::CreateDirectory($assetDirectory) | Out-Null

# Vector geometry rendered at 4x resolution, then downsampled for each Windows icon size.
$canvas = [Drawing.Bitmap]::new(1024, 1024)
$graphics = [Drawing.Graphics]::FromImage($canvas)
$graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.Clear([Drawing.Color]::Transparent)
$graphics.ScaleTransform(4, 4)

function Fill-RoundedRect($color, [single]$x, [single]$y, [single]$width, [single]$height, [single]$radius) {
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = 2 * $radius
    $path.AddArc($x, $y, $diameter, $diameter, 180, 90)
    $path.AddArc(($x + $width - $diameter), $y, $diameter, $diameter, 270, 90)
    $path.AddArc(($x + $width - $diameter), ($y + $height - $diameter), $diameter, $diameter, 0, 90)
    $path.AddArc($x, ($y + $height - $diameter), $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($color))
    $graphics.FillPath($brush, $path)
    $brush.Dispose()
    $path.Dispose()
}

# A two-panel window with two moods: the left half is cheerful, the right half isn't.
Fill-RoundedRect '#3A3D4D' 16 28 224 200 30
Fill-RoundedRect '#4FC3B0' 28 58 96 158 16
Fill-RoundedRect '#B48CF2' 132 58 96 158 16
# Title bar dots.
Fill-RoundedRect '#FF7A85' 30 38 12 12 6
Fill-RoundedRect '#F2C14E' 48 38 12 12 6
# File rows in each panel.
foreach ($y in @(76, 94)) {
    Fill-RoundedRect '#E9FFFA' 40 $y 70 9 4.5
    Fill-RoundedRect '#F6EEFF' 144 $y 70 9 4.5
}
$face = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#23252F'), 7)
$face.StartCap = $face.EndCap = [Drawing.Drawing2D.LineCap]::Round
# Left: round eyes and a grin.
Fill-RoundedRect '#23252F' 52 132 14 16 7
Fill-RoundedRect '#23252F' 86 132 14 16 7
$graphics.DrawBezier($face, 50, 172, 62, 192, 90, 192, 102, 172)
# Right: flat, narrowed eyes, one brow down, and a frown.
$graphics.DrawLine($face, 152, 140, 168, 140)
$graphics.DrawLine($face, 188, 140, 204, 140)
$graphics.DrawLine($face, 186, 124, 206, 132)
$graphics.DrawBezier($face, 156, 190, 168, 174, 192, 174, 204, 190)
$face.Dispose()
$graphics.Dispose()

$sizes = @(16, 20, 24, 28, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256)
$frames = @()
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size, $size)
    $g = [Drawing.Graphics]::FromImage($bitmap)
    $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.DrawImage($canvas, [Drawing.Rectangle]::new(0, 0, $size, $size))
    $stream = [IO.MemoryStream]::new()
    $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
    $frames += ,$stream.ToArray()
    if ($size -eq 256) { $bitmap.Save((Join-Path $assetDirectory 'SplitPersonality.png'), [Drawing.Imaging.ImageFormat]::Png) }
    $stream.Dispose(); $g.Dispose(); $bitmap.Dispose()
}
$canvas.Dispose()

$file = [IO.File]::Create((Join-Path $assetDirectory 'SplitPersonality.ico'))
$writer = [IO.BinaryWriter]::new($file)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
$writer.Dispose()
Write-Output 'Generated SplitPersonality.png and SplitPersonality.ico (16–256px).'
