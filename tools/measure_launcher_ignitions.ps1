[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Launcher,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('default','ignition')][string[]]$Mode = @('default','ignition')
)

$ErrorActionPreference = 'Stop'
$launcherPath = (Resolve-Path -LiteralPath $Launcher).Path
$playerPath = (Resolve-Path -LiteralPath (Join-Path (Split-Path $launcherPath) '../ProjectBushfire.exe')).Path
# Bring only the test player to the front once, before collecting gameplay frames.
if (-not ('BushfireProbeWindow' -as [type])) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class BushfireProbeWindow
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    public static void Focus(IntPtr hwnd)
    {
        if (GetForegroundWindow() == hwnd) return;
        uint source = GetCurrentThreadId();
        uint active = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        uint player = GetWindowThreadProcessId(hwnd, IntPtr.Zero);
        bool attachedActive = active != 0 && active != source && AttachThreadInput(source, active, true);
        bool attachedPlayer = player != 0 && player != source && player != active && AttachThreadInput(source, player, true);
        try {
            ShowWindow(hwnd, IsIconic(hwnd) ? 9 : 5);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally {
            if (attachedPlayer) AttachThreadInput(source, player, false);
            if (attachedActive) AttachThreadInput(source, active, false);
        }
    }
}
"@
}
$oldOutput = [Environment]::GetEnvironmentVariable('BUSHFIRE_LAUNCHER_IGNITIONS', 'Process')
$overBudget = @()
try {
    foreach ($entry in $Mode) {
        $modeOutput = Join-Path ([IO.Path]::GetFullPath($OutputDirectory)) $entry
        if (Test-Path -LiteralPath $modeOutput) { throw "Choose a fresh report directory: $modeOutput" }
        if (Get-Process -Name ProjectBushfire -ErrorAction SilentlyContinue) { throw 'Close the player before measuring.' }
        [void][IO.Directory]::CreateDirectory($modeOutput)
        $env:BUSHFIRE_LAUNCHER_IGNITIONS = $modeOutput
        if ($entry -eq 'ignition') { & $launcherPath ignition } else { & $launcherPath }
        if ($LASTEXITCODE -ne 0) { throw "Launcher failed: $LASTEXITCODE" }

        $deadline = [DateTime]::UtcNow.AddSeconds(25)
        $player = $null
        do {
            $player = Get-Process -Name ProjectBushfire -ErrorAction SilentlyContinue |
                Where-Object { $_.Path -eq $playerPath } | Select-Object -First 1
            if (!$player) { Start-Sleep -Milliseconds 250 }
        } until ($player -or [DateTime]::UtcNow -gt $deadline)
        if (!$player) { throw "Player did not start: $playerPath" }
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            $player.Refresh()
            $hwnd = $player.MainWindowHandle
            if ($hwnd -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 100 }
        } until ($hwnd -ne [IntPtr]::Zero -or [DateTime]::UtcNow -gt $deadline -or $player.HasExited)
        if ($hwnd -eq [IntPtr]::Zero) { throw "Player has no window for foreground capture." }
        [BushfireProbeWindow]::Focus($hwnd)
        Start-Sleep -Milliseconds 250
        if ([BushfireProbeWindow]::GetForegroundWindow() -ne $hwnd) { throw "Failed to foreground player PID $($player.Id)." }
        if (!$player.WaitForExit(360000)) { throw "Player did not complete in six minutes. PID $($player.Id), diagnostics in $modeOutput" }

        $result = Get-Content -Raw -LiteralPath (Join-Path $modeOutput 'result.txt')
        Write-Host "$entry $result"
        $environment = Get-Content -Encoding UTF8 -LiteralPath (Join-Path $modeOutput 'environment.txt')
        foreach ($name in @('Player.log','settings.json')) {
            $file = Join-Path $environment[1] $name
            if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $modeOutput }
        }
        $longFrameDirectory = Join-Path $env:USERPROFILE 'AppData/LocalLow/DefaultCompany/ProjectBushfire/Diagnostics/LongFrames'
        $sessionLog = Get-ChildItem -LiteralPath $longFrameDirectory -Filter "long-frames-*-$($player.Id).log" |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($sessionLog) { Copy-Item -LiteralPath $sessionLog.FullName -Destination (Join-Path $modeOutput 'long-frames.log') }
        if ($result -notmatch '^(PASS|OVER_BUDGET) natural=5/5$') { throw "Invalid capture: $modeOutput" }
        if ($result.StartsWith('OVER_BUDGET')) { $overBudget += $entry }
    }
}
finally {
    [Environment]::SetEnvironmentVariable('BUSHFIRE_LAUNCHER_IGNITIONS', $oldOutput, 'Process')
}
if ($overBudget.Count) { throw "Ignition exceeded 50 ms in $($overBudget -join ', '). See $OutputDirectory." }
