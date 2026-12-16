# Dot-sourced by DrawLabels.ps1 while its shared font and drawing helpers are alive.
$bookEntries = @(& "$PSScriptRoot\BakeFieldGuide.ps1")
$leafInk = '#365D46'
$rust = '#914B2E'
$wash = '#E5E9BF'

# Open field notebook, with a sprig tucked between the pages.
New-Panel 1110 250 $mint
Draw-Shape $ink (102,68, 199,80, 227,98, 254,79, 350,68, 350,195, 263,196, 227,214, 189,196, 102,195)
Draw-Shape $cream (115,47, 174,55, 219,78, 219,192, 175,173, 115,166)
Draw-Shape $cream (235,78, 272,55, 337,47, 337,166, 278,173, 235,192)
Draw-Stroke $leafInk 7 252 150 296 88
Draw-Shape $leafInk (275,120, 278,95, 293,79, 317,70, 309,96, 294,114)
Draw-Stroke '#AD7543' 6 139 98 192 109
Draw-Stroke '#AD7543' 6 139 128 175 135
Draw-Label '生态图鉴' 446 125 546 131 $ink
Save-Panel 'BookTab'

# The leaf occupies 488 × 360 mm at 2.5 px/mm. Leave the header digits,
# specimen, notes, status and controls free for separately switched nodes.
New-Panel 1220 900 $cream
Draw-Shape '#F9E3B2' (0,0, 45,0, 51,380, 42,900, 0,900)
foreach ($y in 198,362,526,690) {
    Draw-Disc '#C09966' 39 $y 17
    Draw-Disc $ink 39 $y 12
    Draw-Stroke '#AD7543' 15 0 ($y+4) 39 $y
    Draw-Stroke '#E0AD62' 5 0 $y 37 ($y-4)
}
Draw-Disc $gold 119 92 53
Draw-Shape $leafInk (94,112, 96,77, 125,54, 162,50, 151,88, 132,110)
Draw-Stroke $cream 5 94 114 134 76
Draw-Stroke $leafInk 8 83 127 93 116
Draw-Label '生态图鉴' 206 90 415 89 $ink
Draw-Label '已见' 732 90 149 62 $leafInk
Draw-Label ("/ " + $bookEntries.Count) 1037 90 137 60 $ink
Draw-Stroke '#BD915C' 5 79 171 1154 171
Draw-Stroke '#CFA971' 3 79 179 802 179
Draw-Disc '#CAA365' 275 380 183
Draw-Disc $cream 275 380 177
Draw-Disc $wash 275 380 167
Draw-Shape '#CFD79C' (116,419, 175,455, 254,485, 337,462, 432,431, 404,484, 342,531, 269,545, 197,525, 146,480)
Draw-Shape '#88A260' (365,534, 379,495, 410,482, 403,513)
Draw-Shape $leafInk (387,549, 416,519, 452,521, 435,541)
Draw-Stroke '#7A8052' 5 338 562 433 528
Draw-Stroke '#CDA674' 4 79 707 1154 707
Save-Panel 'BookLeaf'

New-Panel 224 224 $wash
Draw-Label '？' 60 112 119 171 $leafInk
Save-Panel 'Mystery'

foreach ($entry in $bookEntries) {
    New-Panel 552 320 $cream
    $folio = '{0:00}  ·  {1}' -f ($entry.Index + 1), $entry.Section
    if ($entry.Host) { $folio += "  ·  $($entry.Host)" }
    Draw-Label $folio 24 39 504 32 $rust
    Draw-Label $entry.Name 24 115 504 74 $ink
    Draw-Label ('适温  ' + $entry.Range) 24 201 504 42 $leafInk
    Draw-Label $entry.Hint 24 275 504 40 $ink -regular
    Save-Panel "Page$($entry.Index)"
}

foreach ($stamp in @(@('Now','本盒可见',$mint,$leafInk), @('Seen','已发现',$gold,$ink),
                      @('Missing','尚未发现','#ECD9B7',$rust))) {
    New-Panel 450 111 $stamp[2]
    $left = if ($stamp[1].Length -eq 3) { 120 } else { 86 }
    Draw-Label $stamp[1] $left 55 285 69 $stamp[3]
    Save-Panel $stamp[0]
}
$places = @('西北部','北部','东北部','西部','中央','东部','西南部','南部','东南部','空中')
for ($i = 0; $i -lt $places.Count; $i++) {
    New-Panel 584 84 $cream
    Draw-Label ('初见  ·  ' + $places[$i]) 24 42 536 46 $rust
    Save-Panel "Place$i"
}
New-Panel 584 84 $cream
Draw-Label '换一盒，继续寻找' 24 42 536 46 $rust
Save-Panel 'Unknown'

New-Panel 360 164 $mint
Draw-Shape $leafInk (44,82, 94,42, 94,122)
Draw-Label '上页' 144 82 164 78 $ink
Save-Panel 'Back'
New-Panel 360 164 $mint
Draw-Shape $leafInk (316,82, 266,42, 266,122)
Draw-Label '下页' 62 82 164 78 $ink
Save-Panel 'Forward'
New-Panel 568 164 $gold
Draw-Label '本盒下一种' 91 82 390 78 $ink
Save-Panel 'Here'
New-Panel 320 164 '#F5D5AA'
Draw-Label '收起' 81 82 161 78 $ink
Save-Panel 'Close'
