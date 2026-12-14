# Генерация контурных PNG-иконок для кнопок ribbon (16 и 32 px) в стиле N Plugin (синий -> голубой).
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $MyInvocation.MyCommand.Path

function Add-RoundRect([System.Drawing.Drawing2D.GraphicsPath]$path, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
}

function New-RoundRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-RoundRect $p $x $y $w $h $r
    return $p
}

function Add-Poly([System.Drawing.Drawing2D.GraphicsPath]$path, [float[]]$coords, [bool]$closed) {
    $pts = New-Object System.Collections.Generic.List[System.Drawing.PointF]
    for ($i = 0; $i -lt $coords.Count; $i += 2) {
        $pts.Add((New-Object System.Drawing.PointF($coords[$i], $coords[$i + 1])))
    }
    if ($closed) { $path.AddPolygon($pts.ToArray()) } else { $path.AddLines($pts.ToArray()) }
}

$glyphs = @{
    'print' = {
        param($g, $pen, $brush)
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(6,9)), (New-Object System.Drawing.PointF(6,3)), (New-Object System.Drawing.PointF(18,3)), (New-Object System.Drawing.PointF(18,9))))
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $p.AddLine(6, 18, 4, 18); $p.AddArc(2, 16, 4, 4, 90, 90); $p.AddLine(2, 11, 2, 11)
        $p.AddArc(2, 9, 4, 4, 180, 90); $p.AddLine(4, 9, 20, 9)
        $p.AddArc(18, 9, 4, 4, 270, 90); $p.AddLine(22, 11, 22, 16)
        $p.AddArc(18, 16, 4, 4, 0, 90); $p.AddLine(20, 18, 18, 18)
        $g.DrawPath($pen, $p); $p.Dispose()
        $sheet = New-RoundRectPath 6 14 12 7 1.5
        $paperBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0xFF, 0xEA, 0xF5, 0xFF))
        $g.FillPath($paperBrush, $sheet); $paperBrush.Dispose()
        $g.DrawPath($pen, $sheet); $sheet.Dispose()
        $g.FillEllipse($brush, 16.8, 11.0, 1.6, 1.6)
    }
    'navis' = {
        param($g, $pen, $brush)
        $cube = New-Object System.Drawing.Drawing2D.GraphicsPath
        Add-Poly $cube @(12,2, 20,6.5, 20,15.5, 12,20, 4,15.5, 4,6.5) $true
        $g.DrawPath($pen, $cube)
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(4,6.5)), (New-Object System.Drawing.PointF(12,11)), (New-Object System.Drawing.PointF(20,6.5))))
        $g.DrawLine($pen, 12, 11, 12, 20)
        $cube.Dispose()
    }
    'export' = {
        param($g, $pen, $brush)
        $g.DrawLine($pen, 12, 15, 12, 3)
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(8,7)), (New-Object System.Drawing.PointF(12,3)), (New-Object System.Drawing.PointF(16,7))))
        $tray = New-Object System.Drawing.Drawing2D.GraphicsPath
        $tray.AddLine(4, 13, 4, 19); $tray.AddArc(4, 17, 4, 4, 90, 90)
        $tray.AddLine(6, 21, 18, 21); $tray.AddArc(16, 17, 4, 4, 0, 90)
        $tray.AddLine(20, 19, 20, 13)
        $g.DrawPath($pen, $tray); $tray.Dispose()
    }
    'clash' = {
        param($g, $pen, $brush)
        $a = New-RoundRectPath 3 3 11 11 2
        $b = New-RoundRectPath 10 10 11 11 2
        $g.DrawPath($pen, $a); $g.DrawPath($pen, $b)
        $a.Dispose(); $b.Dispose()
        $g.FillEllipse($brush, 10.8, 10.8, 2.4, 2.4)
    }
    'systems' = {
        param($g, $pen, $brush)
        $top = New-Object System.Drawing.Drawing2D.GraphicsPath
        Add-Poly $top @(12,3, 21,7.5, 12,12, 3,7.5) $true
        $g.DrawPath($pen, $top); $top.Dispose()
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(3,12)), (New-Object System.Drawing.PointF(12,16.5)), (New-Object System.Drawing.PointF(21,12))))
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(3,16.5)), (New-Object System.Drawing.PointF(12,21)), (New-Object System.Drawing.PointF(21,16.5))))
    }
    'worksets' = {
        param($g, $pen, $brush)
        $r1 = New-RoundRectPath 3.5 3.5 7.5 7.5 1.8
        $r2 = New-RoundRectPath 13 3.5 7.5 7.5 1.8
        $r3 = New-RoundRectPath 3.5 13 7.5 7.5 1.8
        $r4 = New-RoundRectPath 13 13 7.5 7.5 1.8
        $g.FillPath($brush, $r4)
        foreach ($r in @($r1, $r2, $r3, $r4)) { $g.DrawPath($pen, $r); $r.Dispose() }
    }
    'release' = {
        param($g, $pen, $brush)
        $body = New-RoundRectPath 5 10.5 14 10 2.5
        $g.DrawPath($pen, $body); $body.Dispose()
        $shackle = New-Object System.Drawing.Drawing2D.GraphicsPath
        $shackle.AddLine(8, 10.5, 8, 7); $shackle.AddArc(8, 3, 8, 8, 180, 135)
        $g.DrawPath($pen, $shackle); $shackle.Dispose()
        $g.FillEllipse($brush, 11, 14, 2, 3.5)
    }
    'update' = {
        param($g, $pen, $brush)
        $arc1 = New-Object System.Drawing.Drawing2D.GraphicsPath
        $arc1.AddArc(4, 4, 16, 16, 200, 115)
        $g.DrawPath($pen, $arc1); $arc1.Dispose()
        $arc2 = New-Object System.Drawing.Drawing2D.GraphicsPath
        $arc2.AddArc(4, 4, 16, 16, 20, 115)
        $g.DrawPath($pen, $arc2); $arc2.Dispose()
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(3.5,7.5)), (New-Object System.Drawing.PointF(4.2,11.2)), (New-Object System.Drawing.PointF(8,10.5))))
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(20.5,16.5)), (New-Object System.Drawing.PointF(19.8,12.8)), (New-Object System.Drawing.PointF(16,13.5))))
    }
    'tag' = {
        param($g, $pen, $brush)
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $p.AddLine(12, 2, 3.5, 2); $p.AddArc(2, 2, 3, 3, 270, 90)
        $p.AddLine(2, 11, 11.3, 20.3); $p.AddArc(11.5, 18.5, 3, 3, 135, -90)
        $p.AddLine(20.3, 11.3, 12, 2)
        $p.CloseFigure()
        $g.DrawPath($pen, $p); $p.Dispose()
        $g.DrawEllipse($pen, 5.8, 5.8, 2.4, 2.4)
    }
    'heat' = {
        param($g, $pen, $brush)
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(3,11)), (New-Object System.Drawing.PointF(12,4)), (New-Object System.Drawing.PointF(21,11))))
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(5.5,9)), (New-Object System.Drawing.PointF(5.5,20)), (New-Object System.Drawing.PointF(18.5,20)), (New-Object System.Drawing.PointF(18.5,9))))
        $flame = New-Object System.Drawing.Drawing2D.GraphicsPath
        $flame.AddBezier(12, 10, 15, 13, 15.5, 15, 14, 17)
        $flame.AddBezier(14, 17, 13, 18.5, 11, 18.5, 10, 17)
        $flame.AddBezier(10, 17, 8.5, 15, 10, 12.5, 12, 10)
        $g.DrawPath($pen, $flame); $flame.Dispose()
    }
    'calc' = {
        param($g, $pen, $brush)
        $box = New-RoundRectPath 5 2.5 14 19 2.5
        $g.DrawPath($pen, $box); $box.Dispose()
        $scr = New-RoundRectPath 8 5.5 8 3.5 1
        $g.DrawPath($pen, $scr); $scr.Dispose()
        foreach ($pt in @(@(9.5,13), @(14.5,13), @(9.5,17.5))) {
            $g.FillEllipse($brush, $pt[0] - 1, $pt[1] - 1, 2, 2)
        }
        $g.DrawLine($pen, 13.5, 17.5, 15.5, 17.5); $g.DrawLine($pen, 14.5, 16.5, 14.5, 18.5)
    }
    'aero' = {
        param($g, $pen, $brush)
        $w1 = New-Object System.Drawing.Drawing2D.GraphicsPath
        $w1.AddLine(3, 8, 14, 8); $w1.AddArc(11, 5, 6, 6, 90, -270)
        $g.DrawPath($pen, $w1); $w1.Dispose()
        $w2 = New-Object System.Drawing.Drawing2D.GraphicsPath
        $w2.AddLine(3, 12.5, 18, 12.5); $w2.AddArc(15, 12.5, 6, 6, 270, 270)
        $g.DrawPath($pen, $w2); $w2.Dispose()
        $w3 = New-Object System.Drawing.Drawing2D.GraphicsPath
        $w3.AddLine(3, 17, 9, 17); $w3.AddArc(6.5, 17, 5, 5, 270, 270)
        $g.DrawPath($pen, $w3); $w3.Dispose()
    }
    'general' = {
        param($g, $pen, $brush)
        $paper = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0xFF, 0xEA, 0xF5, 0xFF))
        foreach ($y in @(6.5, 12, 17.5)) { $g.DrawLine($pen, 3.5, $y, 20.5, $y) }
        foreach ($k in @(@(9, 6.5), @(15.5, 12), @(7.5, 17.5))) {
            $g.FillEllipse($paper, $k[0] - 2.1, $k[1] - 2.1, 4.2, 4.2)
            $g.DrawEllipse($pen, $k[0] - 2.1, $k[1] - 2.1, 4.2, 4.2)
        }
        $paper.Dispose()
    }
    'model' = {
        param($g, $pen, $brush)
        $cube = New-Object System.Drawing.Drawing2D.GraphicsPath
        Add-Poly $cube @(12,2, 20.5,6.5, 20.5,15.5, 12,20, 3.5,15.5, 3.5,6.5) $true
        $g.DrawPath($pen, $cube); $cube.Dispose()
        $g.DrawLines($pen, @((New-Object System.Drawing.PointF(3.5,6.5)), (New-Object System.Drawing.PointF(12,11)), (New-Object System.Drawing.PointF(20.5,6.5))))
        $g.DrawLine($pen, 12, 11, 12, 20)
        $g.DrawLine($pen, 7.75, 8.75, 7.75, 17.75)
        $g.DrawLine($pen, 16.25, 8.75, 16.25, 17.75)
    }
    'language' = {
        param($g, $pen, $brush)
        $g.DrawEllipse($pen, 3, 3, 18, 18)
        $g.DrawEllipse($pen, 7.5, 3, 9, 18)
        $g.DrawLine($pen, 3.5, 12, 20.5, 12)
        $arcN = New-Object System.Drawing.Drawing2D.GraphicsPath
        $arcN.AddArc(4.6, 5.2, 14.8, 5.6, 200, 140)
        $g.DrawPath($pen, $arcN); $arcN.Dispose()
        $arcS = New-Object System.Drawing.Drawing2D.GraphicsPath
        $arcS.AddArc(4.6, 13.2, 14.8, 5.6, 20, 140)
        $g.DrawPath($pen, $arcS); $arcS.Dispose()
    }
}

function Render-Icon([string]$name, [int]$size, [string]$outPath) {
    $ss = 4
    $big = $size * $ss
    $bmpBig = New-Object System.Drawing.Bitmap $big, $big
    $g = [System.Drawing.Graphics]::FromImage($bmpBig)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Полупрозрачная скруглённая плашка
    $pad = [single]($size * 0.045 * $ss)
    $tileSize = $big - 2 * $pad
    $radius = [single]($size * 0.26 * $ss)
    $tile = New-RoundRectPath $pad $pad $tileSize $tileSize $radius
    $tileBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($big, $big)),
        [System.Drawing.Color]::FromArgb(0x26, 0x0A, 0x84, 0xFF),
        [System.Drawing.Color]::FromArgb(0x33, 0x32, 0xAD, 0xE6))
    $g.FillPath($tileBrush, $tile)
    $tilePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(0x38, 0x0A, 0x84, 0xFF), [single](1.0 * $ss))
    $g.DrawPath($tilePen, $tile)
    $tile.Dispose(); $tileBrush.Dispose(); $tilePen.Dispose()

    # Контурный глиф в координатах 24x24
    $margin = if ($size -le 16) { 3.2 } else { 4.6 }
    $glyphPx = ($size - 2 * $margin) * $ss
    $unit = $glyphPx / 24.0
    $strokePx = if ($size -le 16) { 3.0 } else { 1.7 }
    $offset = $margin * $ss

    $state = $g.Save()
    $g.TranslateTransform($offset, $offset)
    $g.ScaleTransform($unit, $unit)

    $gradBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF(24, 24)),
        [System.Drawing.Color]::FromArgb(0xFF, 0x0A, 0x84, 0xFF),
        [System.Drawing.Color]::FromArgb(0xFF, 0x1D, 0x9E, 0xE6))
    $pen = New-Object System.Drawing.Pen($gradBrush, [single]$strokePx)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    & $glyphs[$name] $g $pen $gradBrush

    $pen.Dispose(); $gradBrush.Dispose()
    $g.Restore($state)
    $g.Dispose()

    # Даунсемплинг для гладкого сглаживания
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $gOut = [System.Drawing.Graphics]::FromImage($bmp)
    $gOut.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $gOut.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gOut.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gOut.DrawImage($bmpBig, 0, 0, $size, $size)
    $gOut.Dispose()
    $bmpBig.Dispose()

    $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

foreach ($name in $glyphs.Keys) {
    foreach ($size in 16, 32) {
        Render-Icon $name $size (Join-Path $root "$name$size.png")
    }
}

Write-Host "Generated $($glyphs.Count * 2) icons in $root"
