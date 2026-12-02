@echo off
setlocal
cd /d "%~dp0"
title Espanso Simple Editor

rem Starts Espanso Simple Editor. The first time, it installs the Microsoft .NET 10 Desktop Runtime the editor needs.

call :hasruntime
if not errorlevel 1 goto :run

if not exist "%~dp0windowsdesktop-runtime-win-x64.exe" goto :noinstaller

echo.
echo  Espanso Simple Editor needs the Microsoft .NET 10 Desktop Runtime.
echo  It is not installed on this computer yet.
echo.
echo  The official installer from Microsoft is in this folder. After you press a key:
echo    1. Windows asks whether the installer may make changes. Answer Yes.
echo    2. Click Install and wait until it says the installation was successful.
echo    3. Click Close. The editor then starts by itself.
echo.
echo  This is needed only once. Next time, Start.bat opens the editor straight away.
echo.
pause
start "" /wait "%~dp0windowsdesktop-runtime-win-x64.exe"

call :hasruntime
if errorlevel 1 goto :stillmissing

:run
start "" "%~dp0EspansoSimpleEditor.exe"
exit /b 0

:noinstaller
echo.
echo  Espanso Simple Editor needs the Microsoft .NET 10 Desktop Runtime, which is not installed,
echo  and the installer file windowsdesktop-runtime-win-x64.exe is missing from this folder.
echo  Download ".NET Desktop Runtime 10" for Windows x64 from:
echo    https://dotnet.microsoft.com/download/dotnet/10.0
echo  Install it, then run Start.bat again.
echo.
pause
exit /b 1

:stillmissing
echo.
echo  The .NET 10 Desktop Runtime is still not installed, so the editor cannot start yet.
echo  If the installer was cancelled, run Start.bat again. You can also install it from:
echo    https://dotnet.microsoft.com/download/dotnet/10.0
echo.
pause
exit /b 1

rem Sets errorlevel 0 when a Microsoft.WindowsDesktop.App 10.x runtime is installed, else 1.
:hasruntime
set "PF=%ProgramFiles%"
if defined ProgramW6432 set "PF=%ProgramW6432%"
for /d %%D in ("%PF%\dotnet\shared\Microsoft.WindowsDesktop.App\10.*") do (
  if exist "%%~D\PresentationFramework.dll" exit /b 0
)
exit /b 1
