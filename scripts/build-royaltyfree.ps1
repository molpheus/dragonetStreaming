param([string]$Configuration='Release',[switch]$InstallDependencies)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$vcpkg=Join-Path $root 'work/royalty-free/vcpkg'
$revision='828c4e248a7f60233c957a81b24559d30b2235dc'
Push-Location $root
try {
    if($InstallDependencies) {
        if(-not (Test-Path "$vcpkg/.git")) {
            git clone https://github.com/microsoft/vcpkg.git $vcpkg
            if($LASTEXITCODE -ne 0){throw 'vcpkg clone failed'}
            git -C $vcpkg checkout --detach $revision
            if($LASTEXITCODE -ne 0){throw 'vcpkg checkout failed'}
        }
        if((git -C $vcpkg rev-parse HEAD) -ne $revision){throw "Use pinned vcpkg revision $revision in $vcpkg"}
        if(-not (Test-Path "$vcpkg/vcpkg.exe")) {
            & "$vcpkg/bootstrap-vcpkg.bat" -disableMetrics
            if($LASTEXITCODE -ne 0){throw 'vcpkg bootstrap failed'}
        }
        & "$vcpkg/vcpkg.exe" install aom:x64-windows-static libvpx:x64-windows-static --binarysource=clear
        if($LASTEXITCODE -ne 0){throw 'Native codec dependencies failed'}
    }
    $installed=Join-Path $vcpkg 'installed/x64-windows-static'
    if(-not (Test-Path "$installed/include/aom/aom_encoder.h") -or -not (Test-Path "$installed/include/vpx/vpx_encoder.h")) {
        throw 'First run scripts/build-royaltyfree.ps1 -InstallDependencies (network, Visual Studio C++ and CMake required).'
    }
    cmake --fresh -S src/Dragonet.Codec.RoyaltyFree/Interop -B artifacts/royaltyfree-build -A x64 "-DCMAKE_PREFIX_PATH=$installed"
    if($LASTEXITCODE -ne 0){throw 'Native codec configure failed'}
    cmake --build artifacts/royaltyfree-build --config $Configuration --parallel
    if($LASTEXITCODE -ne 0){throw 'Native codec build failed'}
    $out=Join-Path $root 'artifacts/royaltyfree-native'
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item "artifacts/royaltyfree-build/$Configuration/DragonetRoyaltyFree.dll" $out -Force
    Write-Host "Native codecs: $out"
} finally {Pop-Location}
