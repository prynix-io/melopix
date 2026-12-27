@echo off
rem Opens MeloPix. Builds the .exe first if it is not there yet.
setlocal
cd /d "%~dp0"
set "APP=%~dp0dist\MeloPix.exe"
if exist "%APP%" goto open

where dotnet >nul 2>nul
if errorlevel 1 (
  echo dist\MeloPix.exe was not found, and the .NET 10 SDK needed to build it is not installed.
  pause
  exit /b 1
)
echo Building MeloPix.exe. This is needed only once...
dotnet publish src\MeloPix -p:PublishProfile=SingleFile --nologo -v q
if not exist "%APP%" (
  echo The build failed. See the messages above.
  pause
  exit /b 1
)

:open
start "" "%APP%"
