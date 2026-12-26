#!/usr/bin/env bash
# Makes WebLingo's archives for macOS, for Apple silicon, arm64, and for Intel's processors, x64, each self-contained, with
# .NET's runtime, so that a Mac needs nothing of .NET's installed (Documents/macos-support.md, part 2):
#   weblingo-<version>-osx-<architecture>.tar.gz, a folder holding install.sh, Linux's own, which installs WebLingo in
#   /opt/weblingo and links /usr/local/bin/weblingo and /usr/local/bin/wasp to it, run as sudo ./install.sh, its folder
#   WebLingo, what it installs, with uninstall.sh, Linux's too, and readme.md, a human's steps, this folder's.
# What each installs is wasp's publish, which holds weblingo's too, as Linux's is, without what only Windows runs,
# weblingow and windows:com. Unsigned for the beta, but for the ad hoc signature .NET's SDK gives the programs it publishes
# on a Mac, which Apple silicon needs to run them at all; a download is quarantined, which its readme says how to lift
# (the owner's answer, 30 November 2026, A2 (a) of "macOS Support").
# Run it on macOS, with the .NET 10 SDK, from any folder:
#   Installers/macOS/package.sh [--architecture x64|arm64] [--destination <folder>] [--build-stamp <number>]
# --architecture makes one architecture's alone; the archives go to the repository's Installers folder by default, which
# git ignores them in; --build-stamp gives every publish of the run one build number (Directory.Build.props), this run's
# start by default, as Directory.Build.props makes it, so that a run's packages name one build.
set -euo pipefail
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repository=$(cd "$here/../.." && pwd)
solution=$repository/WebLingo
destination=$repository/Installers
architectures=(x64 arm64)
read -r year month day minute <<< "$(date -u '+%Y %m %d %H%M')"
stamp=$((10#$year)).$((10#$month)).$((10#$day)).$((10#$minute))
usage() {
  echo "usage: package.sh [--architecture x64|arm64] [--destination <folder>] [--build-stamp <number>]" >&2
  exit 2
}
while [ $# -gt 0 ]; do
  case $1 in
    --architecture)
      [ $# -ge 2 ] || usage
      case $2 in x64|arm64) architectures=("$2") ;; *) usage ;; esac
      shift 2 ;;
    --destination)
      [ $# -ge 2 ] || usage
      destination=$2
      shift 2 ;;
    --build-stamp)
      [ $# -ge 2 ] || usage
      if [[ ! $2 =~ ^[0-9]{1,5}(\.[0-9]{1,5}){3}$ ]]; then
        echo "package.sh: --build-stamp $2 is not four numbers." >&2
        exit 2
      fi
      stamp=$2
      shift 2 ;;
    *) usage ;;
  esac
done
echo "Build number $stamp"
[ "$(uname -s)" = Darwin ] || { echo "package.sh: run it on macOS, whose SDK signs the programs it publishes." >&2; exit 1; }
command -v dotnet > /dev/null || { echo "package.sh: the .NET 10 SDK's dotnet is not on the PATH." >&2; exit 1; }
# The solution's one version, which every assembly carries (Directory.Build.props).
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$solution/Directory.Build.props" | head -n 1)
[ -n "$version" ] || { echo "package.sh: no <Version> in Directory.Build.props." >&2; exit 1; }
mkdir -p "$destination"
destination=$(cd "$destination" && pwd)
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT

# wasp's publish for an architecture, keeping only what runs (Runtime.pubxml), and only what runs on macOS: weblingow's
# program left out, its assembly kept, since wasp's dependencies name it, and windows:com. Its files readable by every
# account, its programs run by every account. With the run's build number.
publish() {
  local architecture=$1 folder=$2
  dotnet publish "$solution/src/WebLingo.Wasp.Cli/WebLingo.Wasp.Cli.csproj" -c Release -r "osx-$architecture" \
    --self-contained true -o "$folder" "-p:PublishProfileFullPath=$solution/Runtime.pubxml" "-p:BuildStamp=$stamp"
  rm -f "$folder/weblingow"
  rm -rf "$folder/windows"
  chmod -R u=rwX,go=rX "$folder"
  chmod 755 "$folder/weblingo" "$folder/wasp"
  [ ! -e "$folder/createdump" ] || chmod 755 "$folder/createdump"
}

for architecture in "${architectures[@]}"; do
  published=$staging/published-$architecture
  publish "$architecture" "$published"

  # The archive: install.sh and readme.md beside the folder WebLingo, which holds uninstall.sh too.
  name=weblingo-$version-osx-$architecture
  root=$staging/$name
  mkdir -p "$root"
  cp -R "$published" "$root/WebLingo"
  cp "$repository/Installers/Linux/install.sh" "$root/install.sh"
  cp "$repository/Installers/Linux/uninstall.sh" "$root/WebLingo/uninstall.sh"
  cp "$here/readme.md" "$root/readme.md"
  # The MIT License, which every copy of WebLingo carries, and the notices of the packages it ships.
  cp "$repository/LICENSE" "$root/WebLingo/LICENSE"
  cp "$repository/THIRD_PARTY_NOTICES.md" "$root/WebLingo/THIRD_PARTY_NOTICES.md"
  chmod 755 "$root/install.sh" "$root/WebLingo/uninstall.sh"
  chmod 644 "$root/readme.md" "$root/WebLingo/LICENSE" "$root/WebLingo/THIRD_PARTY_NOTICES.md"
  # macOS's tar, its files root's, without the ._ files it would otherwise add for their extended attributes.
  COPYFILE_DISABLE=1 tar --uid 0 --gid 0 --uname root --gname wheel -czf "$destination/$name.tar.gz" -C "$staging" "$name"
  echo "Made $destination/$name.tar.gz, $(du -h "$destination/$name.tar.gz" | cut -f1)"
done
