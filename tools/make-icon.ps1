# Generates kadr.ico (16 to 256 px) : blue viewfinder with a white dot.
# Every size sits on a dark rounded tile, readable on light and dark backgrounds.
param([string]$Out = (Join-Path $PSScriptRoot '..\kadr.ico'))

Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$accent = [Drawing.Color]::FromArgb(255, 0x3D, 0x7B, 0xFF)
$images = @()

foreach ($s in $sizes) {
    $u = $s / 32.0
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([Drawing.Color]::Transparent)

    if ($s -ge 16) {
        # Rounded tile
        $r = 7.0 * $u; $m = 0.5
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $w = $s - 2 * $m
        $path.AddArc($m, $m, 2 * $r, 2 * $r, 180, 90)
        $path.AddArc($m + $w - 2 * $r, $m, 2 * $r, 2 * $r, 270, 90)
        $path.AddArc($m + $w - 2 * $r, $m + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
        $path.AddArc($m, $m + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
        $path.CloseFigure()
        $fill = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 0x15, 0x18, 0x1E))
        $g.FillPath($fill, $path)
        $border = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(255, 0x2E, 0x34, 0x40)), ([Math]::Max(1.0, $u))
        $g.DrawPath($border, $path)
        $a = 8.0 * $u; $b = 24.0 * $u; $len = 5.5 * $u; $pw = 3.0 * $u; $dot = 2.7 * $u
    } else {
        $a = 4.0 * $u; $b = 28.0 * $u; $len = 9.0 * $u; $pw = 4.5 * $u; $dot = 3.5 * $u
    }

    $pen = New-Object Drawing.Pen $accent, $pw
    $pen.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $P = { param($x, $y) New-Object Drawing.PointF ([single]$x), ([single]$y) }
    $g.DrawLines($pen, [Drawing.PointF[]]@((& $P $a ($a + $len)), (& $P $a $a), (& $P ($a + $len) $a)))
    $g.DrawLines($pen, [Drawing.PointF[]]@((& $P ($b - $len) $a), (& $P $b $a), (& $P $b ($a + $len))))
    $g.DrawLines($pen, [Drawing.PointF[]]@((& $P $b ($b - $len)), (& $P $b $b), (& $P ($b - $len) $b)))
    $g.DrawLines($pen, [Drawing.PointF[]]@((& $P ($a + $len) $b), (& $P $a $b), (& $P $a ($b - $len))))
    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
    $c = 16.0 * $u
    $g.FillEllipse($white, [single]($c - $dot), [single]($c - $dot), [single](2 * $dot), [single](2 * $dot))
    $g.Dispose()

    $ms = New-Object IO.MemoryStream
    if ($s -ge 256) {
        # 256 px: PNG entry (standard)
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Smaller sizes: classic 32-bit DIB entry, readable by every Windows component
        $rect = New-Object Drawing.Rectangle 0, 0, $s, $s
        $bd = $bmp.LockBits($rect, [Drawing.Imaging.ImageLockMode]::ReadOnly, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $px = New-Object byte[] ($bd.Stride * $s)
        [Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $px, 0, $px.Length)
        $bmp.UnlockBits($bd)
        $bw = New-Object IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $bw.Write([UInt32]0); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $s - 1; $y -ge 0; $y--) { $bw.Write($px, $y * $bd.Stride, $s * 4) }
        $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write((New-Object byte[] ($maskRow * $s)))
        $bw.Flush()
    }
    $bmp.Dispose()
    $images += , @($s, $ms.ToArray())
}

# ICO file: header, directory, then PNG images
$fs = [IO.File]::Create([IO.Path]::GetFullPath($Out))
$w = New-Object IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $s = $img[0]; $data = $img[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($img in $images) { $w.Write([byte[]]$img[1]) }
$w.Dispose()
"kadr.ico : $($images.Count) tailles, $((Get-Item $Out).Length) octets"
