param(
    [Parameter(Mandatory)][string] $Executable,
    [switch] $ShowKeysInList,
    [string] $ArtifactDirectory = (Join-Path $PSScriptRoot "../../artifacts/tab-close-memory/$([guid]::NewGuid().ToString('N'))")
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UiTestProfile.ps1')
Assert-UiTestBuild $Executable
$ArtifactDirectory = New-UiTestProfile ([IO.Path]::GetFullPath($ArtifactDirectory))
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$descendants = [Windows.Automation.TreeScope]::Descendants
$tabCondition = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::TabItem)
$log = Join-Path $ArtifactDirectory 'memory.csv'
$itemCondition = [Windows.Automation.PropertyCondition]::new(
    [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)
$rowWalker = [Windows.Automation.TreeWalker]::new($itemCondition)
$failures = [Collections.Generic.List[string]]::new()

function Find-Control($Parent, $Type, $Property, $Value) {
    $kind = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::$Type)
    $match = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::$Property, $Value)
    $condition = [Windows.Automation.AndCondition]::new($kind, $match)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $element = $Parent.FindFirst($descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt 30)
    throw "Did not find $Type '$Value' in the isolated window."
}

function Wait-TabCount([int] $Count) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $tabs = $strip.FindAll($descendants, $tabCondition)
        if ($tabs.Count -eq $Count) { return }
        Start-Sleep -Milliseconds 100
    } while ($watch.Elapsed.TotalSeconds -lt 15)
    throw "Expected $Count tabs, found $($tabs.Count) ($($tabs.Current.Name -join ', '))."
}

function Add-Tab([int] $Count) {
    $add = Find-Control $strip Button AutomationIdProperty AddButton
    $add.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-TabCount $Count
}

function Open-Hive([bool] $Expand) {
    $app.Refresh()
    $hiveTitle = '*HKEY_CLASSES_ROOT - Registry Editor'
    if ($app.MainWindowTitle -notlike $hiveTitle) {
        $children = Find-Control $root Button AutomationIdProperty 'BreadcrumbChildren0'
        $children.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $hive = Find-Control $root MenuItem NameProperty 'HKEY_CLASSES_ROOT'
        $hive.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 150
            $app.Refresh()
            if ($watch.Elapsed.TotalSeconds -gt 15) { throw "HKCR navigation timed out. Active window title was '$($app.MainWindowTitle)'." }
        } while ($app.MainWindowTitle -notlike $hiveTitle)
    }
    $node = Find-Control $root TreeItem NameProperty 'HKEY_CLASSES_ROOT'
    $expansion = $node.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($Expand -and $expansion.Current.ExpandCollapseState -eq 'Collapsed') { $expansion.Expand() }
    if (!$Expand -and $expansion.Current.ExpandCollapseState -eq 'Expanded') { $expansion.Collapse() }
    Start-Sleep -Seconds 3
    $app.Refresh()
    if ($app.MainWindowTitle -notlike $hiveTitle) { throw 'The active tab did not navigate to HKCR.' }
    $node = Find-Control $root TreeItem NameProperty 'HKEY_CLASSES_ROOT'
    $state = $node.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Current.ExpandCollapseState
    if (($state -eq 'Expanded') -ne $Expand) { throw "Unexpected HKCR tree state: $state." }
    $list = Find-Control $root List AutomationIdProperty 'EntriesList'
    $row = $rowWalker.GetFirstChild($list)
    $hasKey = $false
    for ($i = 0; $row -and $i -lt 12; $i++) {
        if ($row.Current.Name -match ', Key,') { $hasKey = $true; break }
        $row = $rowWalker.GetNextSibling($row)
    }
    if ($hasKey -ne $ShowKeysInList.IsPresent) { throw "The registry list did not reflect ShowKeysInList=$ShowKeysInList." }
}

function Measure-Footprint([string] $Case, [string] $Phase) {
    $counter = Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "IDProcess=$($app.Id)"
    if (!$counter) { throw 'The isolated process memory counters are unavailable.' }
    $app.Refresh()
    $sample = [pscustomobject]@{
        Case = $Case
        KeysInList = $ShowKeysInList.IsPresent
        Phase = $Phase
        PrivateBytes = $app.PrivateMemorySize64
        PrivateWorkingSetBytes = [long]$counter.WorkingSetPrivate
    }
    $sample | Export-Csv -NoTypeInformation -LiteralPath $log -Append
    return $sample
}

function Close-Tab([int] $Remaining) {
    $selected = $strip.FindAll($descendants, $tabCondition) | Where-Object {
        $_.GetCurrentPropertyValue([Windows.Automation.SelectionItemPattern]::IsSelectedProperty)
    } | Select-Object -First 1
    if (!$selected) { throw 'The active tab header was unavailable.' }
    $close = Find-Control $selected Button AutomationIdProperty CloseButton
    $close.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-TabCount $Remaining
}

function Test-Close([string] $Case, [int] $OriginalCount, [bool] $Expand) {
    $before = Measure-Footprint $Case 'Before'
    Add-Tab ($OriginalCount + 1)
    Open-Hive $Expand
    $open = Measure-Footprint $Case 'Open'
    Close-Tab $OriginalCount
    $timer = [Diagnostics.Stopwatch]::StartNew()
    # Release the test client's automation peers before measuring the app in its separate process.
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
    foreach ($seconds in 1, 5, 10, 20, 60, 180) {
        $remaining = $seconds * 1000 - $timer.ElapsedMilliseconds
        if ($remaining -gt 0) { Start-Sleep -Milliseconds $remaining }
        $after = Measure-Footprint $Case "Closed ${seconds}s"
        # Allow first-use caches on small runs and require half of a large tab's extra memory back.
        $recovered = $true
        foreach ($metric in 'PrivateBytes', 'PrivateWorkingSetBytes') {
            if (($after.$metric - $before.$metric) -gt [Math]::Max(8MB, ($open.$metric - $before.$metric) / 2)) {
                $recovered = $false
            }
        }
        if ($recovered -and $seconds -ge 20) { Write-Output "PASS $Case at ${seconds}s"; return }
    }
    $failures.Add($Case)
    Write-Output "FAIL $Case retained more than half the tab's extra memory after three minutes."
}

$oldProfile = $env:REGEDIT_UI_TEST_DATA
$app = $null
try {
    $env:REGEDIT_UI_TEST_DATA = New-UiTestProfile (Join-Path $ArtifactDirectory 'profile')
    @{ ShowKeysInList = $ShowKeysInList.IsPresent; ShowParentKeyInList = $true; AutoSyncTree = $true } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $env:REGEDIT_UI_TEST_DATA 'settings.json') -Encoding utf8
    $app = Start-Process -FilePath ([IO.Path]::GetFullPath($Executable)) -ArgumentList 'Computer' -WindowStyle Hidden -PassThru
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150
        $app.Refresh()
        if ($app.HasExited -or $watch.Elapsed.TotalSeconds -gt 30) { throw 'The isolated app did not open its window.' }
    } while ($app.MainWindowHandle -eq [IntPtr]::Zero)
    $root = [Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $strip = Find-Control $root Tab NameProperty 'Registry tabs'
    Wait-TabCount 1
    Start-Sleep -Seconds 3
    Test-Close 'Collapsed HKCR' 1 $false
    Test-Close 'Reopen collapsed HKCR' 1 $false
    Test-Close 'Expanded HKCR' 1 $true
    Add-Tab 2
    Open-Hive $true
    foreach ($cycle in 1..3) { Test-Close "Close duplicate HKCR $cycle" 2 $true }
    Write-Output "Measurements: $log"
    if ($failures.Count) { throw "Memory checks failed for $($failures -join ', ')." }
}
finally {
    $env:REGEDIT_UI_TEST_DATA = $oldProfile
    if ($app) {
        if (!$app.HasExited) {
            $null = $app.CloseMainWindow()
            if (!$app.WaitForExit(10000)) { $app.Kill() }
        }
        $app.Dispose()
    }
}
