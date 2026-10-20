param([string]$AppPath="artifacts/Dragonet.WinUI/Dragonet.App.exe",[string]$ResultDirectory="artifacts/ui-smoke")
$ErrorActionPreference="Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

New-Item -ItemType Directory -Force $ResultDirectory | Out-Null
$process=$null
$started=Get-Date
$previousDataDirectory=$env:DRAGONET_DATA_DIRECTORY
$previousDiagnosticsDirectory=$env:DRAGONET_DIAGNOSTICS_DIRECTORY
@{passed=$false;status="running";started=$started.ToString("o")} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "result.json")
$env:DRAGONET_DIAGNOSTICS_DIRECTORY=(Resolve-Path $ResultDirectory).Path
$env:DRAGONET_DATA_DIRECTORY=Join-Path (Resolve-Path $ResultDirectory).Path "profile"
function Find-Control([string]$Id) {
    $condition=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    return $script:window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Wait-Until([scriptblock]$Check,[string]$Message,[int]$Seconds=45) {
    $deadline=(Get-Date).AddSeconds($Seconds)
    do {
        if($script:process.HasExited){throw "Application exited with code $($script:process.ExitCode)"}
        if(& $Check){return}
        Start-Sleep -Milliseconds 200
    } while((Get-Date) -lt $deadline)
    throw $Message
}
function Click-Control([string]$Id) {
    $control=Find-Control $Id
    if(-not $control){throw "Control not found: $Id"}
    if(-not $control.Current.IsEnabled){throw "Control disabled: $Id"}
    $pattern=$control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}
function Set-TextValue([string]$Id,[string]$Value) {
    $control=Find-Control $Id
    if(-not $control){throw "Control not found: $Id"}
    $pattern=$control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($Value)
}
function Read-TextValue([string]$Id) {
    $control=Find-Control $Id
    if(-not $control){throw "Control not found: $Id"}
    return $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Start-TestApp {
    $script:process=Start-Process -FilePath (Resolve-Path $AppPath) -PassThru
    Wait-Until { $process.Refresh();$process.MainWindowHandle -ne [IntPtr]::Zero } "WinUI window did not appear"
    $script:window=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    Wait-Until { $control=Find-Control "DiagnosticStart";$control -and $control.Current.IsEnabled } "Plugins did not load"
}
function Close-TestApp {
    $pattern=$window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern);$pattern.Close()
    if(-not $process.WaitForExit(15000)){throw "Window did not close cleanly"}
    if($process.ExitCode -ne 0){throw "Window closed with error $($process.ExitCode)"}
}
try {
    Start-TestApp
    $cycles=@()
    # Invoke the real UI controls twice to exercise disposal and restarting, without FFmpeg installed.
    foreach($cycle in 1..2) {
        if($cycle -eq 2) {
            Set-TextValue "Pacing" "120000000"
            Set-TextValue "ReceivePort" "15020"
            Set-TextValue "SendPort" "15030"
            Set-TextValue "Destination" "192.0.2.1"
        }
        # First select the explicit FFmpeg-free diagnostic, then reuse its current settings.
        $startControl=if($cycle -eq 1){"DiagnosticStart"}else{"LoopbackStart"}
        Click-Control $startControl
        Wait-Until { $stats=Find-Control "Statistics";$stats -and $stats.Current.Name -match 'RX displayed_frames:.*\([1-9][0-9]*\)' } "No decoded frames appeared in preview"
        Wait-Until { (Find-Control "ReceiveStatus").Current.Name -match '^受信中 /' } "Receiver did not report active video"
        $statsText=(Find-Control "Statistics").Current.Name
        $status=(Find-Control "LoopbackStatus").Current.Name
        if($cycle -eq 1 -and $status -notmatch 'BGRA診断中'){throw "Diagnostic mode was not identified"}
        if($cycle -eq 2 -and $status -notmatch '現在の入力・圧縮設定'){throw "Selected-settings loopback was not identified"}
        if($cycle -eq 2) {
            if((Read-TextValue "Pacing") -ne "120000000"){throw "Loopback replaced the selected pacing"}
            if((Read-TextValue "Destination") -ne "127.0.0.1"){throw "Loopback did not target this PC"}
            if((Read-TextValue "SendPort") -ne "15020" -or (Read-TextValue "ReceivePort") -ne "15020"){throw "Loopback did not use the selected receiver port"}
        }
        $cycles+=@{cycle=$cycle;startControl=$startControl;status=$status;statistics=$statsText}
        Start-Sleep -Seconds 1
        $rectangle=$window.Current.BoundingRectangle
        $bitmap=New-Object System.Drawing.Bitmap([int]$rectangle.Width,[int]$rectangle.Height)
        $graphics=[System.Drawing.Graphics]::FromImage($bitmap)
        try {$graphics.CopyFromScreen([int]$rectangle.X,[int]$rectangle.Y,0,0,$bitmap.Size);$bitmap.Save((Join-Path (Resolve-Path $ResultDirectory) "preview-$cycle.png"))}
        finally{$graphics.Dispose();$bitmap.Dispose()}
        if($cycle -eq 1) {
            Click-Control "SendStop"
            Wait-Until { (Find-Control "SendStart").Current.IsEnabled -and (Find-Control "ReceiveStatus").Current.Name -match '^受信待機（映像が届いていません）' } "Receiver did not return to waiting after sender stopped"
            Click-Control "SendStart"
            Wait-Until { (Find-Control "ReceiveStatus").Current.Name -match '^受信中 /' } "Receiver did not recover after sender restarted"
        }
        Click-Control "StopAll"
        Wait-Until { (Find-Control "LoopbackStart").Current.IsEnabled -and (Find-Control "LoopbackStatus").Current.Name -eq "停止中" -and (Find-Control "ReceiveStatus").Current.Name -eq "停止中" } "Pipelines did not stop"
    }
    Click-Control "SaveSettings"
    $settingsPath=Join-Path $env:DRAGONET_DATA_DIRECTORY "winui-settings.json"
    Wait-Until { (Test-Path $settingsPath) -and (Find-Control "Message").Current.Name -eq "設定を保存しました。" } "Settings were not saved"
    Close-TestApp
    Start-TestApp
    if((Read-TextValue "Pacing") -ne "120000000" -or (Read-TextValue "ReceivePort") -ne "15020"){throw "Saved settings were not restored after restarting"}
    Close-TestApp
    @{passed=$true;cycles=$cycles;settingsRestartPassed=$true} | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "result.json")
} catch {
    $failure=$_
    Get-WinEvent -FilterHashtable @{LogName="Application";StartTime=$started} -ErrorAction SilentlyContinue | Where-Object {$_.Message -match 'Dragonet|Microsoft.UI.Xaml'} | Select-Object TimeCreated,ProviderName,Id,Message | Format-List | Out-File (Join-Path $ResultDirectory "application-events.log")
    if(Test-Path (Join-Path $ResultDirectory "startup-error.log")){Get-Content (Join-Path $ResultDirectory "startup-error.log") | Write-Host}
    $appMessage=if($window){try{(Find-Control "Message").Current.Name}catch{"Unavailable"}}else{"No window"}
    @{passed=$false;error=$failure.ToString();appMessage=$appMessage} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "failure.json")
    @{passed=$false;error=$failure.ToString();appMessage=$appMessage} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "result.json")
    throw
} finally {
    if($process -and -not $process.HasExited){Stop-Process -Id $process.Id -Force}
    $env:DRAGONET_DATA_DIRECTORY=$previousDataDirectory
    $env:DRAGONET_DIAGNOSTICS_DIRECTORY=$previousDiagnosticsDirectory
}
