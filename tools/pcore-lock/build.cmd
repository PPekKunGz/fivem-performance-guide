@echo off
rem Builds dist\PCoreLock.exe with the C# compiler that ships with Windows (no SDK, no installs).
rem The built-in compiler is C# 5, so PCoreLock.cs avoids newer syntax on purpose.
rem Optional: build.cmd <path\to\out.exe>  builds somewhere else (handy while dist\PCoreLock.exe is running).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe not found at %CSC%
  exit /b 1
)
set "WPF=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF"
set "OUT=dist\PCoreLock.exe"
if not "%~1"=="" set "OUT=%~1"
if not exist dist mkdir dist
set RES=
if exist fonts (for %%F in (fonts\*.ttf) do call set "RES=%%RES%% /resource:%%F,PCoreLock.fonts.%%~nxF")
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:"%OUT%" ^
  /win32icon:app.ico /win32manifest:app.manifest %RES% ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ^
  /r:"%WPF%\PresentationFramework.dll" /r:"%WPF%\PresentationCore.dll" /r:"%WPF%\WindowsBase.dll" /r:"%WPF%\WindowsFormsIntegration.dll" /r:System.Xaml.dll /r:Microsoft.VisualBasic.dll ^
  /resource:ui\Theme.xaml,PCoreLock.ui.Theme.xaml ^
  PCoreLock.cs Shell.cs
if errorlevel 1 (
  echo Build failed.
  exit /b 1
)
echo Built %OUT%
