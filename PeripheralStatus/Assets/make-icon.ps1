# Draws the app icon (rounded tile, battery with charge level and a bolt) at every size Windows uses
# and packs them into app.ico. Run: powershell -ExecutionPolicy Bypass -File make-icon.ps1
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot 'app.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 256.0

    # Tile: deep blue-to-teal gradient
    $tile = New-RoundRect (8*$u) (8*$u) (240*$u) (240*$u) (56*$u)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 30, 58, 138)), ([System.Drawing.Color]::FromArgb(255, 13, 148, 136)), 45.0
    $g.FillPath($grad, $tile)

    # Battery body (horizontal), white outline
    $bx = 44*$u; $by = 82*$u; $bw = 152*$u; $bh = 92*$u
    $penW = [Math]::Max(1.5, 14*$u)
    $body = New-RoundRect $bx $by $bw $bh (18*$u)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $penW
    $g.DrawPath($pen, $body)
    # Cap
    $cap = New-RoundRect (200*$u) (108*$u) (18*$u) (40*$u) (6*$u)
    $g.FillPath([System.Drawing.Brushes]::White, $cap)

    # Charge fill (green, about 70%)
    $inset = $penW / 2 + 10*$u
    $fx = $bx + $inset; $fy = $by + $inset; $fh = $bh - 2*$inset; $fwMax = $bw - 2*$inset
    $fill = New-RoundRect $fx $fy ($fwMax * 0.72) $fh (8*$u)
    $green = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 74, 222, 128))
    $g.FillPath($green, $fill)

    # Lightning bolt over the battery (yellow with dark edge), skipped at 16 px where it turns to mush
    if ($s -ge 24) {
        $pts = @(
            (New-Object System.Drawing.PointF (132*$u), (52*$u)),
            (New-Object System.Drawing.PointF (88*$u), (138*$u)),
            (New-Object System.Drawing.PointF (122*$u), (138*$u)),
            (New-Object System.Drawing.PointF (108*$u), (204*$u)),
            (New-Object System.Drawing.PointF (160*$u), (114*$u)),
            (New-Object System.Drawing.PointF (126*$u), (114*$u))
        )
        $bolt = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 250, 204, 21))
        $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 30, 41, 59)), ([Math]::Max(1, 7*$u))
        $edge.LineJoin = 'Round'
        $g.DrawPolygon($edge, $pts)
        $g.FillPolygon($bolt, $pts)
    }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256) { $bmp.Save((Join-Path $PSScriptRoot 'app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# ICO container: header, one directory entry per size, then the PNG images
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $pngs[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $pngs) { $w.Write($data) }
$w.Close()
Write-Host "Wrote $out"
