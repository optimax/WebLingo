# WebLingo for Linux (Native)

WebLingo is a scripting language. This archive holds native Linux builds of `weblingo` (which runs `.wlg` scripts), `wasp` (which serves WASP `.wasp` sites and pages), `libWebLingo.Engine.so`, `libNativeCore.so`, and all 21 `std/*.so` standard modules, compiled directly to native ELF binaries with the Native C# compiler (`ncs`) — with no .NET runtime required. **install.sh** installs them for the whole machine.

It comes in two archives, named for the processors they run on:

- **`weblingo-…-linux-x64-native.tar.gz`** is for 64-bit Intel and AMD processors (`x86_64`).
- **`weblingo-…-linux-arm64-native.tar.gz`** is for 64-bit ARM processors (`aarch64`).

They need a glibc-based Linux distribution (Debian, Ubuntu, Fedora, and similar). Outgoing HTTPS (`std:http` / `std:mail` / TLS database connections) uses system OpenSSL 3 (`libssl.so.3` / `libcrypto.so.3`), and SQLite (`std:db`) loads system `libsqlite3.so.0` when used.

## Installing

```sh
tar -xzf weblingo-0.26-linux-x64-native.tar.gz
cd weblingo-0.26-linux-x64-native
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
