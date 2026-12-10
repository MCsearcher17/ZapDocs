@echo off
rem ZapDocs - testleri çift tıklayarak çalıştırır / double-click to build and test.
rem Pencere sonunda açık kalır; sonuç TestResults\test-output.txt dosyasına da yazılır.
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-and-test.ps1"
echo.
echo Bitti / Done. Kapatmak icin bir tusa basin / Press any key to close.
pause >nul
