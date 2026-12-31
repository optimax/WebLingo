@rem Builds the native ncs-compiled C-ABI MaxLingo shared libraries (all 7 targets by default) and stages C/Delphi
@rem bindings into WebLingo\publish\embed, run from any folder or by a double-click.
@rem Arguments go on to build-embed.ps1 (-Targets <list>, -OutputDir <folder>, -BuildStamp <stamp>, -NcsPath <path>).
@powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-embed.ps1" %*
