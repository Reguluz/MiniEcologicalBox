# Return one label record per visible PICO model, in the runtime's page order.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Join-Path $PSScriptRoot '..\..'
$guide = Get-Content -LiteralPath "$PSScriptRoot\..\Ecobox\FieldGuide.gd" -Encoding UTF8 -Raw
$keys = [regex]::Match($guide, '(?s)const KEYS := (\[.*?\])').Groups[1].Value | ConvertFrom-Json
if (!$keys) { throw 'No PICO field guide keys found.' }

# Clues describe Habitat.gd placement. The ideal temperatures on the same
# cards come directly from the PC niche data, not the placement thresholds.
$clues = @{
    beech = '在温暖湿润的林间寻找'
    desert_grass = '留意干燥开阔的草地'
    edelweiss = '在寒冷山坡寻找小花'
    kobresia = '留意高寒地带的矮草'
    mangrove = '沿温暖的浅滩和低岸寻找'
    meadow_grass = '寻找湿度适中的草地'
    populus = '留意干旱地带的水边'
    reed = '在浅水里寻找高草'
    saxoul = '寻找干旱地带的矮树'
    sea_buckthorn = '留意草地间的灌丛'
    spruce = '寻找凉爽山地的针叶树'
    blue_sheep = '留意高寒地带的缓坡'
    corsac_fox = '在干旱地带的平地寻找'
    egret = '沿温暖的浅水岸边寻找'
    sea_otter = '在凉爽的近岸水域寻找'
    seagull = '留意托盘上空的鸥群'
    sika_deer = '留意温暖林地旁的空地'
    sky_eagle = '寻找上空盘旋的猛禽'
    acacia = '留意温暖偏干的疏林'
    date_palm = '寻找暖热荒漠中的湿地'
    emergent = '留意湿热雨林里的高树'
    palm = '在暖热的低岸寻找棕榈'
    saguaro = '在炎热干燥的荒地寻找'
}

# Form DisplayName fields are model identifiers. Use the localized journal
# names and the enclosing resource's plant as the host.
$journal = Get-Content -LiteralPath "$project\Scripts\Journal\SpeciesJournal.cs" -Encoding UTF8 -Raw
$forms = @{}
foreach ($match in [regex]::Matches($journal, '"(visual:\w+)"\s*=>\s*"([^"]+)"')) {
    $forms.Add($match.Groups[1].Value, $match.Groups[2].Value)
}
$entries = @{}
foreach ($file in Get-ChildItem -LiteralPath "$project\Resources\Species" -Filter '*.tres' -File) {
    $text = Get-Content -LiteralPath $file.FullName -Encoding UTF8 -Raw
    $parts = $text -split '(?m)^\[(?:sub_resource .+?|resource)\]\r?\n'
    $plant = [regex]::Match($parts[-1], '(?m)^DisplayName = "([^"]+)"').Groups[1].Value
    foreach ($part in $parts) {
        if ($part -notmatch '(?m)^ProceduralModelId = "([^"]+)"') { continue }
        $key = $Matches[1]
        if ($key -notin $keys) { continue }
        $id = [regex]::Match($part, '(?m)^Id = "([^"]+)"').Groups[1].Value
        $name = $plant
        $hostName = ''
        $section = '植物'
        if ($id.StartsWith('visual:')) {
            $section = '伴生形态'
            $name = $forms[$id]
            $hostName = $plant
        } elseif ($part -match '(?m)^CategoryId = "animal"') {
            $section = '动物'
        }
        $temps = [regex]::Match($part, '(?m)^TemperatureRangeC = Vector4\(([^)]+)\)').Groups[1].Value -split ',\s*'
        if (!$id -or !$name -or !$clues[$key] -or $temps.Length -ne 4) {
            throw "Missing field guide data for $key."
        }
        $range = if ($temps[1] -eq $temps[2]) { "$($temps[1])°C" } else { "$($temps[1])～$($temps[2])°C" }
        if ($range.Length -gt 12 -or $clues[$key].Length -gt 13) { throw "Oversize PICO card for $key." }
        $entries.Add($key, [PSCustomObject]@{
            Index = [array]::IndexOf($keys, $key)
            Key = $key
            Id = $id
            Name = $name
            Section = $section
            Hint = $clues[$key]
            Range = $range
            Host = $hostName
        })
    }
}
foreach ($key in $keys) {
    if (!$entries.ContainsKey($key)) { throw "Missing PICO species resource for $key." }
    $entries[$key]
}
