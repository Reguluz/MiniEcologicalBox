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
        $gpu = @('--path', '.', '--display-driver', 'windows', '--rendering-driver', 'vulkan', '--audio-driver', 'Dummy', '--minimize-window')
        Invoke-SpatialGodot 'desktop-import' $project ($gpu + @('--editor', '--import'))
        # Do not read or change the desktop player's save files.
        $env:APPDATA = (New-Item -ItemType Directory -Path "$build\bake-profile" -Force).FullName
        Invoke-SpatialGodot 'bake' $project ($gpu + 'res://Scripts/PicoBake/BakeScenarios.tscn')
        $env:APPDATA = $oldAppData
        if (!(Select-String -LiteralPath "$logs\bake.log" -Pattern 'PICO bake complete' -Quiet)) {
            throw 'Terrain bake did not finish.'
        }
    }
    & "$PSScriptRoot\tools\DrawLabels.ps1"
    $cli = @('--headless', '--path', '.')
    Invoke-SpatialGodot 'compose' $PSScriptRoot ($cli + @('--script', 'res://tools/Compose.gd'))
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
        }
        if (!$archive.GetEntry('lib/arm64-v8a/libgodot_android.so')) { throw 'Missing ARM64 engine.' }
    }
    finally { $archive.Dispose() }
    Invoke-SpatialGodot 'test' $logs @('--headless', '--main-pack', "$logs\spatial_runtime.pck", '--script', "$PSScriptRoot\tools\TestRuntime.gd", '--fixed-fps', '60', '--quit-after', '720', '--', "$logs\scene.json")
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
