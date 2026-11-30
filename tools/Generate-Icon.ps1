$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\PipelineMonitor.Desktop\Assets'))
[IO.Directory]::CreateDirectory($assets) | Out-Null

function New-PipelineIcon([int] $size) {
    $bitmap = [Drawing.Bitmap]::new($size, $size)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.ScaleTransform($size / 64.0, $size / 64.0)
    $tile = [Drawing.Drawing2D.GraphicsPath]::new()
    $tile.AddArc(2, 2, 28, 28, 180, 90)
    $tile.AddArc(34, 2, 28, 28, 270, 90)
    $tile.AddArc(34, 34, 28, 28, 0, 90)
    $tile.AddArc(2, 34, 28, 28, 90, 90)
    $tile.CloseFigure()
    $background = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(2, 2, 60, 60),
        [Drawing.ColorTranslator]::FromHtml('#233C4A'),
        [Drawing.ColorTranslator]::FromHtml('#101B28'), 90.0)
    $outline = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#3B596A'), 1)
    $mint = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#75E8C1'))
    $dark = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#142633'))
    $connection = [Drawing.Pen]::new($mint, 3.5)
    $connection.StartCap = $connection.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $ring = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#83C9FF'), 3.5)
    $check = [Drawing.Pen]::new($dark, 2.2)
    $check.StartCap = $check.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $route = [Drawing.Drawing2D.GraphicsPath]::new()
    try {
        $graphics.FillPath($background, $tile)
        $graphics.DrawPath($outline, $tile)
        $route.AddBezier(16, 40, 25, 40, 24, 23, 32, 23)
        $route.AddBezier(32, 23, 40, 23, 39, 40, 48, 40)
        $graphics.DrawPath($connection, $route)
        $graphics.FillEllipse($mint, 10, 34, 12, 12)
        $graphics.FillEllipse($dark, 25.5, 16.5, 13, 13)
        $graphics.DrawEllipse($ring, 25.5, 16.5, 13, 13)
        $graphics.FillEllipse($mint, 41, 33, 14, 14)
        $graphics.DrawLine($check, 44.5, 40, 47, 42.5)
        $graphics.DrawLine($check, 47, 42.5, 51.5, 37.5)
    }
    finally {
        $graphics.Dispose()
        $tile.Dispose()
        $background.Dispose()
        $outline.Dispose()
        $mint.Dispose()
        $dark.Dispose()
        $connection.Dispose()
        $ring.Dispose()
        $check.Dispose()
        $route.Dispose()
    }
    return $bitmap
}

$images = @(foreach ($size in @(16, 24, 32, 48, 64, 256)) {
    $bitmap = New-PipelineIcon $size
    $stream = [IO.MemoryStream]::new()
    try {
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
    }
    finally {
        $bitmap.Dispose()
        $stream.Dispose()
    }
})

[IO.File]::WriteAllBytes((Join-Path $assets 'PipelineMonitor.png'), $images[-1].Bytes)
$output = [IO.File]::Create((Join-Path $assets 'PipelineMonitor.ico'))
$writer = [IO.BinaryWriter]::new($output)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($image in $images) {
        $dimension = if ($image.Size -eq 256) { 0 } else { $image.Size }
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$image.Bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $image.Bytes.Length
    }
    foreach ($image in $images) {
        $writer.Write([byte[]]$image.Bytes)
    }
}
finally {
    $writer.Dispose()
}
