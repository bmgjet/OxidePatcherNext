@echo off
setlocal EnableExtensions
pushd "%~dp0" >nul

if not "%~1"=="" (set "CONFIG=%~1") else (set "CONFIG=Release")

set "DOTNET=%USERPROFILE%\.dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

if /I "%DOTNET%"=="dotnet" (
  where dotnet >nul 2>&1
  if errorlevel 1 (
    echo [ERROR] .NET SDK was not found.
    echo Install the .NET 11 SDK or update DOTNET in build.bat.
    echo.
    pause
    popd
    exit /b 9009
  )
)

set "PROJECT=%~dp0src\Oxide.Patcher.Next.csproj"
set "PUBLISH=%~dp0publish"
set "LOG=%~dp0build.log"

echo Publishing: %PROJECT%
echo Configuration: %CONFIG%
echo Output: %PUBLISH%\OxidePatcher.exe
echo Log: %LOG%
echo.

if exist "%PUBLISH%\OxidePatcher.exe" del /f /q "%PUBLISH%\OxidePatcher.exe"

"%DOTNET%" publish "%PROJECT%" -c "%CONFIG%" -r win-x64 --self-contained true -o "%PUBLISH%" > "%LOG%" 2>&1
set "EXITCODE=%ERRORLEVEL%"

echo.
type "%LOG%"
echo.
echo Exit code: %EXITCODE%
if not "%EXITCODE%"=="0" (
  echo.
  echo Build/publish failed. Open "%LOG%" for the full output.
) else (
  echo.
  echo Build and publish succeeded.
  for %%F in ("%PUBLISH%\OxidePatcher.exe") do echo Published: %%~fF  %%~zF bytes  %%~tF
)
echo.
pause
popd
exit /b %EXITCODE%
