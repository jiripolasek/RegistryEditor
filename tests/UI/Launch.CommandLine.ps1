param(
    [Parameter(Mandatory)][string] $Executable,
    [Parameter(Mandatory)][string] $TestDataDirectory,
    [Parameter(Mandatory)][ValidateSet('--version', '--help', 'find')][string] $Flag
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'UiTestProfile.ps1')
Assert-UiTestBuild $Executable
Assert-UiTestPath $TestDataDirectory -ForProfile
$result = Join-Path $TestDataDirectory 'launch.json'
try {
    # This worker owns a private console so the test never reads or detaches the caller's terminal.
    Add-Type -Name LaunchConsole -Namespace System -MemberDefinition @'
        [DllImport("kernel32.dll")] public static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern bool ReadConsoleOutputCharacterW(IntPtr handle, [Out] char[] text,
            int length, int origin, out int read);
        [DllImport("kernel32.dll")] public static extern bool FreeConsole();
        [DllImport("kernel32.dll")] public static extern int GetConsoleProcessList([Out] int[] ids, int count);
        [DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool ignore);
        [DllImport("kernel32.dll")] public static extern bool GenerateConsoleCtrlEvent(uint signal, uint group);
'@
    function Read-TestConsole {
        $length = [Console]::BufferWidth * ([Console]::CursorTop + 1)
        $text = [char[]]::new($length)
        $read = 0
        if (-not [LaunchConsole]::ReadConsoleOutputCharacterW([LaunchConsole]::GetStdHandle(-11), $text, $length, 0, [ref]$read)) {
            throw 'Cannot read the Command Prompt screen buffer.'
        }
        return [string]::new($text, 0, $read)
    }

    $env:REGEDIT_UI_TEST_DATA = $TestDataDirectory
    $command = if ($Flag -eq 'find') { 'find HKCU\Environment "TEMP match:names" --format links' } else { $Flag }
    $start = [Diagnostics.ProcessStartInfo]::new($env:ComSpec, ('/d /s /c ""' + $Executable + '" ' + $command + '"'))
    $start.UseShellExecute = $false
    $cmd = [Diagnostics.Process]::Start($start)
    try {
        if (-not $cmd.WaitForExit(15000) -or $cmd.ExitCode -ne 0) { throw "Command Prompt $Flag did not exit cleanly." }
        $screen = Read-TestConsole
    } finally {
        if (-not $cmd.HasExited) { $cmd.Kill($true); $cmd.WaitForExit() }
        $cmd.Dispose()
    }

    # A /c command waits for GUI apps too. Check the next prompt in an interactive shell.
    [Console]::Clear()
    $start = [Diagnostics.ProcessStartInfo]::new($env:ComSpec, '/d /q')
    $start.WorkingDirectory = Split-Path -Parent $Executable
    $start.Environment['PROMPT'] = 'TEST_PROMPT$G'
    $start.RedirectStandardInput = $true
    $cmd = [Diagnostics.Process]::Start($start)
    try {
        $cmd.StandardInput.WriteLine("regedit2 $command")
        $cmd.StandardInput.WriteLine('exit')
        if (-not $cmd.WaitForExit(15000) -or $cmd.ExitCode -ne 0) { throw "Interactive regedit2 $Flag failed." }
        $interactive = (Read-TestConsole) -replace '\s'
        if (-not $interactive.EndsWith("TEST_PROMPT>$($screen -replace '\s')TEST_PROMPT>")) {
            throw "regedit2 $Flag did not finish writing before the next prompt. Found $interactive"
        }
    } finally {
        if (-not $cmd.HasExited) { $cmd.Kill($true); $cmd.WaitForExit() }
        $cmd.Dispose()
    }

    if ($Flag -eq 'find') {
        if (($screen -replace '\s') -ne 'regedit2://HKCU/Environment?view=64&value=TEMP') {
            throw "Unexpected find output in Command Prompt: $screen"
        }

        # Send Ctrl+C only to this private worker console, after both launcher and editor have attached.
        $ids = [int[]]::new(3)
        if ([LaunchConsole]::GetConsoleProcessList($ids, $ids.Length) -ne 1 -or $ids[0] -ne $PID) {
            throw 'Cancellation requires a private test console.'
        }
        $start = [Diagnostics.ProcessStartInfo]::new([IO.Path]::ChangeExtension($Executable, '.com'))
        $start.UseShellExecute = $false
        $start.RedirectStandardError = $true
        $start.StandardErrorEncoding = [Text.Encoding]::UTF8
        foreach ($arg in 'find', 'HKLM\Software\Classes', 'RegeditCancellationTest match:names') { $start.ArgumentList.Add($arg) }
        $process = [Diagnostics.Process]::Start($start)
        try {
            $message = $process.StandardError.ReadToEndAsync()
            $deadline = [DateTime]::UtcNow.AddSeconds(12)
            while ([LaunchConsole]::GetConsoleProcessList($ids, $ids.Length) -ne 3) {
                if ($process.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw 'find did not attach to the test console.' }
                Start-Sleep -Milliseconds 50
            }
            $child = $ids | Where-Object { $_ -notin @($PID, $process.Id) }
            if ($PID -notin $ids -or $process.Id -notin $ids -or (Get-Process -Id $child).Path -ne $Executable) {
                throw 'An unexpected process joined the test console.'
            }
            if (-not [LaunchConsole]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) -or
                -not [LaunchConsole]::GenerateConsoleCtrlEvent(0, 0) -or -not $process.WaitForExit(10000) -or -not $message.Wait(2000)) {
                throw 'Could not cancel find with Ctrl+C.'
            }
            $report = @{ code = $process.ExitCode; message = $message.Result }
        } finally {
            if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
            $process.Dispose()
        }
    } else {
        $report = @{ screen = $screen }
    }

    # Launch again without a parent console to exercise the desktop window.
    if (-not [LaunchConsole]::FreeConsole()) { throw 'Could not detach the test console.' }
    $desktopArguments = if ($Flag -eq 'find') { 'find HKCU\Environment TEMP' } else { $Flag }
    $desktop = [Diagnostics.ProcessStartInfo]::new($Executable, $desktopArguments)
    $desktop.UseShellExecute = $true
    $app = [Diagnostics.Process]::Start($desktop)
    $report.id = $app.Id
    $report | ConvertTo-Json | Set-Content -LiteralPath $result -Encoding utf8
} catch {
    $_ | Out-String | Set-Content -LiteralPath $result -Encoding utf8
    exit 1
}
