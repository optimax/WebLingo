# WebLingo for macOS (Native)

WebLingo is a scripting language. This archive holds native macOS builds of `weblingo` (which runs `.wlg` scripts), `wasp` (which serves WASP `.wasp` sites and pages), `libWebLingo.Engine.dylib`, `libNativeCore.dylib`, and all 21 `std/*.dylib` standard modules, compiled directly to native Mach-O binaries with the self-hosted Native C# compiler (`ncs`) — with no .NET runtime required. **install.sh** installs them for the whole machine.

It comes in two archives, named for the processors they run on:

- **`weblingo-…-osx-arm64-native.tar.gz`** is for Apple silicon (M1 and later).
- **`weblingo-…-osx-x64-native.tar.gz`** is for Intel Macs (and runs on Apple silicon under Rosetta 2).

**About This Mac**, in the Apple menu, says which yours has: a Chip named Apple M…, or a Processor named Intel.

## Allowing it

These binaries carry ad-hoc signatures for Apple silicon and are not notarized by Apple, so macOS stops an archive downloaded through a browser the first time it runs ("Apple could not verify…"). After extracting the archive, lift the quarantine attribute once in Terminal:

```sh
tar -xzf ~/Downloads/weblingo-0.26-osx-arm64-native.tar.gz
xattr -dr com.apple.quarantine weblingo-0.26-osx-arm64-native
```

A download made with `curl` carries no quarantine mark.

## HTTPS and TLS (Optional)

Outgoing HTTPS (`std:http` / `std:mail` / TLS database connections) uses Apple `Security.framework` for Keychain certificate trust together with OpenSSL 3. If your scripts make HTTPS or TLS connections, install OpenSSL 3 with Homebrew (or set `OPENSSL_LIB_DIR` to the folder holding `libssl.3.dylib` and `libcrypto.3.dylib`):

```sh
brew install openssl@3
```

SQLite (`std:db`) uses macOS's built-in `/usr/lib/libsqlite3.dylib` automatically with no extra packages.

## Installing

```sh
cd weblingo-0.26-osx-arm64-native
sudo ./install.sh
```

`install.sh` copies `WebLingo` to `/opt/weblingo`, replacing an existing WebLingo installation there, and links `/usr/local/bin/weblingo` and `/usr/local/bin/wasp` to it. Without `sudo`, install for your own account into a folder on your `PATH`:

```sh
./install.sh --prefix ~/.local/weblingo --bin ~/.local/bin
```

## Running a script

`weblingo --version` prints the installed version, `weblingo script.wlg` runs a script, and `weblingo check script.wlg` checks it. An executable script starting with `#!/usr/bin/env weblingo` runs directly by name.

## Serving a site

`wasp serve --root ~/mysite --port 8080` serves a site with WebLingo's built-in native HTTP server, and `wasp fastcgi` serves behind nginx or Apache httpd. IIS and `windows:com` are Windows-only.

## Removing it

```sh
sudo /opt/weblingo/uninstall.sh
```

For a user-only installation, run `~/.local/weblingo/uninstall.sh`.
