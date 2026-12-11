@echo off
setlocal
rem Makes the native WebLingo + WASP packages (Windows x64 zip, plus macOS arm64 and x64 tar.gz) into the
rem repository's Installers folder, run from any folder or by a double-click:
rem package-native.ps1, beside this file, says what they are. Its arguments go on to it, -Destination <folder>,
rem -SkipBuild, -RebuildCore, and -SkipMacOs (Windows only) among them.
set "EXTRA=-IncludeMacOs"
for %%A in (%*) do (
    if /I "%%~A"=="-IncludeMacOs" set "EXTRA="
    if /I "%%~A"=="-SkipMacOs" set "EXTRA="
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package-native.ps1" %EXTRA% %*
exit /b %ERRORLEVEL%
