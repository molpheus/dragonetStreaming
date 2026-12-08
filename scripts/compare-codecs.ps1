param([int]$Width=640,[int]$Height=360,[int]$Fps=30,[int]$Bitrate=2000000,[int]$Threads=1,[int]$Duration=10,[string]$FFmpegDirectory='',[string]$Configuration='Release')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if($Duration -lt 1){throw 'Duration must be at least 1 second'}
    $hostDll="src/Dragonet.Headless/bin/$Configuration/net10.0/Dragonet.Headless.dll"
    if(-not (Test-Path $hostDll)){throw 'Run scripts/build.ps1 first'}
    $out=Join-Path $root ('artifacts/codec-comparison/'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    New-Item -ItemType Directory -Force $out | Out-Null
    $codecs=@('Vp8','Vp9','Av1');if($FFmpegDirectory){$codecs+=@('H264','H265')}
    $summary=@();$port=19600
    foreach($codec in $codecs) {
        $reportPath=Join-Path $out "$codec.json"
        $arguments=@($hostDll,'loopback','--codec',$codec,'--width',$Width,'--height',$Height,'--fps',$Fps,'--bitrate',$Bitrate,'--encoder-threads',$Threads,'--decoder-threads',$Threads,'--duration',$Duration,'--port',$port,'--stats',$reportPath)
        if($codec -in @('H264','H265')){$arguments+=@('--native-path',$FFmpegDirectory)}
        dotnet @arguments > (Join-Path $out "$codec.stdout.json")
        if($LASTEXITCODE -ne 0){throw "$codec failed; see $out"}
        $report=Get-Content $reportPath -Raw | ConvertFrom-Json
        $encoder=@($report.tx | Where-Object {$null -ne $_.Timings.encode_ms}) | Select-Object -First 1
        $decoder=@($report.rx | Where-Object {$null -ne $_.Timings.decode_ms}) | Select-Object -First 1
        $transport=@($report.tx | Where-Object {$null -ne $_.Counters.sent_bytes}) | Select-Object -First 1
        $payloadBytes=[long]$transport.Counters.sent_bytes-64*[long]$transport.Counters.sent_packets
        $sentFrames=[long]$transport.Counters.sent_frames
        $meanBytes=if($sentFrames -gt 0){$payloadBytes/$sentFrames}else{0}
        $summary+=[ordered]@{codec=$codec;receivedFrames=$report.frames;sentFrames=$sentFrames;durationSeconds=$Duration;encodeMs=$encoder.Timings.encode_ms;decodeMs=$decoder.Timings.decode_ms;sentPayloadBytes=$payloadBytes;meanCompressedFrameBytes=$meanBytes;payloadMbps=$payloadBytes*8/$Duration/1000000;settings=$report.settings}
        $port+=10
    }
    $summary | ConvertTo-Json -Depth 16 | Set-Content "$out/summary.json" -Encoding utf8
    Write-Host "Comparison: $out/summary.json"
} finally {Pop-Location}
