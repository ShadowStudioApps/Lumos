@echo off
rem Builds Lumos with the C# compiler that ships with Windows (.NET Framework 4.8).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
cd /d "%~dp0"
if not exist bin mkdir bin
if /i "%~1"=="icon" goto icon
set "OUT=bin"
set "APP=Lumos.exe"
set "PROFILE=/define:LUMOS_DESKTOP"
if /i "%~1"=="testapp" (
    set "OUT=bin\test"
    set "APP=Lumos.Test.exe"
    set "PROFILE="
)
set "SOURCES=src\App\*.cs src\Ui\*.cs src\Core\*.cs src\Hardware\*.cs src\Effects\*.cs"
if /i "%~1"=="test" goto test
if /i "%~1"=="elevatedcheck" goto elevatedcheck
if /i "%~1"=="lampcheck" goto lampcheck
if not exist "%OUT%\obj" mkdir "%OUT%\obj"
rem Keep the managed assembly name Prism for compatibility.
"%CSC%" /nologo /optimize+ /platform:x64 /target:winexe /win32manifest:app.manifest /win32icon:assets\lumos.ico /resource:assets\branding\shadow-studio-logo.png,Lumos.ShadowStudio.png /resource:devices.json,Lumos.devices.json /resource:modules\SmbusPIIX4.bin,Lumos.SmbusPIIX4.bin /r:System.Management.dll /r:System.Web.Extensions.dll %PROFILE% /out:"%OUT%\obj\Prism.exe" %SOURCES% || exit /b 1
copy /y modules\SmbusPIIX4.bin "%OUT%\SmbusPIIX4.bin" >nul || exit /b 1
copy /y devices.json "%OUT%\devices.json" >nul || exit /b 1
copy /b /y "%OUT%\obj\Prism.exe" "%OUT%\%APP%" >nul || exit /b 1
echo Built %OUT%\%APP%
exit /b 0

:test
if not exist bin\test mkdir bin\test
"%CSC%" /nologo /platform:x64 /target:exe /main:Prism.ProfileCheck /r:System.Management.dll /r:System.Web.Extensions.dll /out:bin\test\ProfileCheck.exe %SOURCES% tools\tests\ProfileCheck.cs tools\tests\CustomEffectCheck.cs tools\tests\PowerOffCheck.cs tools\tests\LampArrayDriverCheck.cs tools\tests\OpenRgbCheck.cs || exit /b 1
bin\test\ProfileCheck.exe fresh || exit /b 1
bin\test\ProfileCheck.exe legacy || exit /b 1
bin\test\ProfileCheck.exe legacy-enabled || exit /b 1
exit /b 0

:elevatedcheck
if not exist bin\test mkdir bin\test
"%CSC%" /nologo /platform:x64 /target:exe /main:Prism.ElevatedCheck /r:System.Management.dll /r:System.Web.Extensions.dll /out:bin\test\ElevatedCheck.exe %SOURCES% tools\tests\ElevatedCheck.cs || exit /b 1
bin\test\ElevatedCheck.exe
exit /b %errorlevel%

:lampcheck
if not exist bin\test mkdir bin\test
"%CSC%" /nologo /langversion:5 /platform:x64 /target:exe /out:bin\test\LampArrayCheck.exe src\Hardware\Hid.cs tools\tests\LampArrayCheck.cs || exit /b 1
echo Built bin\test\LampArrayCheck.exe
exit /b 0

:icon
"%CSC%" /nologo /optimize+ /platform:x64 /target:exe /out:bin\GenerateLumosIcon.exe tools\build\GenerateLumosIcon.cs || exit /b 1
bin\GenerateLumosIcon.exe assets\lumos-icon-source.jpg assets\lumos.ico
exit /b %errorlevel%
