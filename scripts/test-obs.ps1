param(
    [string]$ObsDirectory='C:/Program Files/obs-studio',
    [string]$Configuration='Release',
    [ValidateSet('Bgra','H264','H265')][string]$Codec='Bgra',
    [string]$NativePath='',
    [ValidateSet('Udp','Rtmp')][string]$Transport='Udp',
    [switch]$VideoOnly,
    [string]$CMake='cmake'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
$previousPath=$env:PATH
try {
    if($Transport -eq 'Rtmp' -and $Codec -ne 'H264'){throw 'RTMP requires -Codec H264'}
    if($Codec -ne 'Bgra' -and !(Test-Path (Join-Path $NativePath 'avcodec-62.dll'))){throw 'H264/H265 tests require -NativePath with FFmpeg 8.1 shared DLLs.'}
    # Run build-obs.ps1 first; reuse its SDK configuration for the native smoke executable.
    & $CMake -S src/Dragonet.ObsPlugin -B artifacts/obs-build -DDRAGONET_OBS_TESTS=ON
    if($LASTEXITCODE -ne 0){throw 'Smoke configure failed. Run build-obs.ps1 first.'}
    & $CMake --build artifacts/obs-build --config $Configuration
    if($LASTEXITCODE -ne 0){throw 'Smoke build failed'}
    dotnet build src/Dragonet.Headless -c $Configuration
    if($LASTEXITCODE -ne 0){throw 'Test sender build failed'}
    $plugins=Join-Path $root 'artifacts/obs-smoke-plugins'
    foreach($name in @('Dragonet.Input.Test','Dragonet.Transport.Udp','Dragonet.Codec.Raw','Dragonet.Codec.FFmpeg')) {
        dotnet build "src/$name" -c $Configuration
        if($LASTEXITCODE -ne 0){throw "Sender plugin build failed: $name"}
        $dest=Join-Path $plugins $name
        New-Item -ItemType Directory -Force $dest | Out-Null
        Copy-Item "src/$name/bin/$Configuration/net10.0/$name.dll","src/$name/bin/$Configuration/net10.0/$name.deps.json" $dest -Force
        if($name -eq 'Dragonet.Codec.FFmpeg'){Copy-Item "src/$name/bin/$Configuration/net10.0/FFmpeg.AutoGen.dll" $dest -Force}
    }
    $bundle=Join-Path $root 'artifacts/Dragonet.OBS'
    $logs=Join-Path $root "artifacts/obs-smoke/$Transport-$Codec"
    New-Item -ItemType Directory -Force $logs | Out-Null
    $reservation=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    $port=$reservation.Client.LocalEndPoint.Port
    $audioReservation=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    $audioPort=$audioReservation.Client.LocalEndPoint.Port
    $audioReservation.Dispose()
    $reservation.Dispose()
    $settings=Get-Content "$bundle/receive-bgra.json" -Raw | ConvertFrom-Json
    $settings.ReceivePort=$port
    $settings.AudioEnabled=!$VideoOnly
    $settings | Add-Member -NotePropertyName AudioReceivePort -NotePropertyValue $audioPort
    $settings.Codec=$Codec
    $settings.ReceiveCodecId=if($Codec -eq 'Bgra'){'codec.raw'}else{'codec.ffmpeg'}
    $settings | Add-Member -NotePropertyName NativePath -NotePropertyValue $NativePath
    if($Transport -eq 'Rtmp') {
        $tcp=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $tcp.Start();$port=$tcp.LocalEndpoint.Port;$tcp.Stop()
        $settings.ReceiveTransportId='transport.ffmpeg'
        $settings | Add-Member -NotePropertyName MediaUrl -NotePropertyValue "rtmp://127.0.0.1:$port/live/dragonet"
        $settings | Add-Member -NotePropertyName MediaListen -NotePropertyValue $true
        dotnet build tests/obs/MediaPublisher -c $Configuration
        if($LASTEXITCODE -ne 0){throw 'RTMP test publisher build failed'}
    }
    $settings | ConvertTo-Json | Set-Content "$logs/receive.json" -Encoding utf8
    $env:PATH=(Join-Path $ObsDirectory 'bin/64bit')+';'+$env:PATH
    $senderArgs=@(
        "`"$root/src/Dragonet.Headless/bin/$Configuration/net10.0/Dragonet.Headless.dll`"",'send',
        '--plugins',"`"$plugins`"",'--codec',$Codec,'--width','320','--height','180','--fps','15','--port',"$port",'--duration','25'
    )
    if($NativePath){$senderArgs+=@('--native-path',"`"$NativePath`"")}
    if(!$VideoOnly){$senderArgs+=@('--audio','true','--audio-input','audio.test.tone','--audio-send-port',"$audioPort")}
    if($Transport -eq 'Rtmp') {
        $senderArgs=@("`"$root/tests/obs/MediaPublisher/bin/$Configuration/net10.0/MediaPublisher.dll`"", "`"$NativePath`"", $settings.MediaUrl)
    }
    $sender=Start-Process dotnet -WindowStyle Hidden -PassThru -ArgumentList $senderArgs -RedirectStandardOutput "$logs/sender.json" -RedirectStandardError "$logs/sender.log"
    try {
        & "artifacts/obs-build/$Configuration/dragonet-obs-smoke.exe" `
            "$bundle/obs-plugins/64bit/obs-dragonet.dll" "$bundle/data/obs-plugins/obs-dragonet" `
            "$bundle/data/obs-plugins/obs-dragonet/bridge/Dragonet.ObsBridge.exe" "$logs/receive.json" `
            "$ObsDirectory/bin/64bit/libobs-d3d11.dll" "$ObsDirectory/data/libobs" $(if($VideoOnly){'0'}else{'1'}) *> "$logs/libobs.log"
        if($LASTEXITCODE -ne 0){throw "OBS smoke failed ($LASTEXITCODE). See $logs/libobs.log"}
    } finally {if(!$sender.HasExited){Stop-Process -Id $sender.Id}}
    Get-Content "$logs/libobs.log" -Tail 1
} finally {$env:PATH=$previousPath;Pop-Location}
