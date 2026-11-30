@echo off
rem Installs WASP from this extracted ZIP: runs its iis-install.wlg as administrator, with the weblingo of WebLingo's
rem installation, as readme.md says, in a window of its own, which waits for a key when it finishes.
setlocal EnableExtensions DisableDelayedExpansion
set "installExit=1"
pushd "%~dp0" || goto finish
if not exist "WASP\wasp.exe" goto incomplete
if not exist "iis-install.wlg" goto incomplete
rem WebLingo's installation: in Program Files, for x64 and arm64, or Program Files (x86), for x86, else on the PATH.
set "WaspInstallWebLingo="
for %%f in ("%ProgramW6432%\WebLingo\weblingo.exe" "%ProgramFiles(x86)%\WebLingo\weblingo.exe" "%ProgramFiles%\WebLingo\weblingo.exe") do (
  if not defined WaspInstallWebLingo if exist "%%~f" set "WaspInstallWebLingo=%%~f"
)
if not defined WaspInstallWebLingo for %%f in (weblingo.exe) do set "WaspInstallWebLingo=%%~$PATH:f"
if not defined WaspInstallWebLingo goto noWebLingo
echo Approve the Windows administrator prompt. WASP's installer runs in a window of its own; when it finishes, press a
echo key there to close it.
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$ErrorActionPreference = 'Stop'; try { $p = Start-Process -FilePath $env:WaspInstallWebLingo -WorkingDirectory (Get-Location).ProviderPath -ArgumentList 'run iis-install.wlg' -Verb RunAs -Wait -PassThru; exit $p.ExitCode } catch { Write-Output $_.Exception.Message; exit 1 }"
set "installExit=%errorlevel%"
goto leave
:noWebLingo
echo WebLingo is not installed. Install it first, from WebLingo's ZIP of this version, processor and kind, with its
echo Install WebLingo.bat, then open Install WASP again.
goto leave
:incomplete
echo Right-click the downloaded ZIP, choose Extract All, then open Install WASP in the extracted folder.
:leave
popd
:finish
if "%installExit%"=="0" echo WASP is installed.
if not "%installExit%"=="0" echo WASP's installer did not finish. See the message in its window, or above.
pause
exit /b %installExit%
