@echo off
setlocal
if not exist "%~dp0ProjectBushfire.exe" (
    echo Place this launcher beside ProjectBushfire.exe.
    exit /b 1
)
if not defined BUSHFIRE_CITY_LAUNCH_ROOT set "BUSHFIRE_CITY_LAUNCH_ROOT=%LOCALAPPDATA%\ProjectBushfire\CityFire1"
set "CITY_SAVE=%BUSHFIRE_CITY_LAUNCH_ROOT%\aircraft-power"
if not exist "%CITY_SAVE%" mkdir "%CITY_SAVE%"
start "" "%~dp0ProjectBushfire.exe" -m3launch aircraft-power-all -m1savedir "%CITY_SAVE%" -logFile "%CITY_SAVE%\Player.log" -m3launchcheck "%BUSHFIRE_M3_LAUNCH_CHECK%"
