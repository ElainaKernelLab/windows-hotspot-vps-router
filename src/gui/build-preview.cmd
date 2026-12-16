@echo off
rem Dev-only UI preview build: asInvoker (no UAC) + separate entry point,
rem used for layout screenshot verification. Release build = build.cmd.
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found.
  exit /b 1
)

set OUT=preview\bin
if not exist "%OUT%" mkdir "%OUT%"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /main:VpsHotspotV3.PreviewHarness ^
  /win32manifest:preview\preview.manifest ^
  /win32icon:app.ico ^
  /out:"%OUT%\VPS-Hotspot-V3-Preview.exe" ^
  VpsHotspotV3.cs preview\PreviewHarness.cs ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll

if errorlevel 1 (
  echo [ERROR] Preview build failed.
  exit /b 1
)

copy /y "app.config" "%OUT%\VPS-Hotspot-V3-Preview.exe.config" >nul
if not exist "%OUT%\engine" mkdir "%OUT%\engine"
copy /y "..\engine\vps-hotspot-engine.ps1" "%OUT%\engine\" >nul

echo Preview OK: %OUT%\VPS-Hotspot-V3-Preview.exe