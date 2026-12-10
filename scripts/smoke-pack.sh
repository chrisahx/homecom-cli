#!/usr/bin/env bash
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT
version=0.1.0-smoke
case "$(uname -s)" in
  Linux) os=linux ;;
  Darwin) os=osx ;;
  *) echo 'Use release.py smoke for Windows.' >&2; exit 1 ;;
esac
case "$(uname -m)" in
  x86_64|amd64) arch=x64 ;;
  arm64|aarch64) arch=arm64 ;;
  *) echo 'Unsupported architecture.' >&2; exit 1 ;;
esac
rid="$os-$arch"
dotnet publish "$root/src/HomeCom.Cli" -c Release -r "$rid" -p:PublishProfile=Standalone -warnaserror:NETSDK1198 -p:Version="$version" -o "$temp/publish"
python3 "$root/scripts/release.py" package-cli --tag "v$version" --rid "$rid" --publish "$temp/publish" --output "$temp/release"
python3 "$root/scripts/release.py" checksums "$temp/release"
mkdir "$temp/extracted"
tar -xzf "$temp/release/homecom-v$version-$rid.tar.gz" -C "$temp/extracted"
python3 "$root/scripts/release.py" smoke "$temp/extracted/homecom" --version "$version"
HOMECOM_TEST_RELEASE_DIR="$temp/release" HOMECOM_TEST_RELEASE_TAG="v$version" \
  python3 -B -m unittest discover -s "$root/tests" -p test_install_script.py -v
bash "$root/scripts/smoke-core.sh"
