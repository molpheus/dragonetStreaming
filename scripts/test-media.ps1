param(
    [Parameter(Mandatory=$true)][string]$FFmpegDirectory,
    [string]$Configuration="Release",
    [string]$ResultDirectory="artifacts/media-tests"
)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
$previousNativePath=$env:DRAGONET_FFMPEG_PATH
Push-Location $root
try {
    $nativePath=(Resolve-Path -LiteralPath $FFmpegDirectory).Path
    foreach($library in @("avcodec-62.dll","avutil-60.dll","swscale-9.dll","avformat-62.dll","swresample-6.dll")) {
        if(-not (Test-Path -LiteralPath (Join-Path $nativePath $library) -PathType Leaf)) {
            throw "FFmpeg 8.1 shared DLL missing: $library in $nativePath"
        }
    }
    $env:DRAGONET_FFMPEG_PATH=$nativePath
    # Avoid build-worker/compiler-server IPC; run the test host as a separate step.
    dotnet build tests/Dragonet.MediaTests/Dragonet.MediaTests.csproj -c $Configuration -m:1 -nr:false -p:UseSharedCompilation=false
    if($LASTEXITCODE -ne 0){throw "Media test build failed"}
    dotnet test tests/Dragonet.MediaTests/Dragonet.MediaTests.csproj -c $Configuration --no-build --no-restore -m:1 --blame-hang-timeout 60s --blame-hang-dump-type none --logger "trx;LogFileName=media.trx" --results-directory $ResultDirectory
    if($LASTEXITCODE -ne 0){throw "Media tests failed or timed out; inspect $ResultDirectory"}
} finally {
    $env:DRAGONET_FFMPEG_PATH=$previousNativePath
    Pop-Location
}
