param([string]$ZipPath='artifacts/Dragonet.PluginBundle.zip',[string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if(-not $OutputDirectory){$OutputDirectory=Join-Path $root ('work/plugin-bundle/verify-'+[Guid]::NewGuid().ToString('N'))}
    $output=[IO.Path]::GetFullPath($OutputDirectory)
    if(Test-Path $output){throw "Verification directory must be new: $output"}
    New-Item -ItemType Directory -Path $output | Out-Null
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $output
    $bundle=Join-Path $output 'Dragonet.PluginBundle'
    $manifest=Get-Content "$bundle/bundle-manifest.json" -Raw | ConvertFrom-Json
    $hashes=@(Get-Content "$bundle/checksums.sha256.json" -Raw | ConvertFrom-Json)
    foreach($file in $hashes){
        $path=[IO.Path]::GetFullPath((Join-Path $bundle $file.path))
        if(-not $path.StartsWith($bundle+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid checksum path'}
        if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.sha256){throw "Hash mismatch: $($file.path)"}
    }
    foreach($plugin in $manifest.plugins){
        if(-not (Test-Path (Join-Path $bundle $plugin.assembly))){throw "Missing plugin: $($plugin.assembly)"}
    }
    foreach($required in @('native/DragonetRoyaltyFree.dll','licenses/libaom-3.15.3-NOTICES.txt','licenses/libvpx-1.16.0-NOTICES.txt','licenses/libvpx-PATENTS.txt')) {
        if(-not (Test-Path "$bundle/plugins/Dragonet.Codec.RoyaltyFree/$required")){throw "Missing codec dependency or license: $required"}
    }
    $project=Join-Path $bundle 'samples/Dragonet.PluginHost'
    dotnet build $project -c Release -m:1 -nr:false -p:UseSharedCompilation=false *> "$output/build.log"
    if($LASTEXITCODE -ne 0){throw "Sample build failed. See $output/build.log"}
    $hostDll=Join-Path $project 'bin/Release/net10.0/Dragonet.PluginHost.dll'
    dotnet $hostDll list $bundle > "$output/catalog.json"
    if($LASTEXITCODE -ne 0){throw 'Catalog verification failed'}
    $entries=@(Get-Content "$output/catalog.json" -Raw | ConvertFrom-Json)
    $expected=@($manifest.plugins | Where-Object {-not $_.requiresWinUIHost} | ForEach-Object {$_.entries} | ForEach-Object {$_.id} | Sort-Object)
    $actual=@($entries | ForEach-Object {$_.Info.Id} | Sort-Object)
    if(Compare-Object $expected $actual){throw 'Catalog IDs differ from manifest'}
    $runs=@()
    $port=18500
    foreach($mode in @('audio','video','vp8','vp9','av1')) {
        dotnet $hostDll $mode $bundle $port > "$output/$mode.json"
        if($LASTEXITCODE -ne 0){throw "Packaged $mode loopback failed"}
        $runs+=Get-Content "$output/$mode.json" -Raw | ConvertFrom-Json
        $port+=10
    }
    $result=[ordered]@{verifiedUtc=[DateTime]::UtcNow.ToString('O');archiveSha256=(Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant();hashVerifiedFiles=$hashes.Count;pluginAssemblies=$manifest.plugins.Count;catalogEntries=$entries.Count;winUIOutputRuntimeTested=$false;ffmpegNativeIncluded=$manifest.ffmpegNativeIncluded;runs=$runs}
    $result | ConvertTo-Json -Depth 12 | Set-Content "$output/results.json" -Encoding utf8
    Write-Host "Verified extracted bundle: $output/results.json"
} finally {Pop-Location}
