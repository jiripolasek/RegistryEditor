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

function Start-LaunchProcess([string[]] $Arguments, [string] $DataDirectory, [switch] $UseProfileDirectory, [switch] $Redirect,
    [switch] $ConsoleLauncher, [switch] $RedirectError) {
    $path = if ($ConsoleLauncher) { [IO.Path]::ChangeExtension($Executable, '.com') } else { $Executable }
    $start = [Diagnostics.ProcessStartInfo]::new($path)
    $start.UseShellExecute = $false
    $start.Environment['REGEDIT_UI_TEST_DATA'] = $DataDirectory
    if ($Redirect) {
        $start.RedirectStandardOutput = $true
        $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    }
    if ($RedirectError) {
        $start.RedirectStandardError = $true
        $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    }
    if ($UseProfileDirectory) { $start.WorkingDirectory = $DataDirectory }
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    return [Diagnostics.Process]::Start($start)
}

function Invoke-ConsoleWorker([string] $Folder, [string] $Flag) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
    $start.UseShellExecute = $true
    $start.WindowStyle = 'Hidden'
    foreach ($arg in '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Launch.CommandLine.ps1'),
        '-Executable', $Executable, '-TestDataDirectory', $folder, '-Flag', $flag) { $start.ArgumentList.Add($arg) }
    $worker = [Diagnostics.Process]::Start($start)
    try {
        if (-not $worker.WaitForExit(30000)) { $worker.Kill($true); throw "Timed out testing Command Prompt $flag." }
        $report = Get-Content -LiteralPath (Join-Path $folder 'launch.json') -Raw
        if ($worker.ExitCode) { throw $report }
        $report | ConvertFrom-Json
    } finally { $worker.Dispose() }
}

function Test-ConsoleFind {
    $folder = New-UiTestProfile (Join-Path $profilePath 'Find')
    $settings = Join-Path $folder 'settings.json'
    $saved = '{"Tabs":[{"Address":"HKEY_CURRENT_USER"}]}'
    [IO.File]::WriteAllText($settings, $saved)

    function Invoke-TestFind([string[]] $Arguments, [int] $ExpectedExit = 0, [switch] $Direct, [string] $ExpectedError) {
        $process = Start-LaunchProcess (@('find') + $Arguments) $folder -Redirect -RedirectError -ConsoleLauncher:(-not $Direct)
        try {
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            if (-not $process.WaitForExit(20000) -or -not $stdout.Wait(5000) -or -not $stderr.Wait(5000)) {
                throw "Timed out waiting for find $Arguments."
            }
            if ($process.ExitCode -ne $ExpectedExit -or [string]::IsNullOrWhiteSpace($stderr.Result) -ne ($ExpectedExit -eq 0) -or
                ($ExpectedError -and -not $stderr.Result.Contains($ExpectedError))) {
                throw "find $Arguments exited with $($process.ExitCode). stdout=$($stdout.Result) stderr=$($stderr.Result)"
            }
            $stdout.Result.TrimEnd([char]13, [char]10)
        } finally {
            if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
            $process.Dispose()
        }
    }

    $plain = Invoke-TestFind @('HKCU\Environment', 'TEMP match:names') -Direct
    if ($plain -ne ('HKEY_CURRENT_USER\Environment' + [char]9 + 'TEMP')) { throw "Unexpected find text: $plain" }
    $json = Invoke-TestFind @('HKCU\Environment', 'TEMP match:names', '--32', '--format', 'json')
    $rows = @(ConvertFrom-Json -InputObject $json)
    if ($rows.Count -ne 1 -or $rows[0].path -ne 'HKEY_CURRENT_USER\Environment' -or
        $rows[0].valueName -ne 'TEMP' -or $rows[0].view -ne 32) { throw "Unexpected find JSON: $json" }
    Set-Clipboard -Value 'regedit2://HKCU/Environment?view=32'
    $link = Invoke-TestFind @('--clipboard', 'TEMP match:names', '--64', '--format=links')
    if ($link -ne 'regedit2://HKCU/Environment?view=32&value=TEMP') { throw "Unexpected find link: $link" }
    $missing = 'HKCU\Software\Missing-' + [guid]::NewGuid().ToString('N')
    foreach ($query in 'test', 'activity:edited') {
        if ((Invoke-TestFind @($missing, $query, '--format', 'json') 2 -ExpectedError (Split-Path -Leaf $missing)) -ne '') {
            throw 'An invalid search root wrote to stdout.'
        }
    }
    if ((Invoke-TestFind @('HKCU\Environment', '--no-sandbox match:names', '--format', 'json')) -ne '[]') {
        throw 'A literal query starting with dashes did not return an empty array.'
    }
    if ((Invoke-TestFind @('HKCU', 'match:bogus') 2) -ne '') { throw 'Invalid find query wrote to stdout.' }
    if ([IO.File]::ReadAllText($settings) -cne $saved) { throw 'find changed the saved session.' }
    $cancel = Invoke-ConsoleWorker $folder 'find'
    if ($cancel.code -ne 130 -or -not $cancel.message) { throw "Unexpected Ctrl+C result: $cancel" }
    $desktop = [Diagnostics.Process]::GetProcessById($cancel.id)
    try {
        $null = $desktop.Handle
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $desktop.Refresh()
            if ($desktop.HasExited) { throw 'find exited without showing a desktop search.' }
            $handle = $desktop.MainWindowHandle.ToInt64()
            if ($handle) {
                $items = @(Read-Ui $handle)
                if ($items.name -contains 'Find: TEMP' -and $items.automationId -contains 'EntriesList') { break }
            }
            Start-Sleep -Milliseconds 150
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($items.name -notcontains 'Find: TEMP' -or $items.automationId -notcontains 'EntriesList') {
            throw 'No editor search appeared for find without a console.'
        }
        if (-not $desktop.CloseMainWindow() -or -not $desktop.WaitForExit(15000) -or $desktop.ExitCode) {
            throw 'Could not close the desktop search.'
        }
    } finally {
        if (-not $desktop.HasExited) { $desktop.Kill(); $desktop.WaitForExit() }
        $desktop.Dispose()
    }
    $case = 'Find in the console with text, JSON, clipboard links, separate diagnostics, exit codes and Ctrl+C'
    $results.Add(@{ name = $case; status = 'PASS' })
    Write-Output "PASS: $case"
}

function Test-CommandLineInfo {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::ChangeExtension($Executable, '.dll')).ProductVersion.Split('+')[0]
    foreach ($flag in '--version', '--help') {
        $folder = New-UiTestProfile (Join-Path $profilePath $flag.TrimStart('-'))
        $settings = Join-Path $folder 'settings.json'
        $saved = '{"Tabs":[{"Address":"HKEY_CURRENT_USER"}]}'
        [IO.File]::WriteAllText($settings, $saved)
        $sender = Start-LaunchProcess @($flag) $folder -Redirect
        try {
            $read = $sender.StandardOutput.ReadToEndAsync()
            if (-not $sender.WaitForExit(15000) -or $sender.ExitCode -ne 0) { throw "Redirected $flag did not exit cleanly." }
            $output = $read.GetAwaiter().GetResult().TrimEnd()
            if ($flag -eq '--version' -and $output -cne $version) { throw "Expected $version, received '$output'." }
            if ($flag -eq '--help' -and ($output -notlike "*$version*" -or $output -notlike '*--new-tab*' -or
                $output -notlike '*--workspace*' -or $output -notlike '*--version*' -or $output -notlike '*Examples*')) {
                throw 'Missing version, switches or examples in redirected help.'
            }
        } finally {
            if (-not $sender.HasExited) { $sender.Kill(); $sender.WaitForExit() }
            $sender.Dispose()
        }

        $aliases = if ($flag -eq '--version') { '-v' } else { '-h', '/?' }
        foreach ($alias in $aliases) {
            $sender = Start-LaunchProcess @($alias) $folder -ConsoleLauncher -Redirect
            try {
                $read = $sender.StandardOutput.ReadToEndAsync()
                if (-not $sender.WaitForExit(15000) -or $sender.ExitCode -ne 0 -or
                    -not $read.Wait(5000) -or $read.Result.TrimEnd() -cne $output) {
                    throw "regedit2.com $alias did not return the expected redirected output."
                }
            } finally {
                if (-not $sender.HasExited) { $sender.Kill($true); $sender.WaitForExit() }
                $sender.Dispose()
            }
        }

        $launch = Invoke-ConsoleWorker $folder $flag
        $process = [Diagnostics.Process]::GetProcessById($launch.id)
        try {
            # Keep a process handle open so the exit code is available after the window closes.
            $null = $process.Handle
            # Screen rows have padding and may wrap at the console width.
            if (($launch.screen -replace '\s') -cne ($output -replace '\s')) {
                throw "Command Prompt and redirected $flag disagree. Screen contents: $($launch.screen)"
            }
            $deadline = [DateTime]::UtcNow.AddSeconds(30)
            do {
                $process.Refresh()
                if ($process.HasExited) { throw "Interactive $flag exited with code $($process.ExitCode)." }
                $handle = $process.MainWindowHandle.ToInt64()
                if ($handle) {
                    $tree = & winapp ui inspect -w "$handle" -d 14 --json --on local
                    if ($LASTEXITCODE -eq 0) {
                        $items = @(Get-Elements (($tree | ConvertFrom-Json).windows[0].elements))
                        if ($items.automationId -contains 'CommandLineClose' -and $items.name -contains "Version $version") { break }
                    }
                }
                Start-Sleep -Milliseconds 150
            } while ([DateTime]::UtcNow -lt $deadline)
            if ([DateTime]::UtcNow -ge $deadline) { throw "Missing $flag window or version $version. Found $($items.name)." }
            if ($items.automationId -contains 'EntriesList' -or
                ($items.automationId -contains 'CommandLineUsage') -ne ($flag -eq '--help')) {
                throw "Unexpected content for $flag."
            }
            if ($ResultsFile) {
                $image = Join-Path (Split-Path -Parent $ResultsFile) "command-line-$($flag.TrimStart('-')).png"
                & winapp ui screenshot -w "$handle" --output $image --on local | Out-Null
            }
            if ($flag -eq '--help') {
                $example = $items | Where-Object { $_.type -eq 'Button' -and $_.name -eq 'Copy' -and $_.automationId -ne 'CommandLineCopy' } |
                    Select-Object -First 1
                if (-not $example) { throw 'No copyable example in the help window.' }
                & winapp ui invoke $example.selector --action invoke -w "$handle" --on local | Out-Null
                $command = [string](Get-Clipboard -Raw)
                if ($LASTEXITCODE -or $command -notlike 'regedit2.exe *' -or $command.Contains([char]10) -or -not $output.Contains($command)) {
                    throw 'Copying an individual example did not produce one of the listed commands.'
                }
            }
            & winapp ui invoke CommandLineCopy --action invoke -w "$handle" --on local | Out-Null
            if ($LASTEXITCODE -or ([string](Get-Clipboard -Raw)).TrimEnd() -cne $output) { throw "Copy disagrees with $flag output." }
            & winapp ui invoke CommandLineClose --action invoke -w "$handle" --on local | Out-Null
            if ($LASTEXITCODE -or -not $process.WaitForExit(15000)) { throw "Could not close $flag." }
            if ($process.ExitCode -ne 0) { throw "$flag exited with code $($process.ExitCode)." }
            if (([string](Get-Clipboard -Raw)).TrimEnd() -cne $output) { throw "Copied $flag text did not survive closing the window." }
            if ([IO.File]::ReadAllText($settings) -cne $saved) { throw "$flag changed the saved session." }
            $case = "Show $flag in Command Prompt, redirected output and a desktop window"
            $results.Add(@{ name = $case; status = 'PASS' })
            Write-Output "PASS: $case"
        } finally {
            if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
            $process.Dispose()
        }
    }
}

function Read-Ui($Handle = [UxTestWindow]::TargetWindow) {
    $tree = & winapp ui inspect -w "$Handle" -d 14 --json --on local
    if ($LASTEXITCODE -eq 0) { Get-Elements (($tree | ConvertFrom-Json).windows[0].elements) }
}

function Wait-LaunchTabs($Process, [string[]] $Expected, [switch] $AnyOrder) {
    if ($AnyOrder) { $Expected = @($Expected | Sort-Object) }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $Process.Refresh()
        if ($Process.HasExited) { throw "Expected a window for $Expected, but the process exited with $($Process.ExitCode)." }
        $handle = $Process.MainWindowHandle.ToInt64()
        if ($handle) {
            $elements = @(Read-Ui $handle)
            if ($elements) {
                $tabs = @($elements | Where-Object type -eq TabItem | Sort-Object x | ForEach-Object name)
                if ($AnyOrder) { $tabs = @($tabs | Sort-Object) }
                if ($elements.automationId -contains 'EntriesList' -and ($tabs -join ',') -eq ($Expected -join ',')) { return }
            }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Expected tabs $Expected in process $($Process.Id), found $tabs."
}

function Send-TabRequest([string[]] $Arguments, [string] $DataDirectory, [string[]] $Concurrent) {
    $requests = [Collections.Generic.List[Diagnostics.Process]]::new()
    try {
        $requests.Add((Start-LaunchProcess $Arguments $DataDirectory))
        if ($Concurrent) { $requests.Add((Start-LaunchProcess $Concurrent $DataDirectory)) }
        foreach ($request in $requests) {
            if (-not $request.WaitForExit(15000) -or $request.ExitCode -ne 0) { throw 'The --new-tab sender did not exit cleanly.' }
        }
    } finally {
        foreach ($request in $requests) {
            if (-not $request.HasExited) { $request.Kill(); $request.WaitForExit() }
            $request.Dispose()
        }
    }
}

function Test-WindowRouting {
    $routingProfile = New-UiTestProfile (Join-Path $profilePath 'Routing')
    $windows = [Collections.Generic.List[Diagnostics.Process]]::new()
    try {
        $first = Start-LaunchProcess @('--new-tab', 'HKCU\Environment') $routingProfile
        $windows.Add($first)
        Wait-LaunchTabs $first @('Environment')
        $launcher = Start-LaunchProcess @('--new-window', 'HKCU\Control Panel') $routingProfile -ConsoleLauncher
        try {
            if (-not $launcher.WaitForExit(15000) -or $launcher.ExitCode -ne 0) { throw 'Launcher waited for the editor to close.' }
            $child = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($launcher.Id) AND Name = 'regedit2.exe'"
            if ($child.ExecutablePath -ne $Executable) { throw 'The launcher did not start its adjacent editor.' }
            $second = [Diagnostics.Process]::GetProcessById($child.ProcessId)
            $null = $second.Handle
        } finally {
            if (-not $launcher.HasExited) { $launcher.Kill($true); $launcher.WaitForExit() }
            $launcher.Dispose()
        }
        $windows.Add($second)
        Wait-LaunchTabs $second @('Control Panel')
        # New tabs follow the most recently active editor. A visible window can still be in the background.
        [UxTestWindow]::TargetWindow = $second.MainWindowHandle
        Set-TestWindowForeground

        Send-TabRequest @('HKLM\Software', '--32', '--new-tab', '--tab', 'regedit2://HKCU/Environment?value=TEMP') $routingProfile
        Wait-LaunchTabs $second @('Control Panel', 'Software · 32-bit', 'Environment')
        Send-TabRequest @('--new-tab') $routingProfile
        Wait-LaunchTabs $second @('Control Panel', 'Software · 32-bit', 'Environment', 'Environment')
        Set-Clipboard -Value 'HKCU:\Software'
        Send-TabRequest @('--new-tab', '--clipboard') $routingProfile
        Wait-LaunchTabs $second @('Control Panel', 'Software · 32-bit', 'Environment', 'Environment', 'Software')
        Send-TabRequest @('--new-tab', 'HKCU\Console') $routingProfile -Concurrent @('--new-tab', 'HKLM\SYSTEM')
        Wait-LaunchTabs $second @('Control Panel', 'Software · 32-bit', 'Environment', 'Environment', 'Software', 'Console', 'SYSTEM') -AnyOrder
        Wait-LaunchTabs $first @('Environment')

        $other = Start-LaunchProcess @('--new-tab', 'HKCU') (New-UiTestProfile (Join-Path $profilePath 'Other'))
        $windows.Add($other)
        Wait-LaunchTabs $other @('HKEY_CURRENT_USER')
        foreach ($window in $windows) {
            if (-not $window.CloseMainWindow() -or -not $window.WaitForExit(15000) -or $window.ExitCode -ne 0) {
                throw "Could not close the routing test window $($window.Id) cleanly."
            }
        }
        $case = 'Route new tabs to the active editor while keeping new windows and profiles separate'
        $results.Add(@{ name = $case; status = 'PASS' })
        Write-Output "PASS: $case"
    } finally {
        foreach ($window in $windows) {
            if (-not $window.HasExited) { $window.Kill(); $window.WaitForExit() }
            $window.Dispose()
        }
    }
}

function Test-Launch(
    [string] $Case, [string[]] $Arguments, [string] $ExpectedAddress, [switch] $Notice,
    [string[]] $ExpectedTabs, [string] $ExpectedValue, [string] $ExpectedInspector, [string] $ExpectedWarning, [string] $SelectTab,
    [string] $ExpectedTool, [string] $ExpectedPreview, [switch] $FindDialog, [switch] $PreserveTabs, [string] $ExpectedNotice
) {
    if ($PreserveTabs -or $ExpectedPreview) {
        $before = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        $addresses = @($before.Tabs | ForEach-Object Address)
    }
    $process = Start-LaunchProcess $Arguments $profilePath -UseProfileDirectory:([bool]$ExpectedPreview)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        $previewClosed = $false
        do {
            $process.Refresh()
            if ($process.HasExited) { throw "The test window exited during $Case." }
            if ($ExpectedPreview -and -not $previewClosed) {
                $windows = & winapp ui list-windows --json --on local | ConvertFrom-Json
                $preview = $windows | Where-Object { $_.processId -eq $process.Id -and $_.title -like "*$ExpectedPreview*" }
                if ($preview) {
                    $tree = & winapp ui inspect -w "$($preview.hwnd)" -d 14 --json --on local
                    $elements = @(Get-Elements (($tree | ConvertFrom-Json).windows[0].elements))
                    $target = $elements | Where-Object automationId -eq 'RegFileTarget'
                    $import = $elements | Where-Object automationId -eq 'RegFileImport'
                    $view = if ($Arguments -contains '--32') { '32-bit' } else { '64-bit' }
                    if ($import.isEnabled -and $target.name -eq "Import registry view: $view") {
                        [UxTestWindow]::CloseWindow([long]$preview.hwnd)
                        do {
                            $remaining = & winapp ui list-windows --json --on local | ConvertFrom-Json
                        } while ($preview.hwnd -in $remaining.hwnd -and [DateTime]::UtcNow -lt $deadline)
                        $previewClosed = $true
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
                    $expectedTitle = if ($ExpectedPreview) { $ExpectedTabs[0] } else { ($ExpectedAddress -split '\\')[-1] }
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
                    elseif ($FindDialog) {
                        $scope = $elements | Where-Object automationId -eq 'SearchScope'
                        $inputBox = $elements | Where-Object automationId -eq 'QueryInput'
                        $close = $elements | Where-Object { $_.automationId -eq 'CloseButton' -and $_.name -eq 'Cancel' }
                        if ($scope -and $inputBox -and $close -and $elements.name -contains 'Find in registry') {
                            if ($scope.isEnabled -ne ($ExpectedAddress -ne 'Computer') -or $inputBox.value -or
                                $elements.name -like 'Find: *') { throw "Unexpected Find dialog state for $Case." }
                            break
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
            if ($ExpectedPreview -and -not $previewClosed) {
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
            if ($ExpectedNotice -and $elements.name -notcontains $ExpectedNotice) { throw "Missing notice for $Case. Expected $ExpectedNotice" }
            $ok = @($elements | Where-Object { $_.type -eq 'Button' -and $_.name -eq 'OK' })
            if ($ok.Count -ne 1) { throw 'Expected one OK button on the startup notice.' }
            & winapp ui invoke $ok[0].selector --action invoke -w "$hwnd" --on local | Out-Null
            if ($LASTEXITCODE) { throw 'Could not dismiss the startup notice.' }
        }
        if ($FindDialog) {
            # The tab strip also has a CloseButton. Target the dialog's Cancel button by name.
            & winapp ui invoke 'Cancel' --action invoke -w "$hwnd" --on local | Out-Null
            if ($LASTEXITCODE) { throw "Could not cancel Find for $Case." }
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            do {
                $items = @(Read-Ui $hwnd)
                if ($items.automationId -contains 'EntriesList' -and $items.automationId -notcontains 'QueryInput') { break }
                Start-Sleep -Milliseconds 150
            } while ([DateTime]::UtcNow -lt $deadline)
            if ($items.automationId -notcontains 'EntriesList' -or $items.automationId -contains 'QueryInput' -or
                $items.name -like 'Find: *') { throw 'Cancel did not leave Find idle.' }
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
        if ($ExpectedPreview) {
            if ((ConvertTo-Json -InputObject $saved.WindowSessions -Depth 20) -cne (ConvertTo-Json -InputObject $before.WindowSessions -Depth 20)) {
                throw "Preview changed the saved windows for $Case."
            }
        }
        elseif ($PreserveTabs) {
            if (($addresses -join '|') -ne (@($saved.Tabs | ForEach-Object Address) -join '|')) {
                throw "Saved tabs changed during $Case."
            }
        }
        elseif ($ExpectedAddress -and $ExpectedAddress -notin @($saved.Tabs | ForEach-Object { $_.Address })) {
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

. (Join-Path $PSScriptRoot 'UiTestWindow.ps1')
Test-ConsoleFind
Test-CommandLineInfo
Test-WindowRouting
Test-Launch 'Fresh launch and clean shutdown' @() 'HKEY_CURRENT_USER'
Test-Launch 'Explicit registry location' @('HKCU\Software') 'HKEY_CURRENT_USER\Software'
Test-Launch 'Restore saved registry locations' @() 'HKEY_CURRENT_USER\Software' -ExpectedTabs @('HKEY_CURRENT_USER', 'Software')

$previewName = 'Příliš žlutý.REG'
$previewKey = 'Software\RegeditPreview-' + [guid]::NewGuid().ToString('N')
$previewPath = Join-Path $profilePath $previewName
[IO.File]::WriteAllLines($previewPath, @('Windows Registry Editor Version 5.00', '', "[HKEY_CURRENT_USER\$previewKey]", '"Test"="Sample"'), [Text.Encoding]::Unicode)
Test-Launch 'Preview a relative file without importing it' @('--preview', $previewName, '--32') `
    -ExpectedPreview $previewName -ExpectedTabs @('Computer · 32-bit')
Test-Launch 'Preview an absolute file from Explorer in the default view' @('--preview', $previewPath) `
    -ExpectedPreview $previewName -ExpectedTabs @('Computer')
if (Test-Path -LiteralPath "HKCU:\$previewKey") { throw 'Opening a preview applied the registry file.' }
Test-Launch 'Restore only the original tabs after previews' @() 'HKEY_CURRENT_USER\Software' -ExpectedTabs @('HKEY_CURRENT_USER', 'Software')
Test-Launch 'Registry key ending in .reg' @('HKCR\.reg') 'HKEY_CLASSES_ROOT\.reg'
Test-Launch 'Preview requires a single file' @('--preview', $previewPath, $previewPath) 'Computer' -Notice `
    -ExpectedNotice 'Use --preview with one .reg file and optionally --32 or --64.'

Set-Clipboard -Value 'regedit2://HKLM/SOFTWARE/Microsoft/Windows%20NT/CurrentVersion?value=CurrentBuild&view=64'
Test-Launch 'Select a value from a clipboard link' @('--clipboard', '--32') 'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion' `
    -ExpectedTabs @('CurrentVersion') -ExpectedValue 'CurrentBuild'
Set-Clipboard -Value '--new-window'
Test-Launch 'Reject a clipboard switch before opening any tabs' @('HKCU', '--tab', '--clipboard') 'Computer' -Notice -ExpectedTabs @('Computer')
Test-Launch 'Open Find at Computer without starting a scan' @('--find-dialog') 'Computer' -FindDialog
Set-Clipboard -Value '[HKEY_CURRENT_USER\Software]'
Test-Launch 'Open Find at a clipboard key on background tab activation' @('--clipboard', '--find-dialog', '--tab', 'HKCU\Environment') `
    'HKEY_CURRENT_USER\Software' -SelectTab 'Software' -FindDialog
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
Test-Launch 'Open a single value link through the installer command' @('--open-link', 'regedit2://HKCU/Environment?value=TEMP') `
    'HKEY_CURRENT_USER\Environment' -ExpectedValue 'TEMP'
Test-Launch 'Reject extra installer link arguments' @('--open-link', 'regedit2://HKCU', '--32') 'Computer' -Notice -ExpectedTabs @('Computer')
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

Test-Launch 'Reject a non-registry file' @('--preview', 'not-a-registry-file.txt') 'Computer' -Notice

$environment = @{ Hive = [int][Microsoft.Win32.RegistryHive]::CurrentUser; SubKey = 'Environment' }
$software = @{ Hive = [int][Microsoft.Win32.RegistryHive]::LocalMachine; SubKey = 'Software'; View = [int][Microsoft.Win32.RegistryView]::Registry32 }
$settings = @{
    StartupMode = 2
    StartupWorkspace = 'Usual'
    Tabs = @(@{ Address = 'HKEY_CURRENT_USER' })
    Workspaces = @(
        @{ Name = 'Usual'; Tabs = @($environment); Searches = @(); Watches = @() }
        @{ Name = 'CLI check'; Tabs = @($software, $environment); Searches = @(); Watches = @() }
    )
}
[IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 6))
Test-Launch 'Open a named workspace with its saved views' @('--workspace', 'cli CHECK') `
    'HKEY_CURRENT_USER\Environment' -ExpectedTabs @('Software · 32-bit', 'Environment') -PreserveTabs
Test-Launch 'Report a missing workspace' @('--workspace=Missing') 'Computer' -ExpectedTabs @('Computer') -ExpectedWarning 'Could not open workspace' -PreserveTabs
Test-Launch 'Keep the configured workspace on the next launch' @() 'HKEY_CURRENT_USER\Environment' -ExpectedTabs @('Environment')
Test-Launch 'A bare new window bypasses the configured workspace' @('--new-window') 'Computer' -ExpectedTabs @('Computer')
Test-Launch 'Reject conflicting window choices' @('--new-tab', 'HKCU', '--tab', '--new-window', 'HKLM') 'Computer' -Notice

if ($ResultsFile) {
    @{ results = $results.ToArray() } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ResultsFile -Encoding utf8
}
