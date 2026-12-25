@echo off
rem Builds the debug app, starts the Android emulator if needed, installs and opens the app.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\emulator.ps1" -Build
pause
