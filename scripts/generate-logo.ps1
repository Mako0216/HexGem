Add-Type -AssemblyName System.Drawing

$outDir = Join-Path (Split-Path $PSScriptRoot -Parent) "native\HexGem\Assets"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-HaidouLogo([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.04
    $bw = $s - 2 * $pad
    $radius = $s * 0.22
    $cx = $s * 0.5
    $cy = $s * 0.5

    # 1. Deep Hextech Navy Squircle Background
    $bgPath = New-RoundedRectPath $pad $pad $bw $bw $radius
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 18, 40, 74),
        [System.Drawing.Color]::FromArgb(255, 6, 13, 27)
    )
    $g.FillPath($bgBrush, $bgPath)

    # Radial Hextech Teal Glow
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowRect = New-Object System.Drawing.RectangleF(($s * 0.12), ($s * 0.12), ($s * 0.76), ($s * 0.76))
    $glowPath.AddEllipse($glowRect)
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(120, 10, 200, 185)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 10, 200, 185))
    $g.FillPath($pgb, $glowPath)

    # Subtle Hextech Circuit Lines (4 diagonal corner traces)
    if ($size -ge 48) {
        $tracePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(70, 10, 200, 185), [Math]::Max(1.0, $s * 0.012))
        $g.DrawLine($tracePen, ($s * 0.15), ($s * 0.15), ($s * 0.27), ($s * 0.27))
        $g.DrawLine($tracePen, ($s * 0.85), ($s * 0.15), ($s * 0.73), ($s * 0.27))
        $g.DrawLine($tracePen, ($s * 0.15), ($s * 0.85), ($s * 0.27), ($s * 0.73))
        $g.DrawLine($tracePen, ($s * 0.85), ($s * 0.85), ($s * 0.73), ($s * 0.73))
        $tracePen.Dispose()
    }

    # Outer Gold Rim
    $goldGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 245, 232, 199),
        [System.Drawing.Color]::FromArgb(255, 146, 108, 48)
    )
    $borderPen = New-Object System.Drawing.Pen($goldGrad, [Math]::Max(1.5, $s * 0.036))
    $g.DrawPath($borderPen, $bgPath)

    # 2. Outer Hextech Hexagon Frame
    $hexR = $s * 0.355
    $hexPts = New-Object 'System.Drawing.PointF[]' 6
    for ($i = 0; $i -lt 6; $i++) {
        $angle = ([Math]::PI / 180.0) * (60 * $i - 90)
        $hexPts[$i] = New-Object System.Drawing.PointF(
            [float]($cx + $hexR * [Math]::Cos($angle)),
            [float]($cy + $hexR * [Math]::Sin($angle))
        )
    }
    $hexPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $hexPath.AddPolygon($hexPts)
    $hexFill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(225, 8, 18, 36))
    $g.FillPath($hexFill, $hexPath)
    $hexPen = New-Object System.Drawing.Pen($goldGrad, [Math]::Max(1.2, $s * 0.028))
    $hexPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($hexPen, $hexPath)

    # 3. Faceted Hextech Crystal (4-quadrant gem)
    $topPt    = New-Object System.Drawing.PointF($cx, ($cy - $s * 0.25))
    $rightPt  = New-Object System.Drawing.PointF(($cx + $s * 0.205), $cy)
    $bottomPt = New-Object System.Drawing.PointF($cx, ($cy + $s * 0.25))
    $leftPt   = New-Object System.Drawing.PointF(($cx - $s * 0.205), $cy)
    $centerPt = New-Object System.Drawing.PointF($cx, $cy)

    $f1 = New-Object System.Drawing.Drawing2D.GraphicsPath; $f1.AddPolygon(@($topPt, $centerPt, $leftPt))
    $f2 = New-Object System.Drawing.Drawing2D.GraphicsPath; $f2.AddPolygon(@($topPt, $rightPt, $centerPt))
    $f3 = New-Object System.Drawing.Drawing2D.GraphicsPath; $f3.AddPolygon(@($leftPt, $centerPt, $bottomPt))
    $f4 = New-Object System.Drawing.Drawing2D.GraphicsPath; $f4.AddPolygon(@($centerPt, $rightPt, $bottomPt))

    $b1 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 186, 246, 255))
    $b2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 16, 212, 196))
    $b3 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 14, 155, 224))
    $b4 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 5, 92, 148))

    $g.FillPath($b1, $f1); $g.FillPath($b2, $f2); $g.FillPath($b3, $f3); $g.FillPath($b4, $f4)

    # Gold-Ivory Outline around Crystal
    $diamondPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $diamondPath.AddPolygon(@($topPt, $rightPt, $bottomPt, $leftPt))
    $dPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(250, 245, 234, 208), [Math]::Max(1.0, $s * 0.02))
    $dPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($dPen, $diamondPath)

    # 4. Sleek Chamfered Inner Rune Core (White-Gold Inner Diamond + Subtle H-Pillars)
    $inR = $s * 0.088
    $inPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $inPath.AddPolygon(@(
        (New-Object System.Drawing.PointF($cx, ($cy - $inR * 1.18))),
        (New-Object System.Drawing.PointF(($cx + $inR), $cy)),
        (New-Object System.Drawing.PointF($cx, ($cy + $inR * 1.18))),
        (New-Object System.Drawing.PointF(($cx - $inR), $cy))
    ))
    $inFill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(235, 9, 20, 40))
    $g.FillPath($inFill, $inPath)
    $inPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 240, 230, 210), [Math]::Max(0.9, $s * 0.015))
    $g.DrawPath($inPen, $inPath)

    # Tiny luminous cyan spark at exact center
    $sparkR = [Math]::Max(1.2, $s * 0.032)
    $sparkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 103, 232, 249))
    $g.FillEllipse($sparkBrush, ($cx - $sparkR), ($cy - $sparkR), ($sparkR * 2), ($sparkR * 2))

    # Vertex Energy Nodes on Hexagon (Top & Bottom)
    if ($size -ge 32) {
        $pipR = [Math]::Max(1.4, $s * 0.022)
        $pipBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 245, 232, 199))
        foreach ($pt in @($hexPts[0], $hexPts[3])) {
            $g.FillEllipse($pipBrush, ($pt.X - $pipR), ($pt.Y - $pipR), ($pipR * 2), ($pipR * 2))
        }
        $pipBrush.Dispose()
    }

    $g.Dispose()
    $bgPath.Dispose(); $bgBrush.Dispose(); $glowPath.Dispose(); $pgb.Dispose(); $borderPen.Dispose()
    $hexPath.Dispose(); $hexFill.Dispose(); $hexPen.Dispose(); $goldGrad.Dispose()
    $f1.Dispose(); $f2.Dispose(); $f3.Dispose(); $f4.Dispose(); $b1.Dispose(); $b2.Dispose(); $b3.Dispose(); $b4.Dispose()
    $diamondPath.Dispose(); $dPen.Dispose(); $inPath.Dispose(); $inFill.Dispose(); $inPen.Dispose(); $sparkBrush.Dispose()
    return $bmp
}

$master = Render-HaidouLogo 512
$pngPath = Join-Path $outDir "haidou_logo.png"
$master.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png)
$master.Dispose()

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($sz in $sizes) {
    $bmp = Render-HaidouLogo $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += [PSCustomObject]@{ Size = $sz; Bytes = $ms.ToArray() }
    $ms.Dispose()
    $bmp.Dispose()
}

$icoPath = Join-Path $outDir "haidou.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$frames.Count)
$offset = 6 + (16 * $frames.Count)
foreach ($f in $frames) {
    $dimByte = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
    $bw.Write($dimByte); $bw.Write($dimByte); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$f.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $f.Bytes.Length
}
foreach ($f in $frames) { $bw.Write($f.Bytes) }
$bw.Close(); $fs.Close()

Write-Output "Updated $pngPath and $icoPath ($([math]::Round((Get-Item $icoPath).Length / 1KB, 1)) KB)"
