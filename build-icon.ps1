$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
# Package the original transparent artwork at each common Windows icon size.
# Keep the PNG unchanged, including its provenance and transparent corners.
$artwork=[Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'assets\app.png'))
try {
    if ($artwork.Width -ne $artwork.Height -or $artwork.Width -lt 256) { throw 'Expected a square PNG of at least 256 px' }
    $frames = foreach ($size in @(16,20,24,28,32,36,40,48,56,64,72,80,96,128,192,256)) {
        $bitmap=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics=[Drawing.Graphics]::FromImage($bitmap)
        $memory=[IO.MemoryStream]::new()
        try {
            $graphics.CompositingMode=[Drawing.Drawing2D.CompositingMode]::SourceCopy
            $graphics.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $graphics.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.DrawImage($artwork,[Drawing.Rectangle]::new(0,0,$size,$size),0,0,$artwork.Width,$artwork.Height,[Drawing.GraphicsUnit]::Pixel)
            $bitmap.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
            @{ Size=$size; Bytes=$memory.ToArray() }
        } finally { $memory.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
    }
} finally { $artwork.Dispose() }
$file = [IO.File]::Create((Join-Path $PSScriptRoot 'assets\app.ico')); $writer = [IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $dimension = if ($frame.Size -eq 256) { 0 } else { $frame.Size }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$frame.Bytes.Length); $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
} finally { $writer.Dispose(); $file.Dispose() }
