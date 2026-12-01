# WebLingo for macOS

WebLingo is a scripting language. This archive holds `weblingo`, which runs WebLingo's scripts, `.wlg` files, `wasp`,
which serves WASP's sites, WebLingo's web pages, and their standard modules, with .NET's runtime, so that nothing of
.NET's needs installing. **install.sh** installs them for the whole machine.

It comes in two archives, named for the processors they run on:

- **`weblingo-…-osx-arm64.tar.gz`** is for Apple silicon, the M1 and every Mac since it.
- **`weblingo-…-osx-x64.tar.gz`** is for Macs with Intel's processors.

**About This Mac**, in the Apple menu, says which yours has: a Chip named Apple M…, or a Processor named Intel.

## Allowing it

This beta's programs are not signed by Apple's notarization, so that macOS stops what was downloaded through a browser
the first time it runs ("Apple could not verify…"). After extracting the archive, lift the mark macOS put on it, once,
in Terminal:

```sh
tar -xzf ~/Downloads/weblingo-0.26-osx-arm64.tar.gz
xattr -dr com.apple.quarantine weblingo-0.26-osx-arm64
```

A download made with `curl` carries no such mark. Allowing each program instead, in **System Settings**, **Privacy &
Security**, **Open Anyway**, works too, once for each.

## Installing

```sh
cd weblingo-0.26-osx-arm64
sudo ./install.sh
```

`install.sh` copies the folder `WebLingo`, beside it, to `/opt/weblingo`, replacing an installation there, and links
`/usr/local/bin/weblingo` and `/usr/local/bin/wasp` to it. It refuses a folder that holds anything but WebLingo, and a
`weblingo` or a `wasp` already in `/usr/local/bin` that is not its own link. Once it reports what it installed, you can
delete the extracted folder.

Without `sudo`, for your account alone, give it folders of your own, the second one on your `PATH`:

```sh
./install.sh --prefix ~/.local/weblingo --bin ~/.local/bin
```

## Running a script

`weblingo --version` shows the installed version, `weblingo script.wlg` runs a script, and `weblingo check script.wlg`
checks it. A script whose first line is

```text
#!/usr/bin/env weblingo
```

runs by its name once it is executable:

```sh
chmod +x hello.wlg
./hello.wlg
```

## Serving a site

`wasp serve` serves a site from its folder, WebLingo's own HTTP server, `wasp serve --root ~/mysite --port 8080`, and
`wasp fastcgi` behind nginx or Apache httpd, as the WASP User Manual says. IIS and `windows:com` are Windows's alone.

## Removing it

```sh
sudo /opt/weblingo/uninstall.sh
```

removes the links `install.sh` made and the folder it installed; for an installation of your own,
`~/.local/weblingo/uninstall.sh`.
