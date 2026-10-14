param([string]$Configuration="Release",[string]$FFmpegDirectory="",[switch]$SkipTests)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    dotnet build Dragonet.sln -c $Configuration
    if($LASTEXITCODE -ne 0){throw "Build failed"}
    if(-not $SkipTests){dotnet test tests/Dragonet.Tests/Dragonet.Tests.csproj -c $Configuration --no-build; if($LASTEXITCODE -ne 0){throw "Tests failed"}}
    $plugins=@("Dragonet.Transport.Udp","Dragonet.Input.Test","Dragonet.Codec.FFmpeg","Dragonet.Codec.Native","Dragonet.Output.Wpf")
    foreach($app in @("Dragonet.App","Dragonet.Headless")) {
        $tfm=if($app -eq "Dragonet.App"){"net10.0-windows"}else{"net10.0"}
        $dest=Join-Path $root "src/$app/bin/$Configuration/$tfm/plugins"
        foreach($plugin in $plugins) {
            if($app -eq "Dragonet.Headless" -and $plugin -eq "Dragonet.Output.Wpf"){continue}
            $pluginTfm=if($plugin -eq "Dragonet.Output.Wpf"){"net10.0-windows"}else{"net10.0"}
            $target=Join-Path $dest $plugin
            New-Item -ItemType Directory -Force $target | Out-Null
            Get-ChildItem "src/$plugin/bin/$Configuration/$pluginTfm" -File | Where-Object {$_.Extension -eq ".dll" -or $_.Name.EndsWith(".deps.json")} | Copy-Item -Destination $target -Force
            if($plugin -eq "Dragonet.Codec.FFmpeg" -and $FFmpegDirectory) {
                $native=Join-Path $target "native";New-Item -ItemType Directory -Force $native | Out-Null
                Copy-Item (Join-Path $FFmpegDirectory "*.dll") $native -Force
            }
        }
    }
    Write-Host "Run: dotnet src/Dragonet.App/bin/$Configuration/net10.0-windows/Dragonet.App.dll"
}finally{Pop-Location}
