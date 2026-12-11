@echo off
rem Builds dist\PCoreLock.exe with the C# compiler that ships with Windows (no SDK, no installs).
rem The built-in compiler is C# 5, so PCoreLock.cs avoids newer syntax on purpose.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe not found at %CSC%
  exit /b 1
)
if not exist dist mkdir dist
set RES=
if exist fonts (for %%F in (fonts\*.ttf) do call set "RES=%%RES%% /resource:%%F,PCoreLock.fonts.%%~nxF")
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:dist\PCoreLock.exe ^
  /win32icon:app.ico /win32manifest:app.manifest ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll ^
  PCoreLock.cs
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Built %CD%\dist\PCoreLock.exe
