@echo off
rem Tokenpath (LLM Inference Performance Lab): builds the app if anything changed, then opens it.
rem
rem   start-labs                 opens Start here (Setup first while something blocks Lab 1)
rem   start-labs calculator      opens the Calculator
rem   start-labs observe         opens Observe (the Observatory)
rem   start-labs lab5            opens a lab: lab1 ... lab10 (or setup)
rem
rem Double-click it in Explorer, or run it from a terminal in this folder (.\start-labs.cmd in PowerShell).
setlocal
cd /d "%~dp0"

dotnet --list-sdks 2>nul | findstr /b "10." >nul
if errorlevel 1 (
  echo Tokenpath needs the .NET 10 SDK: https://dotnet.microsoft.com/download
  echo.
  pause
  exit /b 1
)

tasklist /fi "imagename eq InferenceLabs.exe" 2>nul | find /i "InferenceLabs.exe" >nul
if not errorlevel 1 (
  echo Tokenpath is already open: use that window, or close it and run start-labs again
  echo so it can rebuild with any changes.
  echo.
  pause
  exit /b 0
)

echo Building Tokenpath (the first build takes about a minute; after that, seconds)...
dotnet build src\InferenceLabs\InferenceLabs.csproj -c Release -v q -nologo
if errorlevel 1 (
  echo.
  echo The build failed: the errors are above.
  pause
  exit /b 1
)

set "PAGE=%~1"
if /i "%PAGE%"=="observatory" set "PAGE=observe"
if defined PAGE (
  start "" "src\InferenceLabs\bin\Release\net10.0\InferenceLabs.exe" --lab %PAGE%
) else (
  start "" "src\InferenceLabs\bin\Release\net10.0\InferenceLabs.exe"
)
