# Desenează iconița aplicației (carte + săgeată de descărcare) și o salvează ca .ico cu mai multe mărimi.
param([string]$Out = (Join-Path $PSScriptRoot "..\assets\app.ico"))
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $s = $size / 256.0

    # fundal: pătrat rotunjit cu gradient albastru
    $r = 56 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $rect = New-Object System.Drawing.RectangleF((8*$s), (8*$s), (240*$s), (240*$s))
    $path.AddArc($rect.X, $rect.Y, $r, $r, 180, 90)
    $path.AddArc($rect.Right - $r, $rect.Y, $r, $r, 270, 90)
    $path.AddArc($rect.Right - $r, $rect.Bottom - $r, $r, $r, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $r, $r, $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 124, 58, 237), [System.Drawing.Color]::FromArgb(255, 6, 182, 212), 45)
    $g.FillPath($brush, $path)

    # carte deschisă
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $pageShade = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 224, 242, 254))
    $left = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF((40*$s), (62*$s))),
        (New-Object System.Drawing.PointF((124*$s), (78*$s))),
        (New-Object System.Drawing.PointF((124*$s), (186*$s))),
        (New-Object System.Drawing.PointF((40*$s), (170*$s))))
    $right = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF((132*$s), (78*$s))),
        (New-Object System.Drawing.PointF((216*$s), (62*$s))),
        (New-Object System.Drawing.PointF((216*$s), (170*$s))),
        (New-Object System.Drawing.PointF((132*$s), (186*$s))))
    $g.FillPolygon($white, $left)
    $g.FillPolygon($pageShade, $right)

    if ($size -ge 48) {
        $linePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 165, 180, 252), [float](7*$s))
        foreach ($y in 96, 118, 140) {
            $g.DrawLine($linePen, (56*$s), (($y)*$s), (108*$s), (($y+9)*$s))
        }
    }

    # săgeată de descărcare (cerc verde)
    $green = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 10, 14, 26))
    $g.FillEllipse($green, (142*$s), (138*$s), (100*$s), (100*$s))
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 34, 211, 238), [float](14*$s))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLine($pen, (192*$s), (160*$s), (192*$s), (212*$s))
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF((170*$s), (192*$s))),
        (New-Object System.Drawing.PointF((192*$s), (214*$s))),
        (New-Object System.Drawing.PointF((214*$s), (192*$s)))))

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = @(); foreach ($sz in $sizes) { $images += ,(New-IconPng $sz) }

$fs = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($fs)
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $images[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $w.Write($data) }
$w.Flush()
[System.IO.File]::WriteAllBytes([System.IO.Path]::GetFullPath($Out), $fs.ToArray())
# imaginea mică din colțul wizard-ului de instalare
$wizard = Join-Path ([System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($Out))) "wizard-small.png"
[System.IO.File]::WriteAllBytes($wizard, $images[5])
Write-Host "Iconiță scrisă: $Out"
