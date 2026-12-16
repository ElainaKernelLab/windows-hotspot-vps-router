@echo off
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found. Install .NET Framework 4.x developer tools.
  exit /b 1
)

if not exist "app.ico" (
  echo Generating app.ico ...
  powershell -NoProfile -ExecutionPolicy Bypass -File "make-icon.ps1"
  if not exist "app.ico" (
    echo [ERROR] Icon generation failed.
    exit /b 1
  )
)

set DIST=..\..\dist
if not exist "%DIST%" mkdir "%DIST%"

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /win32manifest:app.manifest ^
  /win32icon:app.ico ^
  /out:"%DIST%\VPS-Hotspot-V2.exe" ^
  VpsHotspotV2.cs ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll

if errorlevel 1 (
  echo [ERROR] Build failed.
  exit /b 1
)

copy /y "app.config" "%DIST%\VPS-Hotspot-V2.exe.config" >nul

if not exist "%DIST%\engine" mkdir "%DIST%\engine"
copy /y "..\engine\vps-hotspot-engine.ps1" "%DIST%\engine\" >nul
copy /y "..\..\config.example.json" "%DIST%\" >nul
copy /y "README.txt" "%DIST%\" >nul

echo Build OK: %DIST%\VPS-Hotspot-V2.exe
