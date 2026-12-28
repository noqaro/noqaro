#!/usr/bin/env bash
set -euo pipefail

TAG_VERSION="${1:?Usage: pack-desktop.sh <version>}"
TAG_PREFIX="${TAG_VERSION%%-*}"
PROPS_VERSION="$(sed -n 's:.*<NoqaroVersion>\(.*\)</NoqaroVersion>.*:\1:p' build/Versions.props | tr -d '[:space:]')"

if [ -z "$PROPS_VERSION" ] || [ "$TAG_PREFIX" != "$PROPS_VERSION" ]; then
  echo "Error: Version '${TAG_VERSION}' does not match build/Versions.props '${PROPS_VERSION}'." >&2
  exit 1
fi

dotnet tool restore
rm -rf artifacts/publish artifacts/velopack artifacts/release
mkdir -p artifacts/release

dotnet publish src/Noqaro.App/Noqaro.App.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
dotnet vpk '[win]' pack \
  --packId Noqaro \
  --packVersion "$TAG_VERSION" \
  --packTitle Noqaro \
  --packAuthors realybin \
  --packDir artifacts/publish/win-x64 \
  --mainExe Noqaro.exe \
  --icon assets/brand/noqaro.ico \
  --splashImage assets/brand/noqaro-splash.png \
  --splashProgressColor "#DE2910" \
  --runtime win-x64 \
  --channel win-x64 \
  --framework net11-x64 \
  --delta None \
  --outputDir artifacts/velopack/win-x64

dotnet publish src/Noqaro.App/Noqaro.App.csproj -c Release -r linux-x64 --self-contained false -o artifacts/publish/linux-x64
dotnet vpk '[linux]' pack \
  --packId Noqaro \
  --packVersion "$TAG_VERSION" \
  --packTitle Noqaro \
  --packAuthors realybin \
  --packDir artifacts/publish/linux-x64 \
  --mainExe Noqaro \
  --icon assets/brand/noqaro-icon.svg \
  --categories Development \
  --runtime linux-x64 \
  --channel linux-x64 \
  --delta None \
  --outputDir artifacts/velopack/linux-x64

cp artifacts/velopack/win-x64/*-Setup.exe artifacts/release/
cp artifacts/velopack/win-x64/*-Portable.zip artifacts/release/
cp artifacts/velopack/linux-x64/*.AppImage artifacts/release/
ls -lh artifacts/release
