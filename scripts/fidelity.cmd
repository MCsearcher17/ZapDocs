@echo off
rem ZapDocs - PDF to Word fidelity measurement. Double-click, or run: scripts\fidelity.cmd [folder]
rem Every *.pdf in the folder is converted with each engine and measured.
rem Default folder: ..\..\ZapDocs-samples (next to the repository, outside git).
rem Reports go to ZapDocs-fidelity\<pdf name>\ inside that folder.
chcp 65001 >nul
setlocal EnableExtensions
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "PROJ=%~dp0..\tools\ZapDocs.Fidelity"
set "EXE=%PROJ%\bin\Release\net10.0-windows\ZapDocs.Fidelity.exe"
set "RC=0"

set "SRC=%~1"
if "%SRC%"=="" set "SRC=%~dp0..\..\ZapDocs-samples"
for %%I in ("%SRC%") do set "SRC=%%~fI"
set "OUT=%SRC%\ZapDocs-fidelity"
set "LOG=%OUT%\fidelity-log.txt"
set "FID_LOG=%LOG%"

if not exist "%SRC%\" goto :nofolder
dir /b /a-d "%SRC%\*.pdf" >nul 2>&1
if errorlevel 1 goto :nopdf

echo Building ZapDocs.Fidelity (Release)...
dotnet build "%PROJ%" -c Release
if errorlevel 1 goto :buildfail

if not exist "%OUT%\" mkdir "%OUT%"
echo ZapDocs fidelity log, started %date% %time%>"%LOG%"
echo Folder: %SRC%
echo.

for %%F in ("%SRC%\*.pdf") do call :measure "%%~fF"

echo.
echo Done. Reports and DOCX files are in: %OUT%
echo Console log: %LOG%
goto :finish

:measure
set "PDFOUT=%OUT%\%~n1"
if not exist "%PDFOUT%\" mkdir "%PDFOUT%"
echo ==== %~nx1
echo ==== %~nx1>>"%LOG%"
"%EXE%" "%~1" --out "%PDFOUT%" 2>&1 | powershell -NoProfile -ExecutionPolicy Bypass -Command "$input | ForEach-Object { Write-Host $_; [IO.File]::AppendAllText($env:FID_LOG, $_ + [Environment]::NewLine, [Text.Encoding]::UTF8) }"
echo.
goto :eof

:nofolder
mkdir "%SRC%"
echo Created the folder: %SRC%
echo Put the PDF files you want to measure in this folder, then run this script again.
goto :finish

:nopdf
echo No PDF files were found in: %SRC%
echo Put the PDF files you want to measure in this folder, then run this script again.
goto :finish

:buildfail
echo ERROR: the build failed. Check that the .NET 10 SDK is installed, then see the messages above.
set "RC=1"
goto :finish

:finish
echo.
pause
endlocal & exit /b %RC%
