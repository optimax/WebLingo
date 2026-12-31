@echo off
rem Copies WebLingo's, WASP's and MaxLingo's packages to %OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo, verifies their
rem SHA-256 checksums, and writes SHA256SUMS there. Stops if OPTIMAX_PUBLISH_DRIVE is not set.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish.ps1" %*
exit /b %errorlevel%
