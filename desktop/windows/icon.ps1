param([Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# Generate the three bars used by the product mark at shell and tray sizes.
function Get-MarkPng([int]$Size) {
    $image = [Drawing.Bitmap]::new($Size, $Size)
    $graphics = [Drawing.Graphics]::FromImage($image)
    $fill = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(233,92,23))
    $pen = [Drawing.Pen]::new([Drawing.Color]::White, 4.5)
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = 'AntiAlias'
        $graphics.ScaleTransform(($Size / 36.0), ($Size / 36.0))
        $path.AddArc(0, 0, 20, 20, 180, 90)
        $path.AddArc(16, 0, 20, 20, 270, 90)
        $path.AddArc(16, 16, 20, 20, 0, 90)
        $path.AddArc(0, 16, 20, 20, 90, 90)
        $path.CloseFigure()
        $graphics.FillPath($fill, $path)
        $pen.StartCap = 'Round'
        $pen.EndCap = 'Round'
        $graphics.DrawLine($pen, 9, 18, 9, 26)
        $graphics.DrawLine($pen, 18, 9, 18, 26)
        $graphics.DrawLine($pen, 27, 14, 27, 26)
        $image.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally {
        foreach ($resource in @($stream, $path, $pen, $fill, $graphics, $image)) { $resource.Dispose() }
    }
}

$sizes = @(16, 24, 32, 48, 64, 128)
$offset = 6 + 16 * $sizes.Count
$writer = [IO.BinaryWriter]::new([IO.File]::Create($OutputFile))
$frames = @()
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    foreach ($size in $sizes) {
        $frame = Get-MarkPng $size
        $frames += ,$frame
        $writer.Write([byte[]]@($size, $size, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frame.Length)
        $writer.Write([int]$offset)
        $offset += $frame.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
} finally { $writer.Dispose() }
