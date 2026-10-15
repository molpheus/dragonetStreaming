param([string]$FFmpegDirectory="",[int]$Duration=10)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    New-Item -ItemType Directory -Force artifacts/measurements | Out-Null
    foreach($codec in @("H264","H265")) {
        foreach($size in @(@(1920,1080),@(3840,2160))) {
            foreach($fps in @(30,60)) {
                $name="$codec-$($size[0])x$($size[1])-$fps"
                $options=@("src/Dragonet.Headless/bin/Release/net10.0/Dragonet.Headless.dll","loopback","--duration",$Duration,"--codec",$codec,"--width",$size[0],"--height",$size[1],"--fps",$fps,"--bitrate",20000000,"--stats","artifacts/measurements/$name.json")
                if($FFmpegDirectory){$options+=@("--native-path",$FFmpegDirectory)}
                dotnet @options | Out-File -Encoding utf8 "artifacts/measurements/$name.log"
                Write-Host "$name exit=$LASTEXITCODE (0なら受信チェックサムフレームあり)"
            }
        }
    }
}finally{Pop-Location}
