@rem Builds the NativeAOT C-ABI MaxLingo shared libraries (win-x64 and win-x86 maxlingo.dll) and stages C/Delphi
@rem bindings into WebLingo\publish\embed, run from any folder or by a double-click.
@rem Arguments go on to build-embed.ps1 (-Targets <list>, -OutputDir <folder>, -BuildStamp <stamp>).
@powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-embed.ps1" %*
