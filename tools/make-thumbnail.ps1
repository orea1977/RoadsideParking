# Draws Properties/Thumbnail.png (1024x1024) with System.Drawing.
# Usage: powershell -File tools/make-thumbnail.ps1 -Out Properties/Thumbnail.png
param([string]$Out)
Add-Type -AssemblyName System.Drawing
$S = 1024
$bmp = New-Object System.Drawing.Bitmap $S, $S
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$g.InterpolationMode = 'HighQualityBicubic'

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}
function Col($a, $r, $gg, $b) { [System.Drawing.Color]::FromArgb($a, $r, $gg, $b) }

# ---- Background: top-down street ----
# grass / sidewalk band top, asphalt middle, parking lane + curb + sidewalk bottom
$g.Clear((Col 255 52 58 64))
$asphalt = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 0, $S), (Col 255 58 63 70), (Col 255 40 44 50)
$g.FillRectangle($asphalt, 0, 0, $S, $S)

# sidewalks
$walk = New-Object System.Drawing.SolidBrush (Col 255 150 156 160)
$g.FillRectangle($walk, 0, 0, $S, 110)
$g.FillRectangle($walk, 0, $S - 110, $S, 110)
$curb = New-Object System.Drawing.SolidBrush (Col 255 190 195 198)
$g.FillRectangle($curb, 0, 110, $S, 10)
$g.FillRectangle($curb, 0, $S - 120, $S, 10)

# parking bays along both curbs (white lines)
$bay = New-Object System.Drawing.Pen (Col 230 235 235 235), 7
foreach ($x in 0..8) {
    $px = $x * 128 + 20
    $g.DrawLine($bay, $px, 120, $px, 230)
    $g.DrawLine($bay, $px, $S - 120, $px, $S - 230)
}
$g.DrawLine($bay, 0, 230, $S, 230)
$g.DrawLine($bay, 0, $S - 230, $S, $S - 230)

# simple parked cars (rounded rectangles) in some bays
function Car($x, $y, $color) {
    $body = RoundRect $x $y 100 74 20
    $g.FillPath((New-Object System.Drawing.SolidBrush $color), $body)
    $glassBrush = New-Object System.Drawing.SolidBrush (Col 220 35 45 60)
    $front = RoundRect ($x + 60) ($y + 10) 20 54 6
    $rear = RoundRect ($x + 16) ($y + 12) 14 50 5
    $roof = New-Object System.Drawing.SolidBrush (Col 60 255 255 255)
    $g.FillPath($glassBrush, $front)
    $g.FillPath($glassBrush, $rear)
    $g.FillRectangle($roof, ($x + 34), ($y + 14), 22, 46)
}
Car 32 138 (Col 255 214 72 64)
Car 288 138 (Col 255 236 196 70)
Car 800 138 (Col 255 90 160 210)
Car 420 $($S - 212) (Col 255 240 240 240)
Car 548 $($S - 212) (Col 255 110 190 120)

# centre dashed line
$dash = New-Object System.Drawing.Pen (Col 220 240 200 70), 10
$dash.DashPattern = @(4, 3)
$g.DrawLine($dash, 0, $S / 2, $S, $S / 2)

# darken the middle so the sign stands out
$shade = New-Object System.Drawing.SolidBrush (Col 60 0 0 0)
$g.FillRectangle($shade, 0, 0, $S, $S)

# ---- Main sign: blue rounded square with white P ----
$signX = 262; $signY = 200; $signW = 500
$shadow = RoundRect ($signX + 14) ($signY + 18) $signW $signW 70
$g.FillPath((New-Object System.Drawing.SolidBrush (Col 110 0 0 0)), $shadow)
$border = RoundRect $signX $signY $signW $signW 70
$g.FillPath((New-Object System.Drawing.SolidBrush (Col 255 255 255 255)), $border)
$inner = RoundRect ($signX + 22) ($signY + 22) ($signW - 44) ($signW - 44) 54
$blue = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, $signY), (New-Object System.Drawing.Point 0, ($signY + $signW)), (Col 255 40 120 220), (Col 255 18 78 170)
$g.FillPath($blue, $inner)

$font = New-Object System.Drawing.Font 'Arial', 330, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$fmt = New-Object System.Drawing.StringFormat
$fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
$rect = New-Object System.Drawing.RectangleF $signX, ($signY + 14), $signW, $signW
$g.DrawString('P', $font, [System.Drawing.Brushes]::White, $rect, $fmt)

# ---- Badge: no parking (bottom left) ----
$bx = 137; $by = 620; $bd = 250
$g.FillEllipse((New-Object System.Drawing.SolidBrush (Col 110 0 0 0)), ($bx + 10), ($by + 14), $bd, $bd)
$g.FillEllipse([System.Drawing.Brushes]::White, $bx - 8, $by - 8, $bd + 16, $bd + 16)
$g.FillEllipse((New-Object System.Drawing.SolidBrush (Col 255 214 40 40)), $bx, $by, $bd, $bd)
$g.FillEllipse((New-Object System.Drawing.SolidBrush (Col 255 30 100 200)), ($bx + 36), ($by + 36), ($bd - 72), ($bd - 72))
$slash = New-Object System.Drawing.Pen (Col 255 214 40 40), 36
$off = ($bd / 2) * 0.70
$cx = $bx + $bd / 2; $cy = $by + $bd / 2
$g.DrawLine($slash, ($cx - $off), ($cy - $off), ($cx + $off), ($cy + $off))

# ---- Badge: fee coin with rising arrow (bottom right) ----
$cx2 = 637; $cy2 = 620; $cd = 250
$g.FillEllipse((New-Object System.Drawing.SolidBrush (Col 110 0 0 0)), ($cx2 + 10), ($cy2 + 14), $cd, $cd)
$g.FillEllipse([System.Drawing.Brushes]::White, $cx2 - 8, $cy2 - 8, $cd + 16, $cd + 16)
$gold = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, $cy2), (New-Object System.Drawing.Point 0, ($cy2 + $cd)), (Col 255 255 214 90), (Col 255 224 160 30)
$g.FillEllipse($gold, $cx2, $cy2, $cd, $cd)
$g.DrawEllipse((New-Object System.Drawing.Pen (Col 255 190 130 20), 10), ($cx2 + 22), ($cy2 + 22), ($cd - 44), ($cd - 44))
$coinFont = New-Object System.Drawing.Font 'Arial', 150, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$coinRect = New-Object System.Drawing.RectangleF $cx2, ($cy2 + 6), $cd, $cd
$g.DrawString([string][char]0x00A2, $coinFont, (New-Object System.Drawing.SolidBrush (Col 255 150 95 10)), $coinRect, $fmt)

# rising arrow on the coin (top right)
$ax = $cx2 + $cd - 26; $ay = $cy2 - 26
$arrow = New-Object System.Drawing.Drawing2D.GraphicsPath
$arrow.AddPolygon(@(
    (New-Object System.Drawing.PointF $ax, $ay),
    (New-Object System.Drawing.PointF ($ax + 62), ($ay + 70)),
    (New-Object System.Drawing.PointF ($ax + 24), ($ay + 70)),
    (New-Object System.Drawing.PointF ($ax + 24), ($ay + 150)),
    (New-Object System.Drawing.PointF ($ax - 24), ($ay + 150)),
    (New-Object System.Drawing.PointF ($ax - 24), ($ay + 70)),
    (New-Object System.Drawing.PointF ($ax - 62), ($ay + 70))))
$outline = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 16
$outline.LineJoin = 'Round'
$g.DrawPath($outline, $arrow)
$g.FillPath((New-Object System.Drawing.SolidBrush (Col 255 46 170 90)), $arrow)

$g.Dispose()
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"saved $Out"
