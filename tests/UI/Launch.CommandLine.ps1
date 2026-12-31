param(
    [Parameter(Mandatory)][string] $Executable,
    [Parameter(Mandatory)][string] $TestDataDirectory,
    [Parameter(Mandatory)][ValidateSet('--version', '--help')][string] $Flag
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
    $start = [Diagnostics.ProcessStartInfo]::new($env:ComSpec, ('/d /s /c ""' + $Executable + '" ' + $Flag + '"'))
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
        $cmd.StandardInput.WriteLine("regedit2 $Flag")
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

    # Launch again without a parent console to exercise the desktop window.
    if (-not [LaunchConsole]::FreeConsole()) { throw 'Could not detach the test console.' }
    $desktop = [Diagnostics.ProcessStartInfo]::new($Executable, $Flag)
    $desktop.UseShellExecute = $true
    $app = [Diagnostics.Process]::Start($desktop)
    @{ screen = $screen; id = $app.Id } | ConvertTo-Json | Set-Content -LiteralPath $result -Encoding utf8
} catch {
    $_ | Out-String | Set-Content -LiteralPath $result -Encoding utf8
    exit 1
}
