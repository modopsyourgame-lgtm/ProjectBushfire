@echo off
setlocal
if not exist "%~dp0ProjectBushfire.exe" (
    echo Place this launcher beside ProjectBushfire.exe.
    exit /b 1
)
if not defined BUSHFIRE_M3_LAUNCH_ROOT set "BUSHFIRE_M3_LAUNCH_ROOT=%LOCALAPPDATA%\ProjectBushfire\M3Followup"
set "M3_SAVE=%BUSHFIRE_M3_LAUNCH_ROOT%\summer2"
if not exist "%M3_SAVE%" mkdir "%M3_SAVE%"
start "" "%~dp0ProjectBushfire.exe" -m3launch summer2 -m1savedir "%M3_SAVE%" -logFile "%M3_SAVE%\Player.log" -m3launchcheck "%BUSHFIRE_M3_LAUNCH_CHECK%"
