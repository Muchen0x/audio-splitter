@echo off
rem Launch from source: incremental Release build, then run the freshly built exe
rem under bin\Release\net48. The root folder deliberately keeps no exe/ini copy -
rem a copy there is what gets double-clicked long after the source has moved on.
rem
rem No arguments  -> start the GUI and return immediately.
rem With args     -> CLI mode (--selftest / --list / --volprobe ...), attached, exit code passed through.
setlocal
cd /d "%~dp0"

rem Resolve the Chinese-named exe by wildcard so this .cmd stays pure ASCII.
rem Exclude the layout probe and any leftover binary from before the rename.
set "EXE="
set "EXENAME="
for %%F in ("bin\Release\net48\*.exe") do (
    if /i not "%%~nxF"=="uidump.exe" if /i not "%%~nxF"=="SplitterGUI.exe" (
        set "EXE=%%~F"
        set "EXENAME=%%~nxF"
    )
)

set "DOTNET=dotnet"
if exist "%~dp0.dotnet\dotnet.exe" set "DOTNET=%~dp0.dotnet\dotnet.exe"

echo [launch] building from source (%DOTNET%)...
"%DOTNET%" build StereoSplitter.csproj -c Release --nologo -v q
if not errorlevel 1 goto :resolve_after_build

rem Build failed. A running instance may be holding the output file open, but that is
rem only a guess: the binary on disk is whatever the last successful build produced,
rem so starting it would run stale code and hide the failure. Never launch on a failed
rem build - report, hint, and return a non-zero exit code.
echo   ERROR: build failed - nothing launched.
if defined EXENAME (
    rem Absolute System32 paths: a same-named tool earlier in PATH must not hijack this check.
    "%SystemRoot%\System32\tasklist.exe" 2>nul | "%SystemRoot%\System32\find.exe" /i "%EXENAME%" >nul
    if not errorlevel 1 (
        echo   NOTE: %EXENAME% is still running and may be holding the build output open.
        echo         Close that instance and run this script again.
    )
)
rem Interactive runs keep the window open; CLI runs (args present) must not block.
if "%~1"=="" pause
exit /b 1

:resolve_after_build
set "EXE="
for %%F in ("bin\Release\net48\*.exe") do (
    if /i not "%%~nxF"=="uidump.exe" if /i not "%%~nxF"=="SplitterGUI.exe" set "EXE=%%~F"
)

:launch
if not exist "%EXE%" (
    echo   ERROR: %EXE% not found.
    if "%~1"=="" pause
    exit /b 1
)

if not "%~1"=="" (
    "%EXE%" %*
    exit /b %errorlevel%
)

start "" "%EXE%"
exit /b 0
