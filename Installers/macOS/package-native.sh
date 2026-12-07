#!/usr/bin/env bash
# Packages native macOS WebLingo + WASP (compiled with self-hosted ncs, zero .NET runtime) into:
#   weblingo-<version>-osx-<arch>-native.tar.gz
# with install.sh, uninstall.sh, readme.md, LICENSE, and THIRD_PARTY_NOTICES.md, and verifies the
# extracted archive outside the repository (codesign, --version, std:console/crypto/db/fs/process/http,
# wasp run, wasp serve live HTTP, and non-root install.sh / uninstall.sh).
# Usage:
#   Installers/macOS/package-native.sh [--architecture arm64|x64] [--destination <folder>]
#       [--ncs <path>] [--skip-build] [--rebuild-core] [--skip-verify] [--publish-dir <folder>]
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repository=$(cd "$here/../.." && pwd)
solution="$repository/WebLingo"
destination="$repository/Installers"

host_arch=$(uname -m)
if [ "$host_arch" = "arm64" ]; then
  architectures=(arm64)
else
  architectures=(x64)
fi

ncs_path=""
skip_build=0
rebuild_core=0
skip_verify=0
custom_pub_dir=""

while [ $# -gt 0 ]; do
  case "$1" in
    --architecture)
      case "$2" in
        arm64|x64) architectures=("$2") ;;
        all) architectures=(arm64 x64) ;;
        *) echo "package-native.sh: invalid --architecture '$2' (expected arm64, x64, or all)" >&2; exit 2 ;;
      esac
      shift 2 ;;
    --destination)
      destination="$2"; shift 2 ;;
    --ncs)
      ncs_path="$2"; shift 2 ;;
    --skip-build)
      skip_build=1; shift ;;
    --rebuild-core)
      rebuild_core=1; shift ;;
    --skip-verify)
      skip_verify=1; shift ;;
    --publish-dir)
      custom_pub_dir="$2"; shift 2 ;;
    *)
      echo "package-native.sh: unknown option '$1'" >&2; exit 2 ;;
  esac
done

[ "$(uname -s)" = Darwin ] || { echo "package-native.sh: run on macOS." >&2; exit 1; }
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$solution/Directory.Build.props" | head -n 1)
[ -n "$version" ] || { echo "package-native.sh: no <Version> in Directory.Build.props." >&2; exit 1; }

mkdir -p "$destination"
destination=$(cd "$destination" && pwd)
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT

required_files=(
  "weblingo"
  "wasp"
  "libNativeCore.dylib"
  "libWebLingo.Engine.dylib"
  "std/compression.dylib"
  "std/console.dylib"
  "std/crypto.dylib"
  "std/csv.dylib"
  "std/db.dylib"
  "std/env.dylib"
  "std/fs.dylib"
  "std/http.dylib"
  "std/log.dylib"
  "std/mail.dylib"
  "std/math.dylib"
  "std/net.dylib"
  "std/path.dylib"
  "std/process.dylib"
  "std/random.dylib"
  "std/shared.dylib"
  "std/system.dylib"
  "std/tasks.dylib"
  "std/test-support.dylib"
  "std/url.dylib"
  "std/workers.dylib"
)

verify_archive() {
  local archive=$1 arch=$2
  local work="$staging/verify-$arch"
  mkdir -p "$work/extract" "$work/run"
  tar -xzf "$archive" -C "$work/extract"
  local folder="$work/extract/weblingo-$version-osx-$arch-native"

  local run_prefix=()
  if [ "$arch" = "x64" ] && [ "$(uname -m)" = "arm64" ]; then
    run_prefix=(arch -x86_64)
  fi

  if [ "$arch" = "arm64" ]; then
    codesign --verify "$folder/WebLingo/weblingo"
    codesign --verify "$folder/WebLingo/wasp"
  fi

  # Install into a non-root prefix and verify the installed commands
  "$folder/install.sh" --prefix "$work/installed" --bin "$work/bin"
  local wl="$work/bin/weblingo"
  local wsp="$work/bin/wasp"

  local v_wl v_wsp
  v_wl=$(${run_prefix[@]+"${run_prefix[@]}"} "$wl" --version | head -n 1)
  [[ "$v_wl" == "WebLingo $version"* ]] || { echo "FAIL: weblingo --version -> '$v_wl'" >&2; exit 1; }
  v_wsp=$(${run_prefix[@]+"${run_prefix[@]}"} "$wsp" --version | head -n 1)
  [[ "$v_wsp" == "WASP $version"* ]] || { echo "FAIL: wasp --version -> '$v_wsp'" >&2; exit 1; }

  # Smoke 1: std:console + std:crypto + std:db (SQLite :memory:) + std:math + std:datetime + std:fs + std:process
  cat > "$work/run/smoke.wlg" <<'EOF'
import { writeLn } from "std:console";
import crypto from "std:crypto";
import { Database } from "std:db";
import math from "std:math";
import fs from "std:fs";
import process from "std:process";
import { DateTime } from "std:datetime";

var digest = crypto.sha256("abc").toHex();
await fs.writeText("fs_ok.txt", "hello-mac");
var readBack = await fs.readText("fs_ok.txt");
var proc = await process.run("/bin/echo", ["proc-ok"]);
var dt = DateTime.utc(2026, 11, 24).toZone("Europe/Warsaw");
using (var db = await Database.open("sqlite::memory:")) {
  await db.execute("CREATE TABLE t (v TEXT)");
  await db.execute("INSERT INTO t (v) VALUES (@v)", { v: "ok" });
  var rows = await db.query("SELECT v FROM t");
  writeLn($"db={rows[0]["v"]} sha={digest.slice(0, 8)} sqrt={math.sqrt(16.0)} fs={readBack} proc={proc["stdout"].trim()} dt={dt:yyyy-MM-dd HH:mm}");
}
EOF
  local out_smoke
  out_smoke=$(cd "$work/run" && ${run_prefix[@]+"${run_prefix[@]}"} "$wl" run "$work/run/smoke.wlg")
  [ "$out_smoke" = "db=ok sha=ba7816bf sqrt=4.0 fs=hello-mac proc=proc-ok dt=2026-11-24 01:00" ] || {
    echo "FAIL: smoke.wlg output='$out_smoke'" >&2
    exit 1
  }

  # Smoke 2: wasp run (.wasp template)
  cat > "$work/run/hello.wasp" <<'EOF'
<% param who = "world"; %><p>Hello, <%= who %>: <%= 6 * 7 %>!</p>
EOF
  local out_wasp
  out_wasp=$(${run_prefix[@]+"${run_prefix[@]}"} "$wsp" run "$work/run/hello.wasp" who=MacNative)
  [ "$out_wasp" = "<p>Hello, MacNative: 42!</p>" ] || {
    echo "FAIL: wasp run output='$out_wasp'" >&2
    exit 1
  }

  # Smoke 3: wasp serve live HTTP + native std:http client fetching from it
  mkdir -p "$work/site"
  cat > "$work/site/index.wasp" <<'EOF'
<% var x = 21 * 2; %><h1>WASP-Native-<%= x %></h1>
EOF
  local port
  port=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); p=s.getsockname()[1]; s.close(); print(p)')
  ${run_prefix[@]+"${run_prefix[@]}"} "$wsp" serve --root "$work/site" --port "$port" >"$work/wasp.out" 2>"$work/wasp.err" &
  local srv_pid=$!
  trap 'kill "$srv_pid" 2>/dev/null || true; rm -rf "$staging"' EXIT
  for _ in $(seq 1 50); do
    if curl -fsS "http://127.0.0.1:$port/" >/dev/null 2>&1; then break; fi
    sleep 0.1
  done
  cat > "$work/run/http_test.wlg" <<EOF
import { writeLn } from "std:console";
import http from "std:http";
var resp = await http.get("http://127.0.0.1:$port/");
writeLn($"status={resp["status"]} body={resp["body"].trim()}");
EOF
  local out_http
  out_http=$(${run_prefix[@]+"${run_prefix[@]}"} "$wl" run "$work/run/http_test.wlg")
  kill "$srv_pid" 2>/dev/null || true
  wait "$srv_pid" 2>/dev/null || true
  trap 'rm -rf "$staging"' EXIT
  [ "$out_http" = "status=200 body=<h1>WASP-Native-42</h1>" ] || {
    echo "FAIL: wasp serve + std:http output='$out_http'" >&2
    cat "$work/wasp.err" >&2 || true
    exit 1
  }

  # Verify clean uninstall
  "$work/installed/uninstall.sh"
  [ ! -e "$work/installed" ] && [ ! -L "$work/bin/weblingo" ] && [ ! -L "$work/bin/wasp" ] || {
    echo "FAIL: uninstall.sh left files behind" >&2
    exit 1
  }
  echo "    verified ($arch): codesign, install/uninstall, weblingo (--version, console+crypto+sqlite+math+datetime+fs+process+http), wasp (--version, run, serve)"
}

for arch in "${architectures[@]}"; do
  platform="macos-$arch"
  if [ -n "$custom_pub_dir" ]; then
    pub_dir="$custom_pub_dir"
  else
    pub_dir="$solution/publish/native-$platform"
  fi

  if [ "$skip_build" -eq 0 ]; then
    build_args=("--platform" "$platform")
    [ -n "$ncs_path" ] && build_args+=("--ncs" "$ncs_path")
    [ "$rebuild_core" -eq 1 ] && build_args+=("--rebuild-core")
    "$solution/build-native.sh" "${build_args[@]}"
  fi

  for rel in "${required_files[@]}"; do
    [ -f "$pub_dir/$rel" ] || { echo "package-native.sh: missing required file '$pub_dir/$rel'" >&2; exit 1; }
  done

  name="weblingo-$version-osx-$arch-native"
  root="$staging/$name"
  mkdir -p "$root/WebLingo/std"
  for rel in "${required_files[@]}"; do
    cp -f "$pub_dir/$rel" "$root/WebLingo/$rel"
  done
  tr -d '\r' < "$repository/Installers/Linux/install.sh" > "$root/install.sh"
  tr -d '\r' < "$repository/Installers/Linux/uninstall.sh" > "$root/WebLingo/uninstall.sh"
  cp "$here/readme-native.md" "$root/readme.md"
  cp "$repository/LICENSE" "$root/WebLingo/LICENSE"
  cp "$repository/THIRD_PARTY_NOTICES.md" "$root/WebLingo/THIRD_PARTY_NOTICES.md"

  chmod -R u=rwX,go=rX "$root/WebLingo"
  chmod 755 "$root/WebLingo/weblingo" "$root/WebLingo/wasp" "$root/install.sh" "$root/WebLingo/uninstall.sh"
  chmod 644 "$root/readme.md" "$root/WebLingo/LICENSE" "$root/WebLingo/THIRD_PARTY_NOTICES.md"

  archive="$destination/$name.tar.gz"
  COPYFILE_DISABLE=1 tar --uid 0 --gid 0 --uname root --gname wheel -czf "$archive" -C "$staging" "$name"
  echo "Made $archive, $(du -h "$archive" | cut -f1)"

  if [ "$skip_verify" -eq 0 ]; then
    verify_archive "$archive" "$arch"
  fi
done
