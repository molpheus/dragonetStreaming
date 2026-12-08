param(
    [string]$FFmpegDirectory='',
    [ValidateRange(1,3600)][int]$Duration=10,
    [ValidateSet('H264','H265','Vp8','Vp9','Av1')][string[]]$Codecs=@('H264','H265'),
    [string[]]$Resolutions=@('1920x1080','3840x2160'),
    [ValidateRange(1,60)][int[]]$Fps=@(30,60),
    [ValidateRange(100000,800000000)][int]$Bitrate=20000000,
    [ValidateRange(1,64)][int]$Threads=1,
    [ValidateRange(1,20)][int]$Repeats=1,
    [string]$OutputDirectory='',
    [string]$ProcessorName=$env:PROCESSOR_IDENTIFIER
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $hostDll='src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll'
    if(-not (Test-Path $hostDll)){throw 'Build and stage the Release headless host/plugins first. See DEVELOPMENT.md.'}
    foreach($resolution in $Resolutions){
        if($resolution -notmatch '^(\d+)x(\d+)$'){throw "Invalid resolution: $resolution"}
        $w=[int]$Matches[1];$h=[int]$Matches[2]
        if($w -lt 16 -or $w -gt 3840 -or $h -lt 16 -or $h -gt 2160 -or $w%2 -or $h%2){throw "Unsupported resolution: $resolution"}
    }
    if($FFmpegDirectory){$FFmpegDirectory=(Resolve-Path -LiteralPath $FFmpegDirectory).Path}
    if(-not $OutputDirectory){$OutputDirectory='artifacts/measurements/'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff')}
    $out=[IO.Path]::GetFullPath($OutputDirectory)
    if(Test-Path $out){throw "Measurement directory already exists: $out"}
    New-Item -ItemType Directory -Path $out | Out-Null
    $ffmpegVersion=$null
    if($FFmpegDirectory -and (Test-Path "$FFmpegDirectory/ffmpeg.exe")){
        $ffmpegInfo=@(& "$FFmpegDirectory/ffmpeg.exe" -version 2>&1 | ForEach-Object {"$_"})
        $ffmpegInfo | Set-Content "$out/ffmpeg-version.txt" -Encoding utf8
        $ffmpegVersion=$ffmpegInfo[0]
    }
    $hashes=@(Get-ChildItem (Split-Path $hostDll -Parent) -Recurse -File | Where-Object {$_.Name -match '^(Dragonet[.].*|DragonetRoyaltyFree|FFmpeg.AutoGen)[.]dll$'} | ForEach-Object {
        [ordered]@{path=[IO.Path]::GetRelativePath((Split-Path $hostDll -Parent),$_.FullName).Replace('\','/');sha256=(Get-FileHash $_.FullName).Hash}
    })
    $nativeHashes=@();if($FFmpegDirectory){$nativeHashes=@(Get-ChildItem $FFmpegDirectory -Filter *.dll | ForEach-Object {[ordered]@{name=$_.Name;sha256=(Get-FileHash $_.FullName).Hash}})}
    $environment=[ordered]@{
        schemaVersion=1;measuredUtc=[DateTime]::UtcNow.ToString('O');sourceCommit=(git rev-parse HEAD);workingTreeDirty=([bool](git status --porcelain))
        os=[Environment]::OSVersion.VersionString;architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        processor=$ProcessorName;logicalProcessors=[Environment]::ProcessorCount;dotnetSdk=(dotnet --version)
        installedNetRuntimes=@(dotnet --list-runtimes | ForEach-Object {($_ -split ' \[')[0]})
        ffmpegVersion=$ffmpegVersion;binaryHashes=$hashes;ffmpegNativeHashes=$nativeHashes
        measurement=[ordered]@{transport='DNET/UDP';endpoint='127.0.0.1';input='input.test';output='CPU BGRA checksum';audio=$false;durationSeconds=$Duration;threads=$Threads;targetBitrate=$Bitrate;pacingBps=900000000;jitterMs=30;gop='approximately 0.5s';warmupExcluded=$false;repeats=$Repeats;cpuUtilizationMeasured=$false;gpuMeasured=$false}
    }
    $environment | ConvertTo-Json -Depth 12 | Set-Content "$out/environment.json" -Encoding utf8
    $summary=@();$port=19700
    foreach($codec in $Codecs){foreach($resolution in $Resolutions){foreach($rate in $Fps){for($repeat=1;$repeat -le $Repeats;$repeat++){
        $dimensions=$resolution.Split('x');$name="$codec-$resolution-$rate-run$repeat"
        $reportPath=Join-Path $out "$name.json"
        $options=@($hostDll,'loopback','--duration',$Duration,'--codec',$codec,'--width',$dimensions[0],'--height',$dimensions[1],'--fps',$rate,'--bitrate',$Bitrate,'--encoder-threads',$Threads,'--decoder-threads',$Threads,'--pacing',900000000,'--jitter',30,'--port',$port,'--stats',$reportPath)
        if($codec -in @('H264','H265') -and $FFmpegDirectory){$options+=@('--native-path',$FFmpegDirectory)}
        $timer=[Diagnostics.Stopwatch]::StartNew()
        dotnet @options 1> "$out/$name.stdout.json" 2> "$out/$name.stderr.log"
        $exitCode=$LASTEXITCODE;$timer.Stop()
        $record=[ordered]@{condition=$name;codec=$codec;width=[int]$dimensions[0];height=[int]$dimensions[1];fps=$rate;repeat=$repeat;durationSeconds=$Duration;targetFrames=$rate*$Duration;targetBitrate=$Bitrate;threads=$Threads;exitCode=$exitCode;processWallSeconds=$timer.Elapsed.TotalSeconds;reportFile="$name.json";reportAvailable=$false}
        if(Test-Path $reportPath){
            $report=Get-Content $reportPath -Raw | ConvertFrom-Json
            $encoder=@($report.tx | Where-Object {$null -ne $_.Timings.encode_ms})|Select-Object -First 1
            $decoder=@($report.rx | Where-Object {$null -ne $_.Timings.decode_ms})|Select-Object -First 1
            $transport=@($report.tx | Where-Object {$null -ne $_.Counters.sent_bytes})|Select-Object -First 1
            $receiver=@($report.rx | Where-Object {$null -ne $_.Timings.receive_to_present_ms})|Select-Object -First 1
            $record.reportAvailable=$true
            $record.sentFrames=[long]$transport.Counters.sent_frames;$record.checksumFrames=[long]$report.frames
            $record.framesPerRequestedSecond=$report.frames/$Duration
            $record.encodeMs=$encoder.Timings.encode_ms;$record.decodeMs=$decoder.Timings.decode_ms
            $record.receiveToChecksumMs=$receiver.Timings.receive_to_present_ms
            $record.captureToChecksumMs=$report.display.Timings.loopback_capture_to_checksum_ms
            $record.txQueueDropped=[long](($report.tx | ForEach-Object {$_.Counters.queue_dropped} | Measure-Object -Sum).Sum)
            $record.decodeErrors=[long](($report.rx | ForEach-Object {$_.Counters.decode_errors} | Measure-Object -Sum).Sum)
            $record.sentPayloadBytes=[long]$transport.Counters.sent_bytes-64*[long]$transport.Counters.sent_packets
            $record.payloadMbps=$record.sentPayloadBytes*8/$Duration/1000000
            $record.txError=$report.txError;$record.rxError=$report.rxError
        }
        $summary+=$record
        ConvertTo-Json -InputObject @($summary) -Depth 12 | Set-Content "$out/summary.json" -Encoding utf8
        Write-Host "$name exit=$exitCode frames=$($record.checksumFrames)/$($record.targetFrames) (nonzero frames alone do not prove sustained target FPS)"
        $port++;if($port -gt 25000){$port=19700}
    }}}}
    Write-Host "Measurements: $out/summary.json"
    if($summary | Where-Object {$_.exitCode -ne 0 -or -not $_.reportAvailable}){throw "Some measurements failed; inspect $out/summary.json and logs"}
}finally{Pop-Location}
