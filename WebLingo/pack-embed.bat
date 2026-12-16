@rem Packs WebLingo.Embed as a managed AnyCPU net10.0 NuGet package into WebLingo\packages and copies it to sibling
@rem clients' LocalPackages folders (..\HtmlTools when present), run from any folder or by a double-click.
@rem Arguments go on to pack-embed.ps1 (-CopyOnly, -NoCopy, -Clients <paths>, -OutputDir <folder>, -BuildStamp <stamp>).
@powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0pack-embed.ps1" %*
