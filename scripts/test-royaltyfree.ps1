param([string]$Configuration='Release')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$previous=$env:DRAGONET_ROYALTYFREE_NATIVE
Push-Location $root
try {
    $env:DRAGONET_ROYALTYFREE_NATIVE=Join-Path $root 'artifacts/royaltyfree-native'
    if(-not (Test-Path "$env:DRAGONET_ROYALTYFREE_NATIVE/DragonetRoyaltyFree.dll")){throw 'Run scripts/build-royaltyfree.ps1 first'}
    dotnet test tests/Dragonet.RoyaltyFreeTests -c $Configuration -m:1 -nr:false -p:UseSharedCompilation=false --logger 'trx;LogFileName=royaltyfree.trx' --results-directory artifacts/royaltyfree-tests
    if($LASTEXITCODE -ne 0){throw 'Royalty-free codec tests failed'}
} finally {$env:DRAGONET_ROYALTYFREE_NATIVE=$previous;Pop-Location}
