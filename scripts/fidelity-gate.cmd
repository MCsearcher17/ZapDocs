@echo off
rem ZapDocs - fidelity regression gate (same check as CI). Double-click, or: scripts\fidelity-gate.cmd [--update]
rem Converts every file in tests\fidelity\baseline.json with the built-in engine and compares it with the baseline.
rem --update rewrites the baseline and the expected texts: review the git diff before committing.
chcp 65001 >nul
setlocal EnableExtensions
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
cd /d "%~dp0.."
dotnet build tools\ZapDocs.Fidelity -c Release -v:minimal
if errorlevel 1 (
  echo ERROR: the build failed. See the messages above.
  set "RC=1"
  goto :finish
)
dotnet tools\ZapDocs.Fidelity\bin\Release\net10.0-windows\ZapDocs.Fidelity.dll gate %*
set "RC=%ERRORLEVEL%"
echo.
echo Reports: TestResults\fidelity\ (gate-summary.md)
:finish
echo.
pause
endlocal & exit /b %RC%
