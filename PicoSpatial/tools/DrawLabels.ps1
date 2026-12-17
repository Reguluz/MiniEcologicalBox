using namespace System.Drawing
using namespace System.Drawing.Drawing2D

# Windows PowerShell 5.1. Rasterize the Chinese labels once, before Godot imports them.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Drawing
$generated = Join-Path $PSScriptRoot '..\Generated'
$output = [IO.Directory]::CreateDirectory((Join-Path $generated 'EcoLabels')).FullName
$fonts = [Text.PrivateFontCollection]::new()
$fonts.AddFontFile((Resolve-Path -LiteralPath "$PSScriptRoot\..\..\Resources\Fonts\NotoSansSC.ttf").Path)
$family = 'Noto Sans SC'
$font = [FontFamily]::new($family, $fonts)
# Same palette as PaperHud in the desktop sandbox.
$ink = '#503520'
$cream = '#FFF0C9'
$mint = '#E5E9BF'
$gold = '#FFD276'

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

# The dashboard and changeable legends share a 2100 x 300 layout grid.
New-Panel 2100 300 $cream
# Keep the paper rim. The top left is occupied by the physical book tab.
$paper = [Bitmap]::new((Resolve-Path -LiteralPath "$PSScriptRoot\..\..\Resources\Interface\Paper.png").Path)
try {
    $canvas.DrawImage($paper, [Rectangle]::new(0,0,2100,300), 14,55,1508,948,[GraphicsUnit]::Pixel)
} finally { $paper.Dispose() }
Draw-Shape $cream (32,23, 2068,23, 2068,277, 32,277)
Draw-Label '种子' 292 214 135 54 $ink -regular
Draw-Stroke '#DFD7C5' 4 899 50 899 250
Draw-Stroke '#DFD7C5' 4 1458 50 1458 250
Save-Panel 'Header'

New-Panel 840 170 '#426753'
Draw-Stroke $cream 10 160 32 236 32
Draw-Stroke $cream 10 236 32 236 138
Draw-Stroke $cream 10 160 138 236 138
Draw-Stroke $cream 12 96 85 180 85
Draw-Shape $cream (154,54, 194,85, 154,116)
Draw-Label '走进沙盘' 302 85 443 105 $cream
Save-Panel 'Enter'

New-Panel 540 84 $cream
Draw-Label '默认生态' 25 42 480 52 $ink -regular
Save-Panel 'BasinTitle'

New-Panel 750 340 '#D6E7F0'
$orbit = [Pen]::new([ColorTranslator]::FromHtml($ink), 12)
$canvas.DrawEllipse($orbit, 98, 86, 168, 168)
$canvas.DrawEllipse($orbit, 148, 86, 68, 168)
$orbit.Dispose()
Draw-Stroke $ink 12 98 170 266 170
Draw-Label '纬度' 348 170 265 121 $ink
Save-Panel 'Latitude'
New-Panel 750 340 $mint
Draw-Label '隐藏界面' 174 112 425 99 $ink
Draw-Label '点底座恢复' 205 243 355 68 $ink -regular
Save-Panel 'Hide'

foreach ($side in @(@('North','北纬'), @('South','南纬'), @('Equator','赤道'))) {
    New-Panel 336 192 $cream
    Draw-Label $side[1] 38 96 266 119 $ink
    Save-Panel $side[0]
}
New-Panel 96 168 $cream
$ring = [Pen]::new([ColorTranslator]::FromHtml($ink), 10)
$canvas.DrawEllipse($ring, 21, 32, 41, 41)
$ring.Dispose()
Save-Panel 'Degree'
foreach ($i in 0..16) {
    New-Panel 366 162 $cream
    $degrees = [math]::Abs(($i-8)*10)
    $label = if ($i -eq 8) { '0°' } elseif ($i -lt 8) { "$degrees°S" } else { "$degrees°N" }
    Draw-Label $label 75 81 252 93 '#7F9D91' -regular
    Save-Panel "Tick$i"
}
foreach ($move in @(@('LatLess','南'), @('LatMore','北'))) {
    New-Panel 310 225 $mint
    Draw-Label $move[1] 96 112 135 122 $ink
    Save-Panel $move[0]
}
foreach ($action in @(@('Restore','还原',$mint), @('Done','完成',$gold))) {
    New-Panel 580 210 $action[2]
    Draw-Label $action[1] 185 105 215 105 $ink
    Save-Panel $action[0]
}

# The ten digit faces are reused across all six positions.
foreach ($d in 0..9) {
    New-Panel 96 156 $cream
    Draw-Label "$d" 22 78 53 99 $ink
    Save-Panel "N$d"
}
$forms = @{basin='湖盆丘陵'; valley='河谷山地'; fault='断层山地'; uplifts='群峰盆地'; shoals='海峡浅滩'; caldera='火山口湖'; cape='滨海岬角'; plateau='侵蚀台地'; blocks='断块山脊'}
$biomes = @{rainforest='热带雨林'; temperate='温带林地'; arid='干旱荒漠'; alpine='高山草甸'; tundra='寒带苔原'}
foreach ($key in $forms.Keys) {
    New-Panel 486 124 $cream
    Draw-Label $forms[$key] 30 62 426 78 $ink
    Save-Panel $key
}
foreach ($key in $biomes.Keys) {
    New-Panel 486 98 $cream
    Draw-Label $biomes[$key] 30 49 426 54 $ink -regular
    Save-Panel $key
}
$phases = [ordered]@{Phase0='萌发';Phase1='生长';Phase2='繁盛';Busy='生成中';Retry='请重试'}
$phase = 0
foreach ($key in $phases.Keys) {
    New-Panel 510 124 $cream
    Draw-Label $phases[$key] 30 62 244 74 $ink
    for ($dot=0; $dot -lt 3; $dot++) {
        $paint = if ($phase -ge 3) { '#CA9251' } elseif ($dot -le $phase) { '#508969' } else { '#D2DCCB' }
        Draw-Disc $paint (337+57*$dot) 62 15
    }
    Save-Panel $key
    $phase++
}

New-Panel 750 290 $gold
Draw-Shape $ink (100,74, 233,74, 252,93, 252,198, 233,217, 100,217, 81,198, 81,93)
Draw-Disc $gold 127 114 13
Draw-Disc $gold 167 146 13
Draw-Disc $gold 207 178 13
Draw-Label '换一盒' 308 145 381 116 $ink
Save-Panel 'Shuffle'

New-Panel 750 290 '#F3E7CC'
Draw-Shape $ink (68,151, 163,65, 258,151, 226,151, 226,220, 185,220, 185,160, 141,160, 141,220, 100,220, 100,151)
Draw-Label '默认生态' 292 145 410 99 $ink
Save-Panel 'Default'

New-Panel 750 290 $mint
$arc = [Pen]::new([ColorTranslator]::FromHtml($ink), 18)
$arc.EndCap = 'Round'
$canvas.DrawArc($arc, 159, 86, 122, 122, 213, 297)
$arc.Dispose()
Draw-Shape $ink (145,70, 149,145, 221,129)
Draw-Label '重置' 345 145 260 122 $ink
Save-Panel 'Reset'

$scales = @{M250='250 m'; M500='500 m'; M1000='1 km'}
foreach ($key in $scales.Keys) {
    New-Panel 750 290 $mint
    Draw-Stroke $ink 11 64 178 219 178
    foreach ($i in 0..4) {
        $y = if ($i % 2) { 139 } else { 111 }
        Draw-Stroke $ink 11 (64+$i*39) $y (64+$i*39) 178
    }
    Draw-Label $scales[$key] 282 145 402 117 $ink
    Save-Panel $key
}
New-Panel 750 290 '#ACD5BE'
Draw-Stroke $ink 33 184 90 184 200
Draw-Stroke $ink 33 253 90 253 200
Draw-Label '暂停' 345 145 260 122 $ink
Save-Panel 'Pause'
New-Panel 750 290 '#ACD5BE'
Draw-Shape $ink (166,64, 166,226, 286,145)
Draw-Label '继续' 345 145 260 122 $ink
Save-Panel 'Play'

foreach ($item in @(@('Volume', '声音'), @('CloseMix', '收起'))) {
    New-Panel 750 290 '#D6E7F0'
    Draw-Shape $ink (95,120, 136,120, 193,74, 193,216, 136,170, 95,170)
    $pen = [Pen]::new([ColorTranslator]::FromHtml($ink), 12)
    $pen.StartCap = $pen.EndCap = 'Round'
    foreach ($r in 53,91) { $canvas.DrawArc($pen, (170-$r), (145-$r), (2*$r), (2*$r), -41, 82) }
    $pen.Dispose()
    Draw-Label $item[1] 340 145 260 122 $ink
    Save-Panel $item[0]
}

New-Panel 1680 1116 $cream
Draw-Label '声音设置' 97 118 512 90 $ink
Draw-Label '拖动滑块调整音量' 1004 122 575 53 $ink -regular
Draw-Stroke '#DFD7C5' 4 97 202 1583 202
$names = @('总音量', '天气', '水域', '动植物', '交互音')
for ($i = 0; $i -lt $names.Count; $i++) {
    Draw-Label $names[$i] 97 (292+180*$i) 340 82 $ink
}
Save-Panel 'MixPanel'
foreach ($key in 'Less','More') {
    New-Panel 224 224 $mint
    Draw-Stroke $ink 16 62 112 162 112
    if ($key -eq 'More') { Draw-Stroke $ink 16 112 62 112 162 }
    Save-Panel $key
}
New-Panel 360 224 $mint
Draw-Label '静音' 66 112 236 110 $ink
Save-Panel 'Mute'
New-Panel 360 224 $gold
Draw-Label '恢复' 66 112 236 110 $ink
Save-Panel 'Unmute'

foreach ($mode in @(@('Rotate','旋转'), @('Pan','平移'), @('Out','缩小'), @('In','放大'))) {
    New-Panel 640 250 $mint
    if ($mode[0] -eq 'Rotate') {
        $sweep = [Pen]::new([ColorTranslator]::FromHtml($ink), 12)
        $canvas.DrawArc($sweep, 70, 75, 157, 93, 97, 302)
        $sweep.Dispose()
        Draw-Shape $ink (175,123, 229,156, 175,178)
    } elseif ($mode[0] -eq 'Pan') {
        Draw-Stroke $ink 11 82 119 214 119
        Draw-Stroke $ink 11 148 56 148 182
        Draw-Shape $ink (56,119, 96,93, 96,145)
        Draw-Shape $ink (240,119, 200,93, 200,145)
        Draw-Shape $ink (148,31, 123,72, 173,72)
        Draw-Shape $ink (148,207, 123,166, 173,166)
    } else {
        $lens = [Pen]::new([ColorTranslator]::FromHtml($ink), 12)
        $canvas.DrawEllipse($lens, 72, 43, 123, 123)
        $lens.Dispose()
        Draw-Stroke $ink 20 181 151 228 198
        Draw-Stroke $ink 10 103 105 164 105
        if ($mode[0] -eq 'In') { Draw-Stroke $ink 10 133 75 133 135 }
    }
    Draw-Label $mode[1] 304 120 261 109 $ink
    Save-Panel $mode[0]
}
New-Panel 640 250 $gold
Draw-Label '视角复位' 121 125 398 97 $ink
Save-Panel 'Center'

New-Panel 920 250 '#426753'
Draw-Stroke $cream 14 105 125 235 125
Draw-Stroke $cream 14 105 125 159 73
Draw-Stroke $cream 14 105 125 159 177
Draw-Label '返回沙盘' 315 125 495 116 $cream
Save-Panel 'Leave'

foreach ($heightAction in @(@('Lift','升高'), @('Lower','降低'))) {
    New-Panel 640 250 '#D6E7F0'
    Draw-Stroke $ink 12 149 75 149 175
    if ($heightAction[0] -eq 'Lift') {
        Draw-Shape $ink (90,116, 149,52, 208,116)
        Draw-Stroke $ink 9 92 198 206 198
    } else {
        Draw-Shape $ink (90,134, 149,198, 208,134)
        Draw-Stroke $ink 9 92 52 206 52
    }
    Draw-Label $heightAction[1] 304 120 261 109 $ink
    Save-Panel $heightAction[0]
}

New-Panel 860 250 '#426753'
foreach ($x in @(88,142)) {
    foreach ($y in @(75,125,175)) { Draw-Disc $cream $x $y 12 }
}
Draw-Label '拖动界面' 250 125 516 111 $cream
Save-Panel 'Handle'
New-Panel 470 250 $cream
$turn = [Pen]::new([ColorTranslator]::FromHtml($ink), 11)
$canvas.DrawArc($turn, 52, 69, 111, 111, -116, 295)
$turn.Dispose()
Draw-Shape $ink (35,60, 38,126, 101,95)
Draw-Label '归位' 206 125 221 97 $ink
Save-Panel 'Home'
. "$PSScriptRoot\DrawBook.ps1"
$font.Dispose()
$fonts.Dispose()
Write-Output "PICO labels rendered with $family to $output"
