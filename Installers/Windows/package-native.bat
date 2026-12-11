@rem Makes the native WebLingo + WASP packages into the repository's Installers folder, run from any folder or by a
@rem double-click: package-native.ps1, beside this file, says what they are. Pass -Targets <list> (all, win-x64,
@rem macos, macos-arm64, macos-x64; default: all), -Destination <folder>, -SkipBuild, or -RebuildCore.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package-native.ps1" %*
