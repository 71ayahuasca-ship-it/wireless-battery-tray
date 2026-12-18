@echo off
setlocal
cd /d "%~dp0.."
set FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WM=C:\Windows\System32\WinMetadata
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x86 /main:DeviceBattery.Tests /out:tests\DongleTests.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
  /r:"%FW%\System.Runtime.WindowsRuntime.dll" ^
  /r:"C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" ^
  /r:"C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Devices.winmd" /r:"%WM%\Windows.Storage.winmd" ^
  DeviceBattery.cs Dongles.cs tests\DongleTests.cs
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
start /wait tests\DongleTests.exe
type tests\tests.txt
