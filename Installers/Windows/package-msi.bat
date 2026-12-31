@rem Builds WiX 5.0.2 native MSI installers for WebLingo + WASP (win-x64 and win-x86) into Installers\, run from
@rem any folder or by a double-click. Pass -Targets <all|win-x64|win-x86>, -Destination <folder>, -SkipBuild, or -RebuildCore.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package-msi.ps1" %*
