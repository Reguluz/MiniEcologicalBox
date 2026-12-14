[CmdletBinding()]
param(
    [string]$Godot = $env:GODOT4_MONO,
    [string]$JavaHome = $env:JAVA_HOME,
    [string]$AndroidSdk = $env:ANDROID_HOME,
    [switch]$SkipBake
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$build = Join-Path $PSScriptRoot 'build'
$scene = Join-Path $build 'pico_spatial'
$logs = Join-Path $build 'logs'
$pack = Join-Path $scene 'runtime.pck'
$toolsFile = Join-Path $build 'toolchain.json'
if (Test-Path -LiteralPath $toolsFile) {
    $local = Get-Content -LiteralPath $toolsFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$Godot) { $Godot = $local.Godot }
    if (!$JavaHome) { $JavaHome = $local.JavaHome }
    if (!$AndroidSdk) { $AndroidSdk = $local.AndroidSdk }
}
if (!$AndroidSdk) { $AndroidSdk = $env:ANDROID_SDK_ROOT }
if (!$Godot -or !$JavaHome -or !$AndroidSdk) {
    throw 'Supply -Godot, -JavaHome and -AndroidSdk. See README.md for supported versions.'
}
$Godot = (Resolve-Path -LiteralPath ($Godot -replace '_console\.exe$', '.exe')).Path
$signer = Join-Path $AndroidSdk 'build-tools\35.0.0\apksigner.bat'
foreach ($file in @("$JavaHome\bin\java.exe", "$AndroidSdk\platforms\android-36\android.jar", $signer)) {
    if (!(Test-Path -LiteralPath $file)) { throw "Missing build tool: $file" }
}
New-Item -ItemType Directory -Path $scene,$logs -Force | Out-Null

function Invoke-SpatialGodot([string]$name, [string]$directory, [string[]]$arguments) {
    Write-Host "Godot - $name"
    $out = Join-Path $logs "$name.log"
    $err = Join-Path $logs "$name.err.log"
    $quoted = $arguments | ForEach-Object { '"' + $_ + '"' }
    $proc = Start-Process -FilePath $Godot -WindowStyle Hidden -WorkingDirectory $directory -ArgumentList $quoted -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    # Preserve the exit code on Windows PowerShell 5.1.
    $null = $proc.Handle
    $proc.WaitForExit()
    if ($proc.ExitCode -ne 0 -or (Select-String -LiteralPath $err -Pattern 'SCRIPT ERROR:|^ERROR:' -Quiet)) {
        Get-Content -LiteralPath $err -Tail 20
        throw "Godot step $name failed. See $logs"
    }
}

$oldJava, $oldSdk, $oldRoot, $oldAppData = $env:JAVA_HOME, $env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, $env:APPDATA
Push-Location $PSScriptRoot
try {
    $env:JAVA_HOME = $JavaHome
    $env:ANDROID_HOME = $env:ANDROID_SDK_ROOT = $AndroidSdk
    if (!$SkipBake) {
        & dotnet build "$project\InModifiedYear.csproj" --nologo
        if ($LASTEXITCODE) { throw 'C# compilation failed.' }
        # Bake only model arrays. The headset generates the terrain and vegetation.
        $env:APPDATA = (New-Item -ItemType Directory -Path "$build\bake-profile" -Force).FullName
        Invoke-SpatialGodot 'bake' $project @('--headless', '--path', '.', 'res://Scripts/PicoBake/BakeScenarios.tscn')
        $env:APPDATA = $oldAppData
        if (!(Select-String -LiteralPath "$logs\bake.log" -Pattern 'PICO bake complete' -Quiet)) {
            throw 'Species bake did not finish.'
        }
    }
    # This is a standalone Godot project, so res:// cannot resolve the PC
    # project's audio bank. Import from the same sources with no second copy in Git.
    $generated = Join-Path $PSScriptRoot 'Generated'
    $audio = New-Item -ItemType Directory -Path "$generated\Audio" -Force
    Copy-Item -LiteralPath "$project\default_bus_layout.tres" -Destination $generated
    Copy-Item -LiteralPath "$project\Resources\Audio\foley.cfg" -Destination $audio.FullName
    Get-ChildItem -LiteralPath "$project\Resources\Audio" -Filter '*.wav' -File | Copy-Item -Destination $audio.FullName
    & "$PSScriptRoot\tools\DrawLabels.ps1"
    $cli = @('--headless', '--path', '.')
    $compute = @('--display-driver', 'windows', '--rendering-driver', 'vulkan', '--rendering-method', 'mobile',
        '--disable-render-loop', '--audio-driver', 'Dummy')
    Invoke-SpatialGodot 'watershed' $PSScriptRoot ($compute + @('--path', '.', '--script', 'res://tools/BakeWatershed.gd'))
    Invoke-SpatialGodot 'compose' $PSScriptRoot ($compute + @('--path', '.', '--script', 'res://tools/Compose.gd'))
    Invoke-SpatialGodot 'import' $PSScriptRoot ($cli + @('--editor', '--import'))
    Invoke-SpatialGodot 'export' $PSScriptRoot ($cli + @('--export-pack', 'PICO Spatial Runtime', $pack, '--', '--pico-main-scene', 'res://Generated/Runtime.tscn'))
    & .\native\gradlew.bat -p native :app:testDebugUnitTest :app:assembleDebug --console=plain "-PspatialSceneDir=$scene" "-PspatialRuntimePack=$pack"
    if ($LASTEXITCODE) { throw 'PICO Android build failed.' }
    $apk = Join-Path $PSScriptRoot 'native\app\build\outputs\apk\debug\app-debug.apk'
    & $signer verify --verbose $apk
    if ($LASTEXITCODE) { throw 'APK signature verification failed.' }
    & "$AndroidSdk\build-tools\35.0.0\zipalign.exe" -c -P 16 4 $apk
    if ($LASTEXITCODE) { throw 'APK alignment verification failed.' }
    # Test what Gradle actually packaged, from a working directory with no
    # project scripts. Otherwise the editor can silently use unpackaged files.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($apk)
    try {
        foreach ($asset in 'scene.json', 'spatial_runtime.pck') {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry("assets/$asset"), "$logs\$asset", $true)
        }
        $manifest = Get-Content -LiteralPath "$logs\scene.json" -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($node in $manifest.nodes) {
            if ($node.mesh.kind -eq 'glb' -and !$archive.GetEntry("assets/$($node.mesh.path)")) {
                throw "Missing GLB for $($node.id)"
            }
            if ($node.id -eq 'Tilt/Turntable/Landscape') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry("assets/$($node.mesh.path)"), "$logs\initial.glb", $true)
            }
        }
        if (!$archive.GetEntry('lib/arm64-v8a/libgodot_android.so')) { throw 'Missing ARM64 engine.' }
    }
    finally { $archive.Dispose() }
    $env:APPDATA = (New-Item -ItemType Directory -Path "$build\test-profile" -Force).FullName
    Invoke-SpatialGodot 'test' $logs ($compute + @('--main-pack', "$logs\spatial_runtime.pck", '--script', "$PSScriptRoot\tools\TestRuntime.gd", '--max-fps', '120', '--quit-after', '7200', '--', "$logs\scene.json", "$logs\initial.glb"))
    $env:APPDATA = $oldAppData
    if (!(Select-String -LiteralPath "$logs\test.log" -Pattern 'PICO_RUNTIME_PASS' -Quiet)) {
        throw 'Runtime test did not finish.'
    }
    $export = New-Item -ItemType Directory -Path "$project\Export" -Force
    $output = Join-Path $export.FullName 'InModifiedYear-PICO.apk'
    Copy-Item -LiteralPath $apk -Destination $output
    Get-FileHash -LiteralPath $output -Algorithm SHA256 | Format-List
}
finally {
    $env:JAVA_HOME, $env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, $env:APPDATA = $oldJava, $oldSdk, $oldRoot, $oldAppData
    Pop-Location
}
