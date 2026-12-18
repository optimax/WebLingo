@rem Makes the native WebLingo + WASP and MaxLingo packages into the repository's Installers folder, run from any
@rem folder or by a double-click: package-native.ps1, beside this file, says what they are. Pass -Targets <list>
@rem (all, windows, linux, macos, win-x64, win-x86, win-arm64, linux-x64, linux-arm64, macos-arm64, macos-x64;
@rem default: all), -Destination <folder>, -SkipBuild, -SkipMaxLingo, or -RebuildCore.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0package-native.ps1" %*
