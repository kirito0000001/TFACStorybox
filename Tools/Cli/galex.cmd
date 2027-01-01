@echo off
setlocal
set "GALEX_EXE=%~dp0bin\galex.exe"
if not exist "%GALEX_EXE%" (
  echo galex is not built yet.
  echo Build it from the toolbox root:
  echo   dotnet build "%~dp0..\..\Cli\GalExcleTools.Cli.csproj" -c Release
  exit /b 2
)
"%GALEX_EXE%" %*
exit /b %ERRORLEVEL%
