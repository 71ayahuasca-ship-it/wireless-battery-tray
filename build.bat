@echo off
setlocal
cd /d "%~dp0"
rem optional: build.bat dist  -> builds into dist\ for sharing
set OUT=
if /i "%1"=="dist" set OUT=dist\
if defined OUT if not exist dist mkdir dist
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WM=C:\Windows\System32\WinMetadata
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x86 /win32icon:app.ico /out:%OUT%DeviceBattery.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
  /r:"%FW%\System.Runtime.WindowsRuntime.dll" ^
  /r:"C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" ^
  /r:"C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Devices.winmd" /r:"%WM%\Windows.Storage.winmd" ^
  DeviceBattery.cs Dongles.cs
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
copy /y DeviceBattery.exe.config.src %OUT%DeviceBattery.exe.config >nul
echo Built DeviceBattery.exe



