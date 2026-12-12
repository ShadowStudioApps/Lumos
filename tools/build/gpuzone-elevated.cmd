@echo off
cd /d "%~dp0..\.." || exit /b 1
taskkill /IM Prism.exe /F
taskkill /IM Lumos.exe /F
timeout /t 2 /nobreak >nul
bin\GpuZoneTest.exe
start "" "bin\Lumos.exe"
echo DONE
