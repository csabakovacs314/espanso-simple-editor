Espanso Simple Editor, package with the .NET runtime installer
================================================================

Double-click Start.bat.

The first time, Start.bat checks whether the Microsoft .NET 10 Desktop Runtime is installed. If it is not, it explains
what happens and runs Microsoft's official installer, which is in this folder (windowsdesktop-runtime-win-x64.exe).
Windows asks for permission to make changes: answer Yes. When the installer is done, the editor starts.

After that you can start EspansoSimpleEditor.exe directly, or keep using Start.bat.

Files:
  Start.bat                               checks for the runtime, installs it if needed, starts the editor
  EspansoSimpleEditor.exe                 the editor
  windowsdesktop-runtime-win-x64.exe      Microsoft .NET 10 Desktop Runtime installer (from https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe)

Windows SmartScreen may warn that the editor is from an unknown publisher, because it is not code-signed.
Click "More info", then "Run anyway".

Settings, logs and the backups made before every save are in %LOCALAPPDATA%\EspansoSimpleEditor.
