param(
    [Parameter(Mandatory=$true)][string]$ObsSdkDirectory,
    [string]$Configuration='Release',
    [string]$CMake='cmake'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out=Join-Path $root 'artifacts/Dragonet.OBS'
    & $CMake -S src/Dragonet.ObsPlugin -B artifacts/obs-build -A x64 "-DCMAKE_PREFIX_PATH=$ObsSdkDirectory"
    if($LASTEXITCODE -ne 0){throw 'OBS native configure failed. Supply an installed libobs SDK (libobsConfig.cmake and dependencies).'}
    & $CMake --build artifacts/obs-build --config $Configuration
    if($LASTEXITCODE -ne 0){throw 'OBS native build failed'}
    & $CMake --install artifacts/obs-build --config $Configuration --prefix $out
    if($LASTEXITCODE -ne 0){throw 'OBS native staging failed'}
    $bridge=Join-Path $out 'data/obs-plugins/obs-dragonet/bridge'
    dotnet publish src/Dragonet.ObsBridge -c $Configuration -r win-x64 --self-contained true -o $bridge
    if($LASTEXITCODE -ne 0){throw 'OBS receiver publish failed'}
    & "$PSScriptRoot/build-royaltyfree.ps1" -Configuration $Configuration
    foreach($plugin in @('Dragonet.Transport.Udp','Dragonet.Transport.Rtp','Dragonet.Codec.Raw','Dragonet.Codec.FFmpeg','Dragonet.Codec.RoyaltyFree')) {
        dotnet build "src/$plugin" -c $Configuration
        if($LASTEXITCODE -ne 0){throw "Plugin build failed: $plugin"}
        $src=Join-Path $root "src/$plugin/bin/$Configuration/net10.0"
        $dest=Join-Path $bridge "plugins/$plugin"
        New-Item -ItemType Directory -Force $dest | Out-Null
        Copy-Item "$src/$plugin.dll","$src/$plugin.deps.json" $dest -Force
        if($plugin -eq 'Dragonet.Codec.FFmpeg') {
            Copy-Item "$src/FFmpeg.AutoGen.dll",'docs/licenses/FFmpeg.AutoGen-8.1.0.LICENSE.txt' $dest -Force
        }
        if($plugin -eq 'Dragonet.Codec.RoyaltyFree') {
            New-Item -ItemType Directory -Force "$dest/native" | Out-Null
            Copy-Item artifacts/royaltyfree-native/DragonetRoyaltyFree.dll "$dest/native" -Force
            Copy-Item docs/licenses/royaltyfree "$dest/licenses" -Recurse -Force
        }
    }
    Copy-Item docs/obs/receive-*.json,docs/OBS_INPUT.md,docs/OBS_SETTINGS_JSON.md,docs/ST2110_MIGRATION.md,THIRD_PARTY.md,LICENSE $out -Force
    New-Item -ItemType Directory -Force "$out/licenses" | Out-Null
    Copy-Item docs/licenses/obs "$out/licenses/obs" -Recurse -Force
    Write-Host "OBS plugin files: $out"
} finally {Pop-Location}
