param(
    [Parameter(Mandatory)][string] $Executable,
    [Parameter(Mandatory)][string] $TestDataDirectory,
    [string] $ResultsFile
)

$ErrorActionPreference = 'Stop'
$results = [Collections.Generic.List[object]]::new()
$launchesById = @{}
. (Join-Path $PSScriptRoot 'UiTestProfile.ps1')
Assert-UiTestBuild $Executable
if ($ResultsFile) { Assert-UiTestPath $ResultsFile }
$Executable = [IO.Path]::GetFullPath($Executable)
$profilePath = New-UiTestProfile $TestDataDirectory
$settingsPath = Join-Path $profilePath 'settings.json'

function Get-Elements($Nodes) {
    foreach ($node in $Nodes) {
        $node
        if ($node.children) { Get-Elements $node.children }
    }
}

function Test-Launch(
    [string] $Case, [string[]] $Arguments, [string] $ExpectedAddress, [switch] $Notice,
    [string[]] $ExpectedTabs, [string] $ExpectedValue, [string] $ExpectedInspector, [string] $ExpectedWarning, [string] $SelectTab,
    [string] $ExpectedTool, [string] $ExpectedPreview
) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute = $false
    $start.Environment['REGEDIT_UI_TEST_DATA'] = $profilePath
    if ($ExpectedPreview) { $start.WorkingDirectory = $profilePath }
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $process.Refresh()
            if ($process.HasExited) { throw "The test window exited during $Case." }
            if ($ExpectedPreview) {
                $windows = & winapp ui list-windows --json --on local | ConvertFrom-Json
                $preview = $windows | Where-Object { $_.processId -eq $process.Id -and $_.title -like "*$ExpectedPreview*" }
                if ($preview) {
                    $tree = & winapp ui inspect -w "$($preview.hwnd)" -d 14 --json --on local
                    $elements = @(Get-Elements (($tree | ConvertFrom-Json).windows[0].elements))
                    $target = $elements | Where-Object automationId -eq 'RegFileTarget'
                    $import = $elements | Where-Object automationId -eq 'RegFileImport'
                    if ($import.isEnabled -and $target.name -eq 'Import registry view: 32-bit') {
                        [UxTestWindow]::CloseWindow([long]$preview.hwnd)
                        do {
                            $remaining = & winapp ui list-windows --json --on local | ConvertFrom-Json
                        } while ($preview.hwnd -in $remaining.hwnd -and [DateTime]::UtcNow -lt $deadline)
                        break
                    }
                }
                Start-Sleep -Milliseconds 150
                continue
            }
            $hwnd = $process.MainWindowHandle.ToInt64()
            if ($hwnd -ne 0) {
                $tree = & winapp ui inspect -w "$hwnd" -d 14 --json --on local
                if ($LASTEXITCODE -eq 0) {
                    $elements = @(Get-Elements (($tree | ConvertFrom-Json).windows[0].elements))
                    $expectedTitle = ($ExpectedAddress -split '\\')[-1]
                    if ($Notice -and $elements.name -contains 'Startup notice') { break }
                    if ($ExpectedTool) {
                        $tool = $elements | Where-Object { $_.type -eq 'TabItem' -and $_.name -eq $ExpectedTool }
                        if ($tool -and $elements.automationId -contains 'RegistryUsageSubkeys') { break }
                        if ($tool -and $elements.automationId -contains 'BottomTabs' -and $elements.automationId -contains 'EntriesList') { break }
                    }
                    elseif ($SelectTab) {
                        $tab = $elements | Where-Object { $_.type -eq 'TabItem' -and $_.name -eq $SelectTab }
                        if ($tab -and $elements.automationId -contains 'EntriesList') {
                            if ($elements.automationId -contains 'PrimaryButton') { throw 'A background tab opened a dialog before activation.' }
                            & winapp ui invoke $tab.selector --action select -w "$hwnd" --on local | Out-Null
                            if ($LASTEXITCODE) { throw "Could not activate $SelectTab." }
                            $SelectTab = $null
                        }
                    }
                    elseif ($ExpectedInspector) {
                        $close = $elements | Where-Object { $_.automationId -eq 'PrimaryButton' -and $_.name -eq 'Close' }
                        $heading = $elements | Where-Object { $_.automationId -eq 'ValueNameHeading' -and $_.value -eq $ExpectedInspector }
                        if ($close -and $heading -and $elements.name -contains 'Value inspector') { break }
                    }
                    elseif (-not $Notice -and $elements.automationId -contains 'EntriesList' -and
                        (-not $ExpectedWarning -or $elements.name -contains $ExpectedWarning) -and
                        @($elements | Where-Object { $_.type -eq 'TabItem' -and $_.name -eq $expectedTitle }).Count) {
                        if (-not $ExpectedValue) { break }
                        $row = $elements | Where-Object { $_.type -eq 'ListItem' -and $_.name -like "$ExpectedValue,*" } | Select-Object -First 1
                        if ($row) {
                            $selected = & winapp ui get-property $row.selector --property IsSelected -w "$hwnd" --json --on local
                            if ($LASTEXITCODE -eq 0 -and ($selected | ConvertFrom-Json).properties.IsSelected -eq 'True') { break }
                        }
                    }
                }
            }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        if ([DateTime]::UtcNow -ge $deadline) {
            if ($ExpectedPreview) {
                $titles = ($windows | Where-Object processId -eq $process.Id).title -join ', '
                throw "Timed out waiting for $Case. Windows: $titles. Import enabled: $($import.isEnabled). Target: $($target.name)."
            }
            $visibleTabs = @($elements | Where-Object type -eq TabItem | ForEach-Object name)
            throw "Expected UI did not appear for $Case. Visible tabs: $visibleTabs."
        }
        if ($ExpectedTabs) {
            $tabs = @($elements | Where-Object type -eq TabItem | Sort-Object x | ForEach-Object name)
            if (($tabs -join ',') -ne ($ExpectedTabs -join ',')) { throw "Unexpected tabs for $Case. Found $tabs." }
        }
        if ($Notice) {
            $ok = @($elements | Where-Object { $_.type -eq 'Button' -and $_.name -eq 'OK' })
            if ($ok.Count -ne 1) { throw 'Expected one OK button on the startup notice.' }
            & winapp ui invoke $ok[0].selector --action invoke -w "$hwnd" --on local | Out-Null
            if ($LASTEXITCODE) { throw 'Could not dismiss the startup notice.' }
        }
        if ($ExpectedInspector) {
            & winapp ui invoke $close.selector --action invoke -w "$hwnd" --on local | Out-Null
            if ($LASTEXITCODE) { throw 'Could not close the value inspector.' }
        }
        $process.Refresh()
        if (-not $process.CloseMainWindow()) { throw "Could not request window close for $Case." }
        if (-not $process.WaitForExit(15000)) { throw "Timed out closing the window for $Case." }
        if ($process.ExitCode -ne 0) { throw "App exited with code $($process.ExitCode) for $Case." }
        $saved = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        if ($ExpectedAddress -and $ExpectedAddress -notin @($saved.Tabs | ForEach-Object { $_.Address })) {
            throw "Session for $Case is missing $ExpectedAddress."
        }
        # All launches share this profile's logs, and Windows can reuse an earlier process ID.
        $launchesById[$process.Id]++
        $logFiles = Get-ChildItem -LiteralPath (Join-Path $profilePath 'Logs') -Filter '*.log'
        foreach ($event in 'started', 'stopped') {
            $entries = @($logFiles | Select-String -SimpleMatch "[$($process.Id)] JPSoftworks.Regedit.App: Registry Editor $event")
            if ($entries.Count -ne $launchesById[$process.Id]) { throw "Expected one new '$event' log entry for the $Case process." }
        }
        $results.Add(@{ name = $Case; status = 'PASS' })
        Write-Output "PASS: $Case"
    }
    finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

Test-Launch 'Fresh launch and clean shutdown' @() 'HKEY_CURRENT_USER'
Test-Launch 'Explicit registry location' @('HKCU\Software') 'HKEY_CURRENT_USER\Software'
Test-Launch 'Restore saved registry locations' @() 'HKEY_CURRENT_USER\Software' -ExpectedTabs @('HKEY_CURRENT_USER', 'Software')
Test-Launch 'Open both registry views in one window' @('HKLM\Software', '--32', '--tab', '--64', 'HKLM\Software') `
    'HKEY_LOCAL_MACHINE\Software' -ExpectedTabs @('Software · 32-bit', 'Software')
Test-Launch 'Select a named value in the last tab' `
    @('HKCU\Software', '--default', '--tab', 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion', '--value', 'currentbuild') `
    'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ExpectedTabs @('Software', 'CurrentVersion') -ExpectedValue 'CurrentBuild'
Test-Launch 'Select the unnamed default value' @('HKCU\Software', '--default') 'HKEY_CURRENT_USER\Software' -ExpectedValue '(Default)'
Test-Launch 'Select a value from a registry link' @('--32', 'regedit2://HKLM/SOFTWARE/Microsoft/Windows%20NT/CurrentVersion?value=current%42uild&view=64') `
    'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ExpectedValue 'CurrentBuild'
Test-Launch 'Select the unnamed value from a registry link' @('regedit2://HKCR/exefile?view=64&value=') `
    'HKEY_CLASSES_ROOT\exefile' -ExpectedValue '(Default)'
Test-Launch 'Reject duplicate value options in a link' @('regedit2://HKCU?value=&value=Other') 'Computer' -Notice -ExpectedTabs @('Computer')
Test-Launch 'Open the inspector for a named value' `
    @('HKCU\Software', '--tab', 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion', '--inspect', 'currentbuild') `
    'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ExpectedInspector 'CurrentBuild'
Test-Launch 'Inspect the stored default when a background tab is activated' `
    @('HKCR\exefile', '--inspect', '--default', '--tab', 'HKCU\Software') `
    'HKEY_CLASSES_ROOT\exefile' -SelectTab 'exefile' -ExpectedInspector '(Default)'
Test-Launch 'Report an unset default without opening the inspector' `
    @('HKCU\Software', '--inspect', '--default') 'HKEY_CURRENT_USER\Software' -ExpectedWarning '(value not set)'
Test-Launch 'Report a missing value without opening the inspector' `
    @('HKCU\Software', '--inspect', 'MissingInspectionTarget') 'HKEY_CURRENT_USER\Software' -ExpectedWarning 'Value missing'
Test-Launch 'Reject a missing value name' @('HKCU', '--value', '--tab', 'HKLM') 'Computer' -Notice -ExpectedTabs @('Computer')
Test-Launch 'Reject an incomplete second tab' @('HKU', '--tab') 'Computer' -Notice -ExpectedTabs @('Computer')
Test-Launch 'Malformed activation presents a startup notice' @('invalid-hive\key') 'Computer' -Notice
Test-Launch 'Run a search' @('HKCU\Environment', '--search', 'TEMP') 'HKEY_CURRENT_USER\Environment' -ExpectedTool 'Find: TEMP'
Test-Launch 'Scan for anomalies' @('--anomalies', 'HKCU\Environment') 'HKEY_CURRENT_USER\Environment' -ExpectedTool 'Find: Anomalies'
Test-Launch 'Watch a local value' @('HKCU\Environment', '--watch', '--value', 'TEMP') 'HKEY_CURRENT_USER\Environment' -ExpectedTool 'Watches'
Test-Launch 'Open Registry Usage' @('HKCU\Environment', '--usage') -ExpectedTool 'Registry Usage'
Test-Launch 'Reject an invalid query before opening tabs' @('HKCU', '--tab', 'HKLM', '--search', 'match:bogus') 'Computer' -Notice

. (Join-Path $PSScriptRoot 'UiTestWindow.ps1')
$previewName = 'Launch preview.reg'
$previewKey = 'Software\RegeditPreview-' + [guid]::NewGuid().ToString('N')
$previewPath = Join-Path $profilePath $previewName
[IO.File]::WriteAllLines($previewPath, @('Windows Registry Editor Version 5.00', '', "[HKEY_CURRENT_USER\$previewKey]", '"Test"="Sample"'), [Text.Encoding]::Unicode)
Test-Launch 'Preview a relative file without importing it' @('--preview', $previewName, '--32') 'Computer' -ExpectedPreview $previewName
if (Test-Path -LiteralPath "HKCU:\$previewKey") { throw 'Opening a preview applied the registry file.' }
Test-Launch 'Reject a non-registry file' @('--preview', 'not-a-registry-file.txt') 'Computer' -Notice

$environment = @{ Hive = [int][Microsoft.Win32.RegistryHive]::CurrentUser; SubKey = 'Environment' }
$software = @{ Hive = [int][Microsoft.Win32.RegistryHive]::LocalMachine; SubKey = 'Software'; View = [int][Microsoft.Win32.RegistryView]::Registry32 }
$settings = @{
    StartupMode = 2
    StartupWorkspace = 'Usual'
    Workspaces = @(
        @{ Name = 'Usual'; Tabs = @($environment); Searches = @(); Watches = @() }
        @{ Name = 'CLI check'; Tabs = @($software, $environment); Searches = @(); Watches = @() }
    )
}
[IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 6))
Test-Launch 'Open a named workspace with its saved views' @('--workspace', 'cli CHECK') `
    'HKEY_CURRENT_USER\Environment' -ExpectedTabs @('Software · 32-bit', 'Environment')
Test-Launch 'Report a missing workspace' @('--workspace=Missing') 'Computer' -ExpectedTabs @('Computer') -ExpectedWarning 'Could not open workspace'
Test-Launch 'Keep the configured workspace on the next launch' @() 'HKEY_CURRENT_USER\Environment' -ExpectedTabs @('Environment')

if ($ResultsFile) {
    @{ results = $results.ToArray() } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ResultsFile -Encoding utf8
}
