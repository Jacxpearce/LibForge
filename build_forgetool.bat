@echo off
rem Builds ForgeTool and ForgeToolGUI (Release) with build.ps1, the log in build.log.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
echo.
echo Done. See build.log.
pause
