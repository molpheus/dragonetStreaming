param([string]$Configuration="Release",[string]$FFmpegDirectory="",[switch]$SkipTests)
$ErrorActionPreference="Stop"
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    dotnet build Dragonet.Core.sln -c $Configuration
    if($LASTEXITCODE -ne 0){throw "Core build failed"}
    if(-not $SkipTests){dotnet test tests/Dragonet.Tests/Dragonet.Tests.csproj -c $Configuration --no-build; if($LASTEXITCODE -ne 0){throw "Tests failed"}}
    # XAML compilation requires Windows. Publish both .NET and Windows App SDK runtimes.
    dotnet publish src/Dragonet.App/Dragonet.App.csproj -c $Configuration -r win-x64 -p:Platform=x64 --self-contained true -o artifacts/Dragonet.WinUI
    if($LASTEXITCODE -ne 0){throw "WinUI publish failed"}
    # Unpackaged XAML resource maps refer to loose XBF files; dotnet publish may omit them.
    $appOutput=Join-Path $root "src/Dragonet.App/bin/x64/$Configuration/net10.0-windows10.0.19041.0/win-x64"
    Get-ChildItem $appOutput -Recurse -File | Where-Object {$_.Extension -in @(".xbf",".pri")} | ForEach-Object {
        $relative=[System.IO.Path]::GetRelativePath($appOutput,$_.FullName)
        $target=Join-Path $root "artifacts/Dragonet.WinUI/$relative"
        New-Item -ItemType Directory -Force (Split-Path $target -Parent) | Out-Null
        Copy-Item $_.FullName $target -Force
        Write-Host "Published WinUI resource: $relative"
    }
    if(-not (Test-Path artifacts/Dragonet.WinUI/MainWindow.xbf)){throw "MainWindow.xbf missing from unpackaged output"}
    dotnet build src/Dragonet.Output.WinUI/Dragonet.Output.WinUI.csproj -c $Configuration -r win-x64 -p:Platform=x64 -o artifacts/plugin-build/Dragonet.Output.WinUI
    if($LASTEXITCODE -ne 0){throw "WinUI output build failed"}
    foreach($hostDir in @("artifacts/Dragonet.WinUI","src/Dragonet.Headless/bin/$Configuration/net10.0")) {
        $plugins=@("Dragonet.Transport.Udp","Dragonet.Input.Test","Dragonet.Codec.Raw","Dragonet.Codec.FFmpeg","Dragonet.Codec.Native")
        if($hostDir -eq "artifacts/Dragonet.WinUI"){$plugins+= "Dragonet.Output.WinUI"}
        foreach($plugin in $plugins) {
            $src=if($plugin -eq "Dragonet.Output.WinUI"){Join-Path $root "artifacts/plugin-build/$plugin"}else{Join-Path $root "src/$plugin/bin/$Configuration/net10.0"}
            $dest=Join-Path $root "$hostDir/plugins/$plugin"
            New-Item -ItemType Directory -Force $dest | Out-Null
            Copy-Item (Join-Path $src "$plugin.dll"),(Join-Path $src "$plugin.deps.json") $dest -Force
            if($plugin -eq "Dragonet.Codec.FFmpeg") {
                Copy-Item (Join-Path $src "FFmpeg.AutoGen.dll") $dest -Force
                Copy-Item docs/licenses/FFmpeg.AutoGen-7.1.1.LICENSE.txt,docs/licenses/GPL-3.0.txt $dest -Force
                if($FFmpegDirectory){$native=Join-Path $dest "native";New-Item -ItemType Directory -Force $native | Out-Null;Copy-Item (Join-Path $FFmpegDirectory "*.dll") $native -Force}
            }
        }
    }
    $packageRoot=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path ([Environment]::GetFolderPath("UserProfile")) ".nuget/packages"}
    $notices=Join-Path $root "artifacts/Dragonet.WinUI/licenses/WindowsAppSDK"
    New-Item -ItemType Directory -Force $notices | Out-Null
    foreach($package in @("microsoft.windowsappsdk","microsoft.windowsappsdk.base","microsoft.windowsappsdk.foundation","microsoft.windowsappsdk.winui","microsoft.windowsappsdk.runtime")) {
        $folder=Join-Path $packageRoot $package
        if(Test-Path $folder){Get-ChildItem $folder -Recurse -File | Where-Object {$_.Name -match '^(license|notice).*\.(txt|md)$'} | ForEach-Object {Copy-Item $_.FullName (Join-Path $notices "$package-$($_.Directory.Name)-$($_.Name)") -Force}}
    }
    Copy-Item README.md,THIRD_PARTY.md,WINUI_TESTING.md artifacts/Dragonet.WinUI -Force
    Write-Host "Run: artifacts/Dragonet.WinUI/Dragonet.App.exe (BGRA loopback needs no FFmpeg DLLs)"
}finally{Pop-Location}
