param([string]$AppPath="artifacts/Dragonet.WinUI/Dragonet.App.exe",[string]$ResultDirectory="artifacts/ui-smoke")
$ErrorActionPreference="Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
New-Item -ItemType Directory -Force $ResultDirectory | Out-Null
$process=$null
$started=Get-Date
$env:DRAGONET_DIAGNOSTICS_DIRECTORY=(Resolve-Path $ResultDirectory).Path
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
try {
    $process=Start-Process -FilePath (Resolve-Path $AppPath) -PassThru
    Wait-Until { $process.Refresh();$process.MainWindowHandle -ne [IntPtr]::Zero } "WinUI window did not appear"
    $script:window=[System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    Wait-Until { $control=Find-Control "LoopbackStart";$control -and $control.Current.IsEnabled } "Plugins did not load"
    $cycles=@()
    # Invoke the real UI controls twice to exercise disposal and restarting, without FFmpeg installed.
    foreach($cycle in 1..2) {
        Click-Control "LoopbackStart"
        Wait-Until { $stats=Find-Control "Statistics";$stats -and $stats.Current.Name -match 'RX displayed_frames:.*\([1-9][0-9]*\)' } "No decoded frames appeared in preview"
        $statsText=(Find-Control "Statistics").Current.Name
        $cycles+=@{cycle=$cycle;statistics=$statsText}
        Start-Sleep -Seconds 1
        $rectangle=$window.Current.BoundingRectangle
        $bitmap=New-Object System.Drawing.Bitmap([int]$rectangle.Width,[int]$rectangle.Height)
        $graphics=[System.Drawing.Graphics]::FromImage($bitmap)
        try {$graphics.CopyFromScreen([int]$rectangle.X,[int]$rectangle.Y,0,0,$bitmap.Size);$bitmap.Save((Join-Path (Resolve-Path $ResultDirectory) "preview-$cycle.png"))}
        finally{$graphics.Dispose();$bitmap.Dispose()}
        Click-Control "StopAll"
        Wait-Until { (Find-Control "LoopbackStart").Current.IsEnabled -and (Find-Control "LoopbackStatus").Current.Name -eq "停止中" } "Pipelines did not stop"
    }
    @{passed=$true;cycles=$cycles} | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "result.json")
    $pattern=$window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern);$pattern.Close()
    if(-not $process.WaitForExit(15000)){throw "Window did not close cleanly"}
    if($process.ExitCode -ne 0){throw "Window closed with error $($process.ExitCode)"}
} catch {
    $failure=$_
    Get-WinEvent -FilterHashtable @{LogName="Application";StartTime=$started} -ErrorAction SilentlyContinue | Where-Object {$_.Message -match 'Dragonet|Microsoft.UI.Xaml'} | Select-Object TimeCreated,ProviderName,Id,Message | Format-List | Out-File (Join-Path $ResultDirectory "application-events.log")
    if(Test-Path (Join-Path $ResultDirectory "startup-error.log")){Get-Content (Join-Path $ResultDirectory "startup-error.log") | Write-Host}
    @{passed=$false;error=$failure.ToString()} | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $ResultDirectory "failure.json")
    throw
} finally {
    if($process -and -not $process.HasExited){Stop-Process -Id $process.Id -Force}
}
