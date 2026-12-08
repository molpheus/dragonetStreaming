param([string]$Configuration='Release',[switch]$SkipBuild,[string]$OutputDirectory='artifacts')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    # Native FFmpeg is deliberately external to this bundle. The native D3D11
    # bridge is our own implementation and is included with WinUI output.
    if(-not $SkipBuild){& "$PSScriptRoot/build.ps1" -Configuration $Configuration}
    $stage=Join-Path $root 'artifacts/Dragonet.WinUI'
    $bundle=Join-Path $root "$OutputDirectory/Dragonet.PluginBundle"
    if(Test-Path $bundle){throw "Bundle already exists: $bundle. Move the previous bundle before packaging again."}
    New-Item -ItemType Directory -Path "$bundle/lib","$bundle/plugins","$bundle/docs","$bundle/contracts","$bundle/samples" -Force | Out-Null
    $core=Join-Path $root "src/Dragonet.Core/bin/$Configuration/net10.0"
    Copy-Item "$core/Dragonet.Core.dll","$core/Dragonet.Sdk.dll" "$bundle/lib"
    $inventory=@()
    foreach($dir in Get-ChildItem "$stage/plugins" -Directory) {
        $target=Join-Path "$bundle/plugins" $dir.Name
        New-Item -ItemType Directory -Path $target | Out-Null
        Get-ChildItem $dir.FullName -File | Where-Object {$_.Name -notin @('Dragonet.Core.dll','Dragonet.Sdk.dll')} | Copy-Item -Destination $target
        if($dir.Name -eq 'Dragonet.Output.WinUI') {
            New-Item -ItemType Directory -Path "$target/native" | Out-Null
            Copy-Item "$($dir.FullName)/native/DragonetD3D11.dll" "$target/native"
        }
        if($dir.Name -eq 'Dragonet.Codec.RoyaltyFree') {
            Copy-Item "$($dir.FullName)/native" "$target/native" -Recurse
            Copy-Item "$($dir.FullName)/licenses" "$target/licenses" -Recurse
        }
        if(-not (Test-Path "$target/$($dir.Name).dll") -or -not (Test-Path "$target/$($dir.Name).deps.json")){throw "Incomplete plugin: $($dir.Name)"}
        $ids=@(Get-ChildItem "src/$($dir.Name)" -Filter *.cs | ForEach-Object {
            $content=Get-Content $_.FullName -Raw
            foreach($m in [regex]::Matches($content,'PluginInfo Info\s*=>\s*new\(\s*"([^"]+)"\s*,\s*"([^"]+)"\s*,\s*"([^"]+)"')) {
                [ordered]@{id=$m.Groups[1].Value;name=$m.Groups[2].Value;version=$m.Groups[3].Value;apiVersion=1}
            }
        })
        $inventory+=[ordered]@{assembly="plugins/$($dir.Name)/$($dir.Name).dll";entries=$ids;requiresWinUIHost=($dir.Name -eq 'Dragonet.Output.WinUI');selectableForMedia=($dir.Name -ne 'Dragonet.Codec.Native')}
    }
    if($inventory.Count -ne 10){throw "Expected 10 plugin assemblies, got $($inventory.Count)"}
    Copy-Item docs/PLUGIN_BUNDLE_GUIDE.md "$bundle/README.md"
    Copy-Item LICENSE "$bundle/LICENSE"
    Copy-Item docs/AI_PLUGIN_USAGE.md "$bundle/AI_README.md"
    Copy-Item docs/plugin-usage.json "$bundle/plugin-usage.json"
    Copy-Item PLUGIN_API.md,ARCHITECTURE.md,THIRD_PARTY.md,MEDIA_TRANSPORT.md "$bundle/docs"
    Copy-Item docs/GPU_RENDERING.md,docs/AUDIO_IMPLEMENTATION_PLAN.md,docs/ST2110_MIGRATION.md "$bundle/docs"
    Copy-Item docs/ROYALTY_FREE_CODECS.md "$bundle/docs"
    Copy-Item docs/PLUGIN_BUNDLE_GUIDE.md,docs/AI_PLUGIN_USAGE.md "$bundle/docs"
    # PLUGIN_API.md lives at repository root but under docs/ in the bundle.
    $apiText=(Get-Content "$bundle/docs/PLUGIN_API.md" -Raw).Replace('(docs/','(')
    Set-Content "$bundle/docs/PLUGIN_API.md" $apiText -Encoding utf8
    Copy-Item docs/licenses "$bundle/docs/licenses" -Recurse
    New-Item -ItemType Directory -Force "$bundle/docs/verification/royaltyfree" | Out-Null
    Copy-Item docs/verification/royaltyfree/results.json "$bundle/docs/verification/royaltyfree"
    # Root documents are relocated under docs/ in the bundle.
    $thirdParty=(Get-Content "$bundle/docs/THIRD_PARTY.md" -Raw).Replace('(docs/licenses/','(licenses/').Replace('(LICENSE)','(../LICENSE)')
    Set-Content "$bundle/docs/THIRD_PARTY.md" $thirdParty -Encoding utf8
    $ffmpegIndex=(Get-Content "$bundle/docs/licenses/ffmpeg/README.md" -Raw).Replace('../../../THIRD_PARTY.md','../../THIRD_PARTY.md')
    Set-Content "$bundle/docs/licenses/ffmpeg/README.md" $ffmpegIndex -Encoding utf8
    Copy-Item src/Dragonet.Sdk/*.cs "$bundle/contracts"
    Copy-Item src/Dragonet.Core/SettingsStore.cs,src/Dragonet.Core/PluginCatalog.cs,src/Dragonet.Core/Pipeline.cs,src/Dragonet.Core/AudioSessions.cs,src/Dragonet.Core/AudioControls.cs,src/Dragonet.Core/AudioMonitor.cs,src/Dragonet.Core/RtpSettings.cs,src/Dragonet.Core/CodecSelection.cs "$bundle/contracts"
    Copy-Item samples/Dragonet.PluginHost "$bundle/samples/Dragonet.PluginHost" -Recurse -Exclude bin,obj
    Copy-Item docs/plugin-examples "$bundle/examples" -Recurse
    $manifest=[ordered]@{
        schemaVersion=1;name='Dragonet.PluginBundle';createdUtc=[DateTime]::UtcNow.ToString('O')
        targetFramework='net10.0';platform='win-x64';sdkAssemblyVersion=[Reflection.AssemblyName]::GetAssemblyName("$bundle/lib/Dragonet.Sdk.dll").Version.ToString()
        entryDocument='AI_README.md';usageContract='plugin-usage.json';plugins=$inventory
        ffmpegNativeIncluded=$false
        conformanceCertified=$false
    }
    $manifest | ConvertTo-Json -Depth 12 | Set-Content "$bundle/bundle-manifest.json" -Encoding utf8
    $hashes=@(Get-ChildItem $bundle -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{path=[IO.Path]::GetRelativePath($bundle,$_.FullName).Replace('\','/');sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
    })
    $hashes | ConvertTo-Json -Depth 4 | Set-Content "$bundle/checksums.sha256.json" -Encoding utf8
    $zip=Join-Path $root "$OutputDirectory/Dragonet.PluginBundle.zip"
    if(Test-Path $zip){throw "ZIP already exists: $zip"}
    Compress-Archive -Path $bundle -DestinationPath $zip
    Write-Host "Plugin bundle: $bundle"
    Write-Host "ZIP: $zip"
} finally {Pop-Location}
