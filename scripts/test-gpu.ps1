param([string]$FFmpegDirectory="",[int]$Duration=5,[string]$OutputDirectory="work/gpu-verification")
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if($Duration -lt 3 -or $Duration -gt 60){throw 'Duration must be 3..60 seconds.'}
$out=[IO.Path]::GetFullPath((Join-Path $root $OutputDirectory));New-Item -ItemType Directory -Force $out | Out-Null
$dll=Join-Path $root 'src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll'
$common=@($dll,'gpu-probe','--stats',(Join-Path $out 'gpu-probe.json'))
if($FFmpegDirectory){$common+=@('--native-path',$FFmpegDirectory)}
& dotnet @common *> (Join-Path $out 'probe.log');if($LASTEXITCODE -ne 0){throw 'GPU probe failed'}
$probes=Get-Content (Join-Path $out 'gpu-probe.json') | ConvertFrom-Json
$runs=@(
    @{name='cpu';codec='H264';encoder='libx264';decoder='software'},
    @{name='nvenc-cpu';codec='H264';encoder='h264_nvenc';decoder='software'},
    @{name='nvenc-readback';codec='H264';encoder='h264_nvenc';decoder='d3d11va'},
    @{name='nvenc-direct';codec='H264';encoder='h264_nvenc';decoder='d3d11va-direct'},
    @{name='hevc-direct';codec='H265';encoder='hevc_nvenc';decoder='d3d11va-direct'},
    @{name='qsv-direct';codec='H264';encoder='h264_qsv';decoder='d3d11va-direct'},
    @{name='hevc-qsv-direct';codec='H265';encoder='hevc_qsv';decoder='d3d11va-direct'})
$results=@();$port=15920
foreach($run in $runs){
    if(!($probes | Where-Object {$_.Codec -eq $run.codec -and $_.Mode -eq $run.encoder -and $_.Available}) -or !($probes | Where-Object {$_.Codec -eq $run.codec -and $_.Mode -eq $run.decoder -and $_.Available})){
        $results+=@{name=$run.name;skipped=$true;reason='Requested mode unavailable in actual probe'};continue
    }
    $report=Join-Path $out "$($run.name).json"
    $arguments=@($dll,'loopback','--transport','transport.rtp2110','--codec',$run.codec,'--encoder',$run.encoder,'--decoder',$run.decoder,'--width','1920','--height','1080','--fps','30','--encoder-threads','4','--decoder-threads','4','--rtp-frame-bytes','262144','--port',"$port",'--duration',"$Duration",'--stats',$report)
    if($FFmpegDirectory){$arguments+=@('--native-path',$FFmpegDirectory)}
    # Quote each argument explicitly for Windows Start-Process, including paths with spaces.
    $quoted=$arguments | ForEach-Object {'"'+($_ -replace '"','\"')+'"'}
    $process=Start-Process dotnet -ArgumentList $quoted -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $out "$($run.name).log") -RedirectStandardError (Join-Path $out "$($run.name).err")
    if(!$process.WaitForExit(($Duration+30)*1000)){Stop-Process -Id $process.Id;throw "$($run.name) timed out"}
    $r=Get-Content $report | ConvertFrom-Json
    $results+=@{name=$run.name;exitCode=$process.ExitCode;frames=$r.frames;txError=$r.txError;rxError=$r.rxError;cpuSeconds=$process.TotalProcessorTime.TotalSeconds;wallSeconds=($process.ExitTime-$process.StartTime).TotalSeconds;decoder=$run.decoder;encoder=$run.encoder;codec=$run.codec;validation=if($run.decoder -eq 'd3d11va-direct'){'GPU texture descriptors; no pixel readback or GUI display in this run'}else{'decoded CPU BGRA checksum'}}
    $port+=4
    if($process.ExitCode -ne 0){$results | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $out 'comparison.json');throw "$($run.name) failed"}
}
$results | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $out 'comparison.json')
$results | ForEach-Object {[pscustomobject]$_} | Format-Table name,frames,cpuSeconds,wallSeconds,exitCode
