@echo off
cd /d "%~dp0..\.." || exit /b 1
taskkill /IM Prism.exe /F
taskkill /IM Lumos.exe /F
timeout /t 2 /nobreak >nul
call build.cmd || exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /r:System.Management.dll /r:System.Web.Extensions.dll /out:bin\DetectCheck.exe tools\tests\DetectCheck.cs src\Hardware\Hid.cs src\Hardware\Fusion2.cs src\Hardware\NvI2c.cs src\Hardware\GpuFusion.cs src\Hardware\PawnSmbus.cs src\Hardware\RamFury.cs src\Hardware\WinUsb.cs src\Core\*.cs src\Hardware\BuiltInDrivers.cs src\Hardware\LampArray.cs src\Hardware\LampArrayDriver.cs src\App\Log.cs || exit /b 1
bin\DetectCheck.exe
start "" "bin\Lumos.exe"
echo DONE
