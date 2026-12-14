using namespace System.Drawing
using namespace System.Drawing.Drawing2D

# Windows PowerShell 5.1. Rasterize the Chinese labels once, before Godot imports them.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Drawing
$generated = Join-Path $PSScriptRoot '..\Generated'
$scenarios = Get-Content -Raw -LiteralPath (Join-Path $generated 'scenarios.json') -Encoding UTF8 | ConvertFrom-Json
$output = [IO.Directory]::CreateDirectory((Join-Path $generated 'Labels')).FullName
$fonts = [Text.InstalledFontCollection]::new()
$family = @('Noto Sans SC', 'Microsoft YaHei UI', 'Microsoft YaHei', 'SimHei') |
    Where-Object { $fonts.Families.Name -contains $_ } | Select-Object -First 1
if (!$family) { throw 'Install Noto Sans SC or Microsoft YaHei to render the PICO labels.' }
$font = [FontFamily]::new($family)
$ink = '#102F35'
$cream = '#FFF8E5'
$mint = '#7FE1C9'
$gold = '#FFCB72'

function New-Panel([int]$width, [int]$height, $background) {
    $script:bitmap = [Bitmap]::new($width, $height, [Imaging.PixelFormat]::Format24bppRgb)
    $script:canvas = [Graphics]::FromImage($bitmap)
    $canvas.SmoothingMode = 'AntiAlias'
    $canvas.Clear([ColorTranslator]::FromHtml($background))
}

function Save-Panel([string]$name) {
    $canvas.Dispose()
    try { $bitmap.Save((Join-Path $output "$name.png"), [Imaging.ImageFormat]::Png) }
    finally { $bitmap.Dispose() }
}

function Draw-Shape($color, [int[]]$xy) {
    $brush = [SolidBrush]::new([ColorTranslator]::FromHtml($color))
    $points = for ($i = 0; $i -lt $xy.Length; $i += 2) { [Point]::new($xy[$i], $xy[$i+1]) }
    $canvas.FillPolygon($brush, [Point[]]$points)
    $brush.Dispose()
}

function Draw-Disc($color, [int]$x, [int]$y, [int]$r) {
    $brush = [SolidBrush]::new([ColorTranslator]::FromHtml($color))
    $canvas.FillEllipse($brush, $x-$r, $y-$r, 2*$r, 2*$r)
    $brush.Dispose()
}

function Draw-Stroke($color, [int]$width, [int]$x1, [int]$y1, [int]$x2, [int]$y2) {
    $pen = [Pen]::new([ColorTranslator]::FromHtml($color), $width)
    $pen.StartCap = $pen.EndCap = 'Round'
    $canvas.DrawLine($pen, $x1, $y1, $x2, $y2)
    $pen.Dispose()
}

# Use actual glyph outlines for optical centering. Reject text that would be clipped
# or would need to be shrunk to an unreadable size in the spatial window.
function Draw-Label($text, [int]$left, [int]$centerY, [int]$width, [int]$size, $color, [switch]$regular) {
    # CJK glyphs often have overlapping strokes. Fill their union, not the XOR.
    $path = [GraphicsPath]::new([FillMode]::Winding)
    $brush = [SolidBrush]::new([ColorTranslator]::FromHtml($color))
    $style = if ($regular -or !$font.IsStyleAvailable([FontStyle]::Bold)) { 0 } else { 1 }
    try {
        $path.AddString($text, $font, $style, $size, [PointF]::Empty, [StringFormat]::GenericTypographic)
        $bounds = $path.GetBounds()
        $scale = [Math]::Min(1.0, $width / $bounds.Width)
        $x = $left - $bounds.X * $scale
        $y = $centerY - ($bounds.Top + $bounds.Height / 2) * $scale
        $matrix = [Matrix]::new($scale, 0, 0, $scale, $x, $y)
        $path.Transform($matrix)
        $matrix.Dispose()
        $b = $path.GetBounds()
        if ($scale -lt 0.82 -or $b.Left -lt 20 -or $b.Right -gt $bitmap.Width-20 -or
            $b.Top -lt 16 -or $b.Bottom -gt $bitmap.Height-16) { throw "Label does not fit: $text" }
        $canvas.FillPath($brush, $path)
    } finally {
        $path.Dispose()
        $brush.Dispose()
    }
}

function Draw-Peaks {
    Draw-Disc '#FFBC64' 347 166 82
    Draw-Shape '#39878B' (0,287, 88,208, 174,256, 306,199, 355,227, 447,139, 512,178, 512,512, 0,512)
    Draw-Shape '#245768' (0,317, 194,104, 384,331, 512,265, 512,512, 0,512)
    Draw-Shape '#53A79D' (0,317, 194,104, 132,315)
    Draw-Shape '#347884' (132,315, 194,104, 254,340)
    Draw-Shape '#FFF6DA' (101,206, 194,104, 263,187, 207,161, 168,200, 151,183)
    Draw-Shape '#BADFDB' (194,104, 263,187, 207,161, 168,200)
    Draw-Shape '#85C290' (0,222, 112,255, 245,347, 0,381)
    Draw-Shape '#409D83' (0,222, 112,255, 148,324, 0,381)
    Draw-Shape '#297869' (241,345, 445,223, 512,246, 512,378)
    Draw-Shape '#1C5153' (241,345, 445,223, 405,312)
    Draw-Shape '#60CCBE' (0,321, 512,321, 512,512, 0,512)
    Draw-Shape '#2AA5A7' (0,321, 233,367, 37,383, 382,437, 512,377, 512,512, 0,512)
    Draw-Shape '#FFDF89' (259,335, 402,335, 334,349)
    Draw-Shape '#FFF4C2' (228,367, 353,362, 311,376)
    Draw-Shape '#147574' (0,362, 334,456, 512,439, 512,512, 0,512)
    Draw-Shape '#123F49' (0,325, 148,394, 261,466, 442,398, 512,307, 512,512, 0,512)
}

New-Panel 512 512 '#FFE8BE'
Draw-Peaks
Save-Panel 'Launcher'

for ($s = 0; $s -lt $scenarios.Count; $s++) {
    $scenario = $scenarios[$s]
    $total = $scenario.steps.Count
    for ($k = 0; $k -le $total; $k++) {
        New-Panel 1800 360 $ink
        $rank = '关卡 {0:00} / {1:00}' -f ($s+1), $scenarios.Count
        Draw-Label $rank 64 65 305 52 $gold
        Draw-Stroke '#517074' 3 398 38 398 92
        Draw-Label $scenario.name 438 65 850 62 $cream
        Draw-Stroke '#32555B' 3 64 126 1736 126
        $state = $canvas.Save()
        $canvas.TranslateTransform(1480, 110)
        $canvas.ScaleTransform(0.625, 0.625)
        Draw-Peaks
        $canvas.Restore($state)
        if ($total -eq 0) {
            Draw-Label '自由观赏' 1505 65 240 54 $mint
            Draw-Label '拖动沙盘，旋转视角' 64 204 1360 87 $cream
            $hint = '点击「上一关」或「下一关」，浏览不同的地貌。'
        } else {
            $current = [Math]::Min($k+1, $total)
            Draw-Label "步骤 $current / $total" 1345 65 245 48 $mint
            for ($p = 0; $p -lt $total; $p++) {
                $color = if ($p -lt $k) { $mint } elseif ($p -eq $k) { $gold } else { '#486B6E' }
                Draw-Disc $color (1720-($total-1-$p)*50) 65 15
            }
            if ($k -eq $total) {
                Draw-Stroke $mint 14 73 204 97 228
                Draw-Stroke $mint 14 97 228 145 174
                Draw-Label '本关完成' 188 204 1100 88 $cream
                $hint = $scenario.steps[-1].explanation
            } else {
                $step = $scenario.steps[$k]
                $moving = $step.start[0] -ne $step.end[0] -or $step.start[1] -ne $step.end[1]
                Draw-Label $step.tool_name 64 204 303 74 $gold
                Draw-Stroke '#517074' 4 398 168 398 240
                if ($moving) {
                    $action = '把琥珀色球拖到青色圆环'
                    $hint = $step.instruction + '。也可以直接点球。'
                } else {
                    $place = $step.instruction -replace '^在(.+?)按住.*$', '$1'
                    $action = "点击${place}的琥珀色球"
                    $hint = $step.explanation
                }
                Draw-Label $action 438 204 1000 84 $cream
            }
        }
        Draw-Label $hint 64 298 1378 55 '#C6E4DF' -regular
        Save-Panel ('Stage{0:00}_{1:00}' -f ($s+1), $k)
    }
}

New-Panel 750 290 $ink
Draw-Stroke $mint 19 103 145 213 145
Draw-Stroke $mint 19 103 145 156 92
Draw-Stroke $mint 19 103 145 156 198
Draw-Label '上一关' 275 145 390 122 $cream
Save-Panel 'Previous'

New-Panel 750 290 $ink
$arc = [Pen]::new([ColorTranslator]::FromHtml($gold), 18)
$arc.EndCap = 'Round'
$canvas.DrawArc($arc, 159, 86, 122, 122, 213, 297)
$arc.Dispose()
Draw-Shape $gold (145,70, 149,145, 221,129)
Draw-Label '重置' 345 145 260 122 $cream
Save-Panel 'Reset'

New-Panel 750 290 '#18594F'
Draw-Label '下一关' 102 145 390 122 $cream
Draw-Stroke $mint 19 537 145 647 145
Draw-Stroke $mint 19 647 145 594 92
Draw-Stroke $mint 19 647 145 594 198
Save-Panel 'Next'
$font.Dispose()
$fonts.Dispose()
Write-Output "PICO labels rendered with $family to $output"
